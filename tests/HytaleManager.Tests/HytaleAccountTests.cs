using System.Net;

namespace HytaleManager.Tests;

public sealed class HytaleAccountTests : IDisposable
{
    /// <summary>Takes the place of Hytale's services: a sign-in works once, and gives the next one.</summary>
    private sealed class Hytale : HttpMessageHandler
    {
        public int Refresh = 1, Access, Sessions, PollsBeforeApproval = 2, NoConnection;
        public string? DeviceError;
        public HttpStatusCode SessionStatus = HttpStatusCode.OK;
        public string Profiles = """{ "uuid": "123e4567-e89b-12d3-a456-426614174000", "username": "Operator" }""";
        public List<string> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
        {
            if (NoConnection > 0) { NoConnection--; throw new HttpRequestException(HttpRequestError.NameResolutionError); }
            var body = request.Content == null ? "" : Uri.UnescapeDataString(await request.Content.ReadAsStringAsync(cancel));
            var bearer = request.Headers.Authorization?.Parameter;
            lock (Calls) Calls.Add($"{request.RequestUri!.AbsolutePath} {body}");
            (HttpStatusCode, string) answer = request.RequestUri.AbsolutePath switch
            {
                "/oauth2/device/auth" => (HttpStatusCode.OK, """{"device_code":"dev","user_code":"ABCD-1234","verification_uri":"https://accounts.hytale.com/device","verification_uri_complete":"https://accounts.hytale.com/device?user_code=ABCD-1234","expires_in":900,"interval":5}"""),
                "/oauth2/token" when body.Contains("device_code=dev") => DeviceError != null ? (HttpStatusCode.BadRequest, $$"""{"error":"{{DeviceError}}"}""")
                    : PollsBeforeApproval-- > 0 ? (HttpStatusCode.BadRequest, """{"error":"authorization_pending"}""") : Tokens(),
                "/oauth2/token" when body.EndsWith($"refresh_token=refresh{Refresh}") => Next(),
                "/oauth2/token" => (HttpStatusCode.BadRequest, """{"error":"invalid_grant"}"""),
                _ when bearer != $"access{Access}" => (HttpStatusCode.Unauthorized, "{}"),
                "/my-account/get-profiles" => (HttpStatusCode.OK, $$"""{"owner":"x","profiles":[{{Profiles}}]}"""),
                "/game-session/new" => (SessionStatus, $$"""{"sessionToken":"session{{++Sessions}}","identityToken":"identity{{Sessions}}","expiresAt":"2026-01-07T15:00:00Z"}"""),
                _ => (HttpStatusCode.NotFound, "<html>"),
            };
            return new HttpResponseMessage(answer.Item1) { Content = new StringContent(answer.Item2) };
        }

        private (HttpStatusCode, string) Next() { Refresh++; return Tokens(); }
        private (HttpStatusCode, string) Tokens() => (HttpStatusCode.OK, $$"""{"access_token":"access{{++Access}}","token_type":"Bearer","expires_in":3600,"refresh_token":"refresh{{Refresh}}"}""");
    }

    private readonly Hytale _hytale = new();
    private readonly TestServer _server = new();
    private string File_ => Path.Combine(_server.Layout.Root, "account.dat");

    public void Dispose() => _server.Dispose();

    private HytaleAccount Open() => new(new HttpClient(_hytale), File_, (_, _) => Task.CompletedTask);

    private async Task<HytaleAccount> SignedInAsync()
    {
        var account = Open();
        await account.SignInAsync(_ => { }, p => Task.FromResult<HytaleProfile?>(p[^1]), default);
        return account;
    }

    [Fact]
    public async Task SigningInOnceIsEnoughForManyServers()
    {
        LoginPrompt? prompt = null;
        var account = Open();
        await account.SignInAsync(p => prompt = p, _ => throw new InvalidOperationException("one profile is no question"), default);
        Assert.Equal(new LoginPrompt("https://accounts.hytale.com/device?user_code=ABCD-1234", "ABCD-1234"), prompt);
        Assert.Equal("Operator", account.Name);
        Assert.DoesNotContain("refresh1", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(File_)));

        var sessions = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => account.NewSessionAsync(default)));
        Assert.Equal(5, sessions.Distinct().Count());

        for (var i = 0; i < 3; i++) // the app is closed and opened: each time the sign-in is replaced
        {
            account = Open();
            Assert.True(account.IsSignedIn);
            await account.NewSessionAsync(default);
        }
        Assert.Equal(4, _hytale.Refresh);
    }

    [Fact]
    public async Task TheUserChoosesOneOfSeveralProfiles()
    {
        _hytale.Profiles += """, { "uuid": "223e4567-e89b-12d3-a456-426614174000", "username": "Second" }""";
        var account = await SignedInAsync();
        Assert.Equal("Second", account.Name);
        await account.NewSessionAsync(default);
        Assert.Contains("223e4567", _hytale.Calls[^1]);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Open().SignInAsync(_ => { }, _ => Task.FromResult<HytaleProfile?>(null), default));
    }

    [Theory]
    [InlineData("access_denied")]
    [InlineData("expired_token")]
    [InlineData("something_new")]
    public async Task ARefusedSignInIsNotKept(string error)
    {
        _hytale.DeviceError = error;
        await Assert.ThrowsAsync<HytaleAccountException>(SignedInAsync);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task ASignInThatHasEndedIsForgotten()
    {
        await SignedInAsync();
        _hytale.Refresh = 99;
        var account = Open();
        await Assert.ThrowsAsync<HytaleAccountException>(() => account.NewSessionAsync(default));
        Assert.False(account.IsSignedIn);
        Assert.False(File.Exists(File_));
    }

    [Fact]
    public async Task ItIsKeptWhenHytaleCantBeReached()
    {
        await SignedInAsync();
        var account = Open();
        _hytale.NoConnection = 2;
        await account.NewSessionAsync(default); // it was patient
        account = Open();
        _hytale.NoConnection = 100;
        await Assert.ThrowsAsync<HytaleAccountException>(() => account.NewSessionAsync(default));
        _hytale.NoConnection = 0;
        _hytale.SessionStatus = HttpStatusCode.Forbidden;
        Assert.Contains("403", (await Assert.ThrowsAsync<HytaleAccountException>(() => account.NewSessionAsync(default))).Message);
        Assert.True(account.IsSignedIn);
        Assert.True(Open().IsSignedIn);
    }

    [Fact]
    public async Task AFreshSignInIsNotRenewedWithoutNeed()
    {
        var account = await SignedInAsync();
        await account.KeepAliveAsync();
        Assert.Equal(1, _hytale.Refresh);
        account.SignOut();
        Assert.False(Open().IsSignedIn);
    }

    [Fact]
    public void AFileFromAnotherPcCountsAsNone()
    {
        File.WriteAllText(File_, "not for this user");
        Assert.False(Open().IsSignedIn);
    }

    private async Task<(ServerInstance Server, string Printed)> RunAsync(HytaleAccount account, Func<ServerInstance, Task>? meanwhile = null)
    {
        _server.Write(@"Server\config.json", "{}");
        var server = new ServerInstance(new ServerSettings { Name = "x", Folder = _server.Layout.Root }, account);
        server.Start(_server.Options.JavaExe);
        for (var i = 0; i < 500 && server.Runner.State != ServerState.Running; i++) await Task.Delay(20);
        await Task.Delay(100);
        if (meanwhile != null) await meanwhile(server);
        await server.Runner.StopAsync(TimeSpan.FromSeconds(20));
        long next = 0;
        return (server, string.Join("\n", server.Console.Read(ref next).Select(l => l.Text)));
    }

    [Fact]
    public async Task AServerStartsWithASessionAndSaysWhenItLosesIt()
    {
        var (server, printed) = await RunAsync(await SignedInAsync(), async s =>
        {
            Assert.False(s.NeedsLogin);
            s.Send("lose");
            for (var i = 0; i < 200 && !s.LostLogin; i++) await Task.Delay(20);
            Assert.True(s.LostLogin);
        });
        Assert.Contains("SESSION session1 identity1", printed);
        Assert.DoesNotContain("session1", printed.Split('\n').First(l => l.StartsWith("ARGS")));
        Assert.True(server.Settings.UseAccount);
        Assert.False(server.LostLogin);
    }

    [Fact]
    public async Task AServerWithASignInOfItsOwnKeepsIt()
    {
        _server.Write(@"Server\auth.enc", "own");
        var (server, printed) = await RunAsync(await SignedInAsync());
        Assert.DoesNotContain("SESSION", printed);
        Assert.False(server.Settings.UseAccount);
    }

    [Fact]
    public async Task WithoutASessionItStartsAndSaysWhy()
    {
        await SignedInAsync();
        _hytale.NoConnection = 100;
        var (_, printed) = await RunAsync(Open(), s => { Assert.True(s.NeedsLogin); return Task.CompletedTask; });
        Assert.Contains("without being authorized", printed);
    }
}
