using System.IO.Compression;

namespace HytaleManager.Tests;

public sealed class WorldsTests : IDisposable
{
    private const string Player = @"players\11111111-1111-1111-1111-111111111111.json";
    private readonly TestServer _server = new();
    private readonly GameWorld _default = new(Worlds.Original, "default"), _frag = new(Worlds.Original, "Frag");
    private ServerLayout Layout => _server.Layout;

    public void Dispose() => _server.Dispose();

    private string In(GameWorld world, string file) => Path.Combine(Worlds.UniverseFolder(Layout, world.Universe), file);
    private IEnumerable<string> Hidden => Directory.Exists(Path.Combine(Layout.ServerFolder, "universes")) ? Directory.GetDirectories(Path.Combine(Layout.ServerFolder, "universes"), ".*") : [];

    /// <summary>What the server makes by itself: two worlds with shared players.</summary>
    private void WriteTwoWorlds()
    {
        _server.Write(@"Server\config.json", """{ "ServerName": "x", "Defaults": { "World": "Frag" } }""");
        foreach (var name in new[] { "default", "Frag" })
        {
            _server.Write($@"Server\universe\worlds\{name}\config.json", $$"""{ "Seed": 5, "DisplayName": "The {{name}}" }""");
            _server.Write($@"Server\universe\worlds\{name}\db\data", name);
        }
        _server.Write($@"Server\universe\{Player}", "inventory");
        _server.Write(@"Server\universe\resources\time.json", "{}");
    }

    private ServerInstance NewInstance() => new(new ServerSettings { Name = "x", Folder = Layout.Root });

    [Fact]
    public void WorldsAreMadeWithANameAndASeed()
    {
        var first = Worlds.Create(Layout, new WorldPlan("My World!", 777));
        Assert.Equal(new GameWorld(@"universes\my_world", "my_world"), first);
        Assert.Equal(@"universes\my_world_2", Worlds.Create(Layout, new WorldPlan("My World", null)).Universe);
        Assert.Equal(@"universes\world", Worlds.Create(Layout, new WorldPlan(@"..\", null)).Universe);
        Assert.Equal(@"universes\world_2", Worlds.Create(Layout, new WorldPlan("CON", null)).Universe);
        Assert.Equal(4, Worlds.All(Layout).Count);
        Assert.Equal("""{"DisplayName":"My World!","Seed":777}""", ConfigFile.Read(Worlds.ConfigOf(Layout, first)).ToJsonString());
        Assert.Equal(new WorldFacts("My World!", "777", null), Worlds.Facts(Layout, first));
    }

    [Theory]
    [InlineData("universe", true)]
    [InlineData(@"universes\frag", true)]
    [InlineData(@"universes\..", false)]
    [InlineData(@"universes\.hidden", false)]
    [InlineData(@"universes\", false)]
    [InlineData(@"universes\a\b", false)]
    [InlineData(@"universes\a/../../b", false)]
    [InlineData(@"C:\Windows", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void AUniverseIsInTheServerFolder(string? name, bool right) => Assert.Equal(right, Worlds.IsUniverse(name));

    [Fact]
    public void PassingWorldsAreNotListed()
    {
        WriteTwoWorlds();
        _server.Write(@"Server\universe\worlds\instance-1\config.json", """{ "DeleteOnRemove": true }""");
        _server.Write(@"Server\universe\worlds\instance-2\config.json", """{ "DeleteOnUniverseStart": true }""");
        _server.Write(@"Server\universe\worlds\broken\config.json", "{ broken");
        Assert.Equal(["broken", "default", "Frag"], Worlds.All(Layout).Select(w => w.Name));
    }

    [Fact]
    public void LoadingASharedWorldGivesItItsOwnPlayers()
    {
        WriteTwoWorlds();
        var server = NewInstance();
        Assert.True(server.IsActive(_frag));
        var loaded = server.LoadWorld(_default);
        Assert.Equal(new GameWorld(@"universes\default", "default"), loaded);
        Assert.True(server.IsActive(loaded));
        Assert.Equal([_frag, loaded], Worlds.All(Layout));
        Assert.Equal("default", File.ReadAllText(Path.Combine(Worlds.FolderOf(Layout, loaded), "db", "data")));
        foreach (var world in new[] { _frag, loaded }) Assert.Equal("inventory", File.ReadAllText(In(world, Player)));
        Assert.True(File.Exists(In(loaded, @"resources\time.json")));
        Assert.Equal("x", (string?)ConfigFile.Read(server.ConfigPath)["ServerName"]);

        Assert.Equal(_frag, server.LoadWorld(_frag)); // alone now, so it stays where it is
        Assert.True(server.IsActive(_frag));
        Assert.Empty(Hidden);
    }

    [Fact]
    public void AWorldInUseStaysWhereItIs()
    {
        WriteTwoWorlds();
        var server = NewInstance();
        using (File.Open(Path.Combine(Worlds.FolderOf(Layout, _default), "db", "data"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => server.LoadWorld(_default));
        Assert.True(server.IsActive(_frag));
        Assert.Equal([_default, _frag], Worlds.All(Layout));
        Assert.Empty(Directory.GetDirectories(Path.Combine(Layout.ServerFolder, "universes")));
    }

    [Fact]
    public void WithABrokenConfigNothingIsMoved()
    {
        WriteTwoWorlds();
        _server.Write(@"Server\config.json", "{ broken");
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => NewInstance().LoadWorld(_default));
        Assert.Equal([_default, _frag], Worlds.All(Layout));
    }

    [Fact]
    public void ACopyHasEverythingButTheOtherWorlds()
    {
        WriteTwoWorlds();
        var copy = Worlds.Copy(Layout, _frag, "Second Try");
        Assert.Equal(new GameWorld(@"universes\second_try", "Frag"), copy); // players' files call it Frag
        Assert.Equal("Second Try", Worlds.Facts(Layout, copy).Title);
        Assert.Equal("The Frag", Worlds.Facts(Layout, _frag).Title);
        Assert.Equal("inventory", File.ReadAllText(In(copy, Player)));
        Assert.Equal("Frag", File.ReadAllText(Path.Combine(Worlds.FolderOf(Layout, copy), "db", "data")));
        Assert.Equal([_default, _frag, copy], Worlds.All(Layout));
    }

    [Fact]
    public void AnExportedWorldComesBack()
    {
        WriteTwoWorlds();
        var zip = Path.Combine(Layout.Root, "Out.zip");
        File.WriteAllText(zip, "old");
        Worlds.Export(Layout, _frag, zip);
        var world = Assert.Single(Worlds.Import(Layout, zip));
        Assert.Equal(new GameWorld(@"universes\out", "Frag"), world);
        Assert.Equal("The Frag (2)", Worlds.Facts(Layout, world).Title); // the first one is still there
        Assert.Equal("inventory", File.ReadAllText(In(world, Player)));
        Assert.Equal("Frag", File.ReadAllText(Path.Combine(Worlds.FolderOf(Layout, world), "db", "data")));
        Assert.True(File.Exists(zip));
        Assert.False(File.Exists(zip + ".tmp"));
        Assert.Empty(Hidden);
    }

    [Fact]
    public void SavesAndLoneWorldsCanBeImported()
    {
        _server.Write(@"Saves\My Game\universe\worlds\default\config.json", "{}");
        _server.Write($@"Saves\My Game\universe\{Player}", "inventory");
        _server.Write(@"Lone One\config.json", "{}");
        _server.Write(@"Lone One\db\data", "land");
        var save = Assert.Single(Worlds.Import(Layout, Path.Combine(Layout.Root, "Saves", "My Game")));
        Assert.Equal(new GameWorld(@"universes\my_game", "default"), save);
        Assert.Equal("My Game", Worlds.Facts(Layout, save).Title);
        Assert.True(File.Exists(In(save, Player)));
        var lone = Assert.Single(Worlds.Import(Layout, Path.Combine(Layout.Root, "Lone One") + @"\"));
        Assert.Equal(new GameWorld(@"universes\lone_one", "lone_one"), lone);
        Assert.Equal("Lone One", Worlds.Facts(Layout, lone).Title);
        Assert.Equal("{}", File.ReadAllText(Path.Combine(Layout.Root, "Lone One", "config.json")));
    }

    [Theory]
    [InlineData("readme.txt")]
    [InlineData("../../outside.txt")]
    public void WhatIsNoWorldIsRefused(string entry)
    {
        var zip = Path.Combine(Layout.Root, "Other.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create)) archive.CreateEntry(entry);
        Assert.ThrowsAny<Exception>(() => Worlds.Import(Layout, zip));
        Assert.Empty(Worlds.All(Layout));
        Assert.False(File.Exists(Path.Combine(Layout.ServerFolder, "outside.txt")));
        Assert.Empty(Hidden);
    }

    [Fact]
    public void ADeletedWorldTakesItsPlayersOnlyIfNobodySharesThem()
    {
        WriteTwoWorlds();
        Worlds.Delete(Layout, _default);
        Assert.Equal([_frag], Worlds.All(Layout));
        Assert.True(File.Exists(In(_frag, Player)));
        var copy = Worlds.Copy(Layout, _frag, "Copy");
        Worlds.Delete(Layout, copy);
        Assert.False(Directory.Exists(Worlds.UniverseFolder(Layout, copy.Universe)));
        using (File.Open(Path.Combine(Worlds.FolderOf(Layout, _frag), "db", "data"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => Worlds.Delete(Layout, _frag));
        Assert.True(File.Exists(In(_frag, Player)));
        Assert.Empty(Hidden);
    }

    [Fact]
    public void AWorldIsStartedByItsUniverse()
    {
        var args = string.Join(" ", _server.Options.Arguments());
        Assert.DoesNotContain("--universe", args);
        Assert.DoesNotContain("--backup ", args); // the server makes none by itself
        args = string.Join(" ", (_server.Options with { Universe = @"universes\frag" }).Arguments());
        Assert.EndsWith(@"--universe universes\frag --backup-dir manager-backup", args);
    }

    [Fact]
    public async Task SettingsOfARestingWorldAreSavedWhileAnotherRuns()
    {
        WriteTwoWorlds();
        var server = NewInstance();
        var rests = Worlds.Create(Layout, new WorldPlan("Rests", null));
        server.Start(_server.Options.JavaExe);
        try
        {
            for (var i = 0; i < 500 && server.Runner.State != ServerState.Running; i++) await Task.Delay(20);
            Assert.True(server.IsRunning(_default));
            Assert.False(server.IsRunning(rests));
            Assert.Throws<InvalidOperationException>(() => server.LoadWorld(rests));
            var edits = new ConfigEdits();
            edits.Set(["Seed"], 9);
            server.SaveConfig(Worlds.ConfigOf(Layout, rests), edits);
            Assert.False(server.HasWaitingConfig);
            Assert.Equal("9", Worlds.Facts(Layout, rests).Seed);
            server.SaveConfig(Worlds.ConfigOf(Layout, _default), edits);
            Assert.True(server.HasWaitingConfig);
        }
        finally { await server.Runner.StopAsync(TimeSpan.FromSeconds(20)); }
        Assert.Equal("9", Worlds.Facts(Layout, _default).Seed);
    }

    [Fact]
    public void TheFirstWorldOfANewServerHasItsName()
    {
        var layout = ServerLayout.At(Path.Combine(Layout.Root, "new"));
        Directory.CreateDirectory(layout.ServerFolder);
        Assert.True(Worlds.NameFirst(layout, "Sam’s Test 2"));
        var world = Assert.Single(Worlds.All(layout));
        Assert.Equal(new GameWorld("universe", "sam_s_test_2"), world);
        Assert.Equal("Sam’s Test 2", Worlds.Facts(layout, world).Title);
        Assert.Equal("sam_s_test_2", new ServerInstance(new ServerSettings { Name = "x", Folder = layout.Root }).DefaultWorld);
        Assert.False(Worlds.NameFirst(layout, "Renamed")); // it would be another, empty world
        Assert.Single(Worlds.All(layout));
    }

    [Fact]
    public void AServerThatHasRunKeepsItsWorlds()
    {
        var before = Worlds.All(Layout);
        Assert.False(Worlds.NameFirst(Layout, "Other"));
        Assert.Equal(before, Worlds.All(Layout));
    }
}
