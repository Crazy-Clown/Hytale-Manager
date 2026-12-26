using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HytaleManager;

/// <summary>What a server signs in with. It is good for an hour, and the server renews it while it runs.</summary>
public sealed record GameSession(string SessionToken, string IdentityToken);

/// <param name="Id">The profile's UUID.</param>
public sealed record HytaleProfile(string Id, string Name);

/// <summary>Signing in, or getting a session, didn't work. The message is for the user.</summary>
public sealed class HytaleAccountException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The sign-in to Hytale that all servers share, as Hytale's "Server Provider Authentication Guide" describes: the user signs in
/// once, and every start of a server gets a session of its own. The servers can't share the sign-in itself, because it is
/// replaced each time it is used, and the one before stops working.
/// </summary>
public sealed class HytaleAccount
{
    private const string Client = "hytale-server", TokenPage = "https://oauth.accounts.hytale.com/oauth2/token";

    /// <summary>A sign-in that isn't used for 30 days is over.</summary>
    private static readonly TimeSpan RenewAfter = TimeSpan.FromDays(5);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private sealed record Kept(string RefreshToken, string ProfileId, string ProfileName, DateTime RenewedAt);

    private readonly HttpClient _http;
    private readonly string _file;
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly SemaphoreSlim _turn = new(1);
    private volatile Kept? _kept;
    private (string Token, DateTime Until) _access;

    /// <param name="file">Where the sign-in is kept, encrypted for the Windows user.</param>
    /// <param name="wait">How to wait; tests don't.</param>
    public HytaleAccount(HttpClient http, string file, Func<TimeSpan, CancellationToken, Task>? wait = null)
    {
        (_http, _file, _wait) = (http, file, wait ?? Task.Delay);
        try { _kept = JsonSerializer.Deserialize<Kept>(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException) { } // none, or another PC's
    }

    public bool IsSignedIn => _kept != null;

    /// <summary>The name of the profile the servers run for.</summary>
    public string? Name => _kept?.ProfileName;

    /// <summary>Signed in or out. Comes on any thread.</summary>
    public event Action? Changed;

    /// <summary>Lets the user sign in on Hytale's page.</summary>
    /// <param name="show">Shows the page and its code.</param>
    /// <param name="choose">Asks which profile to use, if there are several; null cancels.</param>
    /// <exception cref="HytaleAccountException"/>
    public async Task SignInAsync(Action<LoginPrompt> show, Func<IReadOnlyList<HytaleProfile>, Task<HytaleProfile?>> choose, CancellationToken cancel)
    {
        var (status, asked) = await PostFormAsync("https://oauth.accounts.hytale.com/oauth2/device/auth", new() { ["client_id"] = Client, ["scope"] = "openid offline auth:server" }, cancel).ConfigureAwait(false);
        if (status != HttpStatusCode.OK || Text(asked, "device_code") is not { } device || Text(asked, "user_code") is not { } code) throw Refused(status);
        var page = Text(asked, "verification_uri_complete") ?? Text(asked, "verification_uri");
        if (!Uri.TryCreate(page, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.Host.EndsWith(".hytale.com", StringComparison.Ordinal)) throw Refused(status);
        show(new LoginPrompt(uri.AbsoluteUri, code));

        var between = TimeSpan.FromSeconds(Math.Clamp(Number(asked, "interval") ?? 5, 1, 60));
        var until = TimeSpan.FromSeconds(Math.Clamp(Number(asked, "expires_in") ?? 900, 60, 3600));
        JsonNode? tokens;
        for (var waited = TimeSpan.Zero; ; waited += between)
        {
            if (waited >= until) throw new HytaleAccountException(T("The code has expired. Try again, and approve it within a few minutes."));
            await _wait(between, cancel).ConfigureAwait(false);
            try { (status, tokens) = await PostFormAsync(TokenPage, new() { ["client_id"] = Client, ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code", ["device_code"] = device }, cancel).ConfigureAwait(false); }
            catch (HytaleAccountException) { continue; } // the internet was gone for a moment
            if (status == HttpStatusCode.OK) break;
            switch (Text(tokens, "error"))
            {
                case "authorization_pending": break;
                case "slow_down": between += TimeSpan.FromSeconds(5); break;
                case "access_denied": throw new HytaleAccountException(T("The sign-in was refused on Hytale's page."));
                case "expired_token": throw new HytaleAccountException(T("The code has expired. Try again, and approve it within a few minutes."));
                case null when (int)status >= 500: break;
                default: throw Refused(status);
            }
        }
        if (Text(tokens, "refresh_token") is not { } refresh || Text(tokens, "access_token") is not { } access) throw Refused(status);

        using var request = new HttpRequestMessage(HttpMethod.Get, "https://account-data.hytale.com/my-account/get-profiles") { Headers = { Authorization = new("Bearer", access) } };
        (status, var answer) = await SendAsync(request, cancel).ConfigureAwait(false);
        if (status != HttpStatusCode.OK) throw Refused(status);
        var profiles = ((answer as JsonObject)?["profiles"] as JsonArray ?? [])
            .Select(p => new HytaleProfile(Text(p, "uuid") ?? "", Text(p, "username") ?? "")).Where(p => Guid.TryParse(p.Id, out _)).ToList();
        if (profiles.Count == 0) throw new HytaleAccountException(T("This account has no game profile. Start the game with it once, and try again."));
        var profile = profiles.Count == 1 ? profiles[0] : await choose(profiles).ConfigureAwait(false) ?? throw new OperationCanceledException();

        await _turn.WaitAsync(cancel).ConfigureAwait(false);
        try { Keep(tokens, new Kept(refresh, profile.Id, profile.Name, DateTime.UtcNow)); }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }

    /// <summary>Forgets the sign-in. Servers that run keep their sessions.</summary>
    public void SignOut()
    {
        _turn.Wait();
        try { Forget(); }
        finally { _turn.Release(); }
        Changed?.Invoke();
    }

    /// <summary>A new session for one server.</summary>
    /// <exception cref="HytaleAccountException">Hytale can't be reached, or doesn't give one. If the sign-in is over, this is signed out now.</exception>
    public async Task<GameSession> NewSessionAsync(CancellationToken cancel)
    {
        await _turn.WaitAsync(cancel).ConfigureAwait(false);
        try
        {
            for (var again = false; ; again = true)
            {
                var access = await AccessAsync(cancel).ConfigureAwait(false);
                var profile = _kept!.ProfileId;
                var (status, answer) = await PatientlyAsync(() => SendAsync(new HttpRequestMessage(HttpMethod.Post, "https://sessions.hytale.com/game-session/new")
                {
                    Headers = { Authorization = new("Bearer", access) }, Content = JsonContent.Create(new { uuid = profile }),
                }, cancel), cancel).ConfigureAwait(false);
                if (status == HttpStatusCode.OK && Text(answer, "sessionToken") is { } session && Text(answer, "identityToken") is { } identity) return new GameSession(session, identity);
                if (status != HttpStatusCode.Unauthorized || again)
                    throw status == HttpStatusCode.Forbidden
                        ? new HytaleAccountException(T("Hytale refused it (403). The account may not own the game or may have too many servers running, or a firewall in between blocks sessions.hytale.com."))
                        : Refused(status);
                _access = default; // no longer good, although its time wasn't over
            }
        }
        finally { _turn.Release(); }
    }

    /// <summary>Renews the sign-in now and then, so that it doesn't end when no server is started for long.</summary>
    public async Task KeepAliveAsync()
    {
        if (_kept is not { } kept || DateTime.UtcNow - kept.RenewedAt < RenewAfter) return;
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_kept != null && DateTime.UtcNow - _kept.RenewedAt >= RenewAfter) await AccessAsync(CancellationToken.None, renew: true).ConfigureAwait(false);
        }
        catch (HytaleAccountException) { } // tried again later
        finally { _turn.Release(); }
    }

    /// <summary>What Hytale's services want to see, renewed if it is nearly over. Only in turn: each renewal ends the sign-in before it.</summary>
    private async Task<string> AccessAsync(CancellationToken cancel, bool renew = false)
    {
        var kept = _kept ?? throw new HytaleAccountException(T("Sign in to Hytale first."));
        if (!renew && _access.Until > DateTime.UtcNow.AddMinutes(5)) return _access.Token;
        // Not cancelled once it is on its way: the answer has the only sign-in that works from then on.
        var (status, tokens) = await PatientlyAsync(() => PostFormAsync(TokenPage,
            new() { ["client_id"] = Client, ["grant_type"] = "refresh_token", ["refresh_token"] = kept.RefreshToken }, CancellationToken.None), cancel).ConfigureAwait(false);
        if (status == HttpStatusCode.OK && Text(tokens, "access_token") is { } access)
        {
            Keep(tokens, kept with { RefreshToken = Text(tokens, "refresh_token") ?? kept.RefreshToken, RenewedAt = DateTime.UtcNow });
            return access;
        }
        if (Text(tokens, "error") != "invalid_grant") throw Refused(status);
        Forget();
        Changed?.Invoke();
        throw new HytaleAccountException(T("The sign-in to Hytale has ended. Sign in again."));
    }

    private void Keep(JsonNode? tokens, Kept kept)
    {
        _kept = kept;
        _access = (Text(tokens, "access_token")!, DateTime.UtcNow.AddSeconds(Number(tokens, "expires_in") ?? 0));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file + ".tmp", ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(kept), null, DataProtectionScope.CurrentUser));
            File.Move(_file + ".tmp", _file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // it works until the app is closed
    }

    private void Forget()
    {
        (_kept, _access) = (null, default);
        try { File.Delete(_file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ───────────────────────────── The web ─────────────────────────────

    /// <summary>Tries again if there was no connection at all, such as right after Windows has started. What may have arrived isn't sent twice.</summary>
    private async Task<(HttpStatusCode, JsonNode?)> PatientlyAsync(Func<Task<(HttpStatusCode, JsonNode?)>> send, CancellationToken cancel)
    {
        for (var turn = 1; ; turn++)
        {
            cancel.ThrowIfCancellationRequested();
            try { return await send().ConfigureAwait(false); }
            catch (HytaleAccountException ex) when (turn < 4 && ex.InnerException is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError }) { }
            await _wait(TimeSpan.FromSeconds(5), cancel).ConfigureAwait(false);
        }
    }

    private Task<(HttpStatusCode, JsonNode?)> PostFormAsync(string url, Dictionary<string, string> form, CancellationToken cancel) =>
        SendAsync(new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) }, cancel);

    private async Task<(HttpStatusCode, JsonNode?)> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        using var _ = request;
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("HytaleManager", "1.0"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(Timeout);
        try
        {
            using var response = await _http.SendAsync(request, limit.Token).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            JsonNode? json = null;
            try { json = JsonNode.Parse(body); } catch (JsonException) { } // an error page
            return (response.StatusCode, json);
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException || ex is OperationCanceledException && !cancel.IsCancellationRequested)
        {
            throw new HytaleAccountException(T("Hytale could not be reached. Check the internet connection."), ex);
        }
    }

    private static HytaleAccountException Refused(HttpStatusCode status) => new(T($"Hytale gave an answer that doesn't help ({(int)status}). Try again later."));

    private static string? Text(JsonNode? node, string name) => (node as JsonObject)?[name] is JsonValue v && v.TryGetValue(out string? text) && text.Length > 0 ? text : null;
    private static int? Number(JsonNode? node, string name) => (node as JsonObject)?[name] is JsonValue v && v.TryGetValue(out int number) ? number : null;
}
