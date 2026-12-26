namespace HytaleManager.Tests;

public sealed class ServerListTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly HashSet<int> _portsInUse = [];
    private readonly AppSettings _settings = new();

    private string SettingsFile => Path.Combine(_server.Layout.Root, "Data", "settings.json");
    private ServerList NewList() => new(_settings, () => _portsInUse);

    public void Dispose() => _server.Dispose();

    [Fact]
    public void TheOneServerOfVersion01BecomesTheFirst()
    {
        const string old = """{ "ServerFolder": "D:\\Servers\\Mine", "JavaExe": "C:\\j\\java.exe", "Port": 5600, "MemoryGb": 6, "RestartAfterCrash": false, "Patchline": "pre-release" }""";
        _server.Write(@"Data\settings.json", old);
        var settings = AppSettings.Load(SettingsFile);
        var only = Assert.Single(settings.Servers);
        Assert.Equal((@"D:\Servers\Mine", 5600, 6, false, "pre-release", "Hytale Server"), (only.Folder, only.Port, only.MemoryGb, only.RestartAfterCrash, only.Patchline, only.Name));
        Assert.Equal((only.Id, @"C:\j\java.exe"), (settings.Selected, settings.JavaExe));
        Assert.Equal(old, File.ReadAllText(SettingsFile + ".v0.1"));

        settings.Save(SettingsFile);
        Assert.Equal(only.Id, Assert.Single(AppSettings.Load(SettingsFile).Servers).Id);
    }

    [Theory]
    [InlineData("""{ "ServerFolder": "" }""")]
    [InlineData("""{ "Servers": null, "FavouriteCommands": null }""")]
    [InlineData("{ broken")]
    [InlineData("""{ "Servers": "text" }""")]
    public void SettingsThatAreEmptyOrBrokenGiveNoServers(string text)
    {
        _server.Write(@"Data\settings.json", text);
        Assert.Empty(AppSettings.Load(SettingsFile).Servers);
        if (text.Contains("broken") || text.Contains("text")) Assert.Equal(text, File.ReadAllText(SettingsFile + ".bad"));
    }

    [Fact]
    public void IdsAreSafeAndDifferent()
    {
        var id = new string('a', 32);
        _server.Write(@"Data\settings.json", $$"""{ "Servers": [ { "Id": "{{id}}", "Folder": "a" }, { "Id": "{{id}}", "Folder": "b" }, { "Id": "'; evil", "Folder": "c" } ] }""");
        var ids = AppSettings.Load(SettingsFile).Servers.Select(s => s.Id).ToList();
        Assert.Equal(id, ids[0]);
        Assert.Equal(3, ids.Distinct().Count());
        Assert.All(ids, i => Assert.Matches("^[0-9a-f]{32}$", i));
    }

    [Fact]
    public void EveryNewServerGetsAFreePort()
    {
        _portsInUse.Add(5521);
        var list = NewList();
        Assert.Equal([5520, 5522, 5523], new[] { "a", "b", "c" }.Select(n => list.Add(n, @"D:\" + n).Settings.Port));
        Assert.Equal("c", list.Selected?.Settings.Name);
        Assert.Equal(3, _settings.Servers.Select(s => s.Colour).Distinct().Count());
    }

    [Fact]
    public async Task TwoServersCantUseOnePort()
    {
        using var second = new TestServer();
        var list = NewList();
        var (a, b) = (list.Add("First", _server.Layout.Root), list.Add("Second", second.Layout.Root));
        Assert.Null(list.SamePort(b));
        b.Settings.Port = a.Settings.Port;
        Assert.Equal(a, list.SamePort(b));
        Assert.Null(list.WhyNotStart(b)); // nothing runs yet

        a.Start(_server.Options.JavaExe);
        try { Assert.Contains("First", list.WhyNotStart(b)); }
        finally { Assert.True(await a.Runner.StopAsync(TimeSpan.FromSeconds(20))); }
        Assert.Null(list.WhyNotStart(b));
        _portsInUse.Add(b.Settings.Port);
        Assert.Contains("Another program", list.WhyNotStart(b));
    }

    [Fact]
    public async Task TwoServersRunAtOnce()
    {
        using var second = new TestServer();
        var list = NewList();
        var both = new[] { list.Add("First", _server.Layout.Root), list.Add("Second", second.Layout.Root) };
        foreach (var server in both) server.Start(_server.Options.JavaExe);
        for (var i = 0; i < 500 && both.Any(s => s.Runner.State != ServerState.Running); i++) await Task.Delay(20);
        Assert.All(both, s => Assert.Equal(ServerState.Running, s.Runner.State));
        Assert.NotEqual(both[0].Runner.ProcessId, both[1].Runner.ProcessId);
        Assert.True(await both[0].Runner.StopAsync(TimeSpan.FromSeconds(20)));
        Assert.Equal(ServerState.Running, both[1].Runner.State); // the other one goes on
        Assert.True(await both[1].Runner.StopAsync(TimeSpan.FromSeconds(20)));
    }

    [Theory]
    [InlineData(@"D:\Servers\One", true)]
    [InlineData(@"d:\servers\one\", true)]
    [InlineData(@"D:\Servers\One\Inside", true)]
    [InlineData(@"D:\Servers", true)]
    [InlineData(@"D:\Servers\One 2", false)]
    public void FoldersDontOverlap(string folder, bool problem)
    {
        var list = NewList();
        var one = list.Add("One", @"D:\Servers\One");
        Assert.Equal(problem, list.FolderProblem(folder) != null);
        Assert.Null(list.FolderProblem(folder, one));
    }

    [Theory]
    [InlineData(@"C:\Users\Me\OneDrive\Server", "OneDrive")]
    [InlineData(@"C:\Users\Me\OneDrive - Company\Server", "OneDrive")]
    [InlineData(@"E:\dropbox\Server", "Dropbox")]
    [InlineData(@"D:\Servers\OneDriveTest", null)]
    [InlineData(@"D:\Servers\Mine", null)]
    public void SyncedFoldersAreNoticed(string folder, string? by) => Assert.Equal(by, SyncedFolders.Of(folder));
}

public sealed class ServerVersionTurnTests
{
    /// <summary>The app reads the versions as it opens, which is also when it starts servers.</summary>
    [Fact]
    public async Task ReadingTheVersionDoesntLookLikeAServerThatRuns()
    {
        using var server = new TestServer();
        using var done = new CancellationTokenSource();
        var reading = Task.Run(() => { while (!done.IsCancellationRequested) ServerVersion.OfJar(server.Layout.Jar); });
        try { for (var i = 0; i < 2000; i++) Assert.False(server.Layout.IsInUse()); }
        finally { done.Cancel(); await reading; }
    }
}
