using System.IO.Compression;

namespace HytaleManager.Tests;

public sealed class InstallTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly string _tool;
    private readonly HytaleDownloader _downloader;
    private readonly List<LoginPrompt> _prompts = [];

    public InstallTests()
    {
        // The stand-in is new enough, so the real downloader isn't fetched.
        _tool = Path.Combine(_server.Layout.Root, "tool");
        Directory.CreateDirectory(_tool);
        foreach (var file in Directory.GetFiles(AppContext.BaseDirectory, "FakeServer.*")) File.Copy(file, Path.Combine(_tool, Path.GetFileName(file)));
        File.Move(Path.Combine(_tool, "FakeServer.exe"), Path.Combine(_tool, "hytale-downloader.exe"));
        File.SetLastWriteTimeUtc(Path.Combine(_tool, "hytale-downloader.exe"), DateTime.UtcNow);
        _downloader = new HytaleDownloader(new HttpClient(), _tool, Path.Combine(_server.Layout.Root, "packages"));
        _downloader.LoginPrompted += _prompts.Add;
        Publish("1.0.0");
    }

    public void Dispose() => _server.Dispose();

    private void Publish(string version)
    {
        File.WriteAllText(Path.Combine(_tool, "version.txt"), version);
        MakePackage(Path.Combine(_tool, "package.zip"), version);
    }

    private static void MakePackage(string path, string version)
    {
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var jar = new ZipArchive(zip.CreateEntry("Server/HytaleServer.jar").Open(), ZipArchiveMode.Create))
            Add(jar, "META-INF/MANIFEST.MF", $"Manifest-Version: 1.0\r\nImplementation-Version: {version}\r\n");
        Add(zip, "Assets.zip", "assets " + version);
        Add(zip, "start.bat", "start");

        static void Add(ZipArchive zip, string name, string text)
        {
            using var writer = new StreamWriter(zip.CreateEntry(name).Open());
            writer.Write(text);
        }
    }

    private Task<string> GetAsync(CancellationToken ct = default) => _downloader.GetPackageAsync("release", null, ct).WaitAsync(TimeSpan.FromSeconds(20), CancellationToken.None);

    private int Downloads => File.ReadAllLines(Path.Combine(_tool, "calls.txt")).Count(l => l.Contains("-download-path"));

    [Fact]
    public async Task DownloadsEachVersionOnce()
    {
        var first = await GetAsync();
        Assert.Equal(first, await GetAsync());
        Assert.Equal(1, Downloads);
        Assert.Equal("https://oauth.accounts.hytale.com/oauth2/device/verify?user_code=VJwVHAYY", Assert.Single(_prompts).Url);

        Publish("1.1.0");
        var second = await GetAsync();
        Assert.Equal(2, Downloads);
        Assert.Equal([second], Directory.GetFiles(Path.GetDirectoryName(second)!)); // the older one is gone
    }

    [Fact]
    public async Task ExpiredSignInIsAskedForAgain()
    {
        File.WriteAllText(Path.Combine(_tool, "credentials.json"), "expired");
        await GetAsync();
        Assert.Single(_prompts);
    }

    [Fact]
    public async Task FailureSaysWhatTheDownloaderSaid()
    {
        File.WriteAllText(Path.Combine(_tool, "no-access"), "");
        Assert.Contains("404 Not Found", (await Assert.ThrowsAsync<IOException>(() => GetAsync())).Message);
    }

    [Fact]
    public async Task FirewallIsNamedAsTheCause()
    {
        File.WriteAllText(Path.Combine(_tool, "firewall"), "");
        var message = (await Assert.ThrowsAsync<IOException>(() => GetAsync())).Message;
        Assert.Contains("firewall", message);
        Assert.Contains("'Content-Type' value denied", message);
        Assert.True(File.Exists(Path.Combine(_tool, "credentials.json"))); // the sign-in was fine
    }

    [Theory]
    [InlineData("VJwVHAYY", "VJwV-HAYY")]
    [InlineData("ABCD-1234", "ABCD-1234")]
    public void CodeIsEasyToCompare(string code, string shown) => Assert.Equal(shown, new LoginPrompt("", code).ReadableCode);

    [Fact]
    public async Task WaitingForASignInCanBeCancelled()
    {
        File.WriteAllText(Path.Combine(_tool, "nobody-signs-in"), "");
        using var cancel = new CancellationTokenSource();
        _downloader.LoginPrompted += _ => cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => GetAsync(cancel.Token));
    }

    [Fact]
    public async Task InstallsANewServer()
    {
        var layout = new ServerLayout(Path.Combine(_server.Layout.Root, "fresh"));
        await ServerPackage.InstallAsync(await GetAsync(), layout, null, default);
        Assert.Null(layout.Problem());
        Assert.Equal("1.0.0", ServerVersion.OfJar(layout.Jar)?.Text);
        Assert.False(Directory.Exists(layout.UpdateBackup));
        Assert.True(File.Exists(Path.Combine(layout.Root, "start.bat"))); // or the server won't look for updates
    }

    [Fact]
    public async Task UpdateKeepsWorldsAndTheOldVersion()
    {
        _server.Write(@"Server\universe\worlds\default\config.json", "world");
        _server.Write(@"Server\universes\frag\worlds\Frag\config.json", "own");
        await ServerPackage.InstallAsync(await GetAsync(), _server.Layout, null, default);
        Assert.Equal("assets 1.0.0", _server.Read("Assets.zip"));
        Assert.Equal("mine", _server.Read(@"Server\config.json"));
        Assert.Equal("world", _server.Read(@"Server\universe\worlds\default\config.json"));
        Assert.Equal("old", _server.Read(@"updater\backup\Server\HytaleServer.jar"));
        Assert.Equal("old assets", _server.Read(@"updater\backup\Assets.zip"));
        Assert.Equal("mine", _server.Read(@"updater\backup\Server\config.json"));
        Assert.Equal("world", _server.Read(@"updater\backup\Server\universe\worlds\default\config.json"));
        Assert.Equal("own", _server.Read(@"updater\backup\Server\universes\frag\worlds\Frag\config.json"));
        Assert.Equal(["backup"], Directory.GetDirectories(Path.Combine(_server.Layout.Root, "updater")).Select(Path.GetFileName));
    }

    [Fact]
    public async Task DamagedPackageChangesNothing()
    {
        var broken = Path.Combine(_server.Layout.Root, "broken.zip");
        File.WriteAllText(broken, "not a zip");
        Assert.False(ServerPackage.IsValid(broken));
        await Assert.ThrowsAsync<InvalidDataException>(() => ServerPackage.InstallAsync(broken, _server.Layout, null, default));
        Assert.Equal("old", _server.Read(@"Server\HytaleServer.jar"));
        Assert.Equal("old assets", _server.Read("Assets.zip"));
    }

    [Fact]
    public async Task RunningServerIsNotTouched()
    {
        using var running = new FileStream(_server.Layout.Jar, FileMode.Open, FileAccess.Read, FileShare.Read);
        var package = await GetAsync();
        await Assert.ThrowsAsync<IOException>(() => ServerPackage.InstallAsync(package, _server.Layout, null, default));
    }
}
