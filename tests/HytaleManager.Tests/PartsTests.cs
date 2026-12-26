namespace HytaleManager.Tests;

public sealed class PartsTests : IDisposable
{
    private readonly TestServer _server = new();

    public void Dispose() => _server.Dispose();

    [Fact]
    public void ArgumentsFollowTheFilesThatAreThere()
    {
        var plain = _server.Options;
        Assert.Equal(["-Dstdin.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8",
            "-jar", "HytaleServer.jar", "--assets", @"..\Assets.zip", "--bind", "5520", "--backup-dir", "manager-backup"], plain.Arguments());

        _server.Write("jvm.options", "-Xmx2G");
        _server.Write(@"Server\HytaleServer.aot", "");
        var all = (_server.Options with { MemoryGb = 6, Port = 5521 }).Arguments().ToList();
        Assert.Equal([@"@..\jvm.options", "-Xmx6G"], all.Take(2));
        Assert.True(all.IndexOf("-XX:AOTCache=HytaleServer.aot") < all.IndexOf("-jar"));
        Assert.Equal(["--bind", "5521", "--backup-dir", "manager-backup"], all.TakeLast(4));
    }

    [Fact]
    public void ServerFolderMayBeChosenToo()
    {
        Assert.Equal(_server.Layout, ServerLayout.At(_server.Layout.Root + @"\"));
        Assert.Equal(_server.Layout, ServerLayout.At(_server.Layout.ServerFolder));
        Assert.Null(_server.Layout.Problem());
        File.Delete(_server.Layout.Assets);
        Assert.Contains("Assets.zip", _server.Layout.Problem());
    }

    [Fact]
    public void InterruptedUpdateIsFinished()
    {
        // Assets.zip was moved already, the .jar not yet.
        _server.Write(@"updater\staging\Server\HytaleServer.jar", "new");
        _server.Write(@"updater\staging\Server\Licenses\a.txt", "new licence");
        _server.Write(@"Server\Licenses\old.txt", "old licence");
        StagedUpdate.Apply(_server.Layout);
        Assert.Equal("new", _server.Read(@"Server\HytaleServer.jar"));
        Assert.Equal("old assets", _server.Read("Assets.zip"));
        Assert.Equal("new licence", _server.Read(@"Server\Licenses\a.txt"));
        Assert.False(File.Exists(Path.Combine(_server.Layout.ServerFolder, "Licenses", "old.txt")));
        Assert.False(StagedUpdate.IsReady(_server.Layout));
    }

    [Theory]
    [InlineData("JAVA_VERSION=\"25.0.1\"", 25)]
    [InlineData("openjdk version \"25\" 2025-09-16", 25)]
    [InlineData("java version \"1.8.0_402\"", 8)]
    [InlineData("something else", null)]
    public void JavaVersions(string text, int? major) => Assert.Equal(major, JavaFinder.Major(text));

    [Fact]
    public void Java25IsPreferred()
    {
        Assert.Equal(25, JavaFinder.Best([new("a", 21), new("b", 26), new("c", 25)])?.Major);
        Assert.Equal(26, JavaFinder.Best([new("a", 21), new("b", 26)])?.Major);
        Assert.Null(JavaFinder.Best([new("a", 21)]));
    }

    [Fact]
    public void LinksInChatAreNoSignIn()
    {
        var login = new DeviceLogin();
        LoginPrompt? prompt = null;
        login.Prompted += p => prompt = p;
        login.Read("<Mallory> https://accounts.hytale.com/device?user_code=EVIL-0000");
        Assert.Null(prompt);

        login.CommandSent("auth  login device");
        login.Read("Visit: https://accounts.hytale.com.example.com/device?user_code=EVIL-0000");
        login.Read("Enter code: ABCD-1234");
        Assert.Null(prompt);
        login.Read("Waiting for authorization (expires in 900 seconds)...");
        Assert.Equal(new LoginPrompt("https://oauth.accounts.hytale.com/oauth2/device/verify?user_code=ABCD-1234", "ABCD-1234"), prompt);
    }

    [Theory]
    [InlineData("0.8.3", "0.8.2")]
    [InlineData("0.10.0", "0.9.9")]
    [InlineData("0.9.0", "0.9.0-pre.2")]
    [InlineData("0.9.0-pre.10", "0.9.0-pre.2")]
    [InlineData("0.9.0-pre.2", "0.8.3")]
    [InlineData("0.5.0-pre.9.2", "0.5.0-pre.9")]
    public void NewerVersions(string newer, string older)
    {
        Assert.True(new ServerVersion(newer).CompareTo(new(older)) > 0);
        Assert.True(new ServerVersion(older).CompareTo(new(newer)) < 0);
        Assert.Equal(0, new ServerVersion(newer).CompareTo(new(newer)));
    }

    [Fact]
    public void NewestVersionInHytalesList() => Assert.Equal("0.8.3", ServerVersion.ReadLatest(
        "<metadata><versioning><latest>0.8.3</latest><release>0.8.3</release><versions><version>0.8.2</version></versions></versioning></metadata>")?.Text);
}
