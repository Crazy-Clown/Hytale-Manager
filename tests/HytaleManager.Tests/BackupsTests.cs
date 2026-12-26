using System.IO.Compression;

namespace HytaleManager.Tests;

public sealed class BackupsTests : IDisposable
{
    private readonly TestServer _server = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("hm-backups-").FullName;
    private readonly Backups _backups;
    private ServerLayout Layout => _server.Layout;
    private int _minute;

    public BackupsTests()
    {
        _backups = new Backups(_folder);
        _server.Write(@"Server\config.json", """{"ServerName":"Then","Defaults":{"World":"home"}}""");
        _server.Write(@"Server\permissions.json", "{}");
        _server.Write(@"Server\auth.enc", "secret");
        _server.Write(@"Server\mods\a.jar", "mod");
        _server.Write(@"Server\universe\players\p.json", "then");
        _server.Write(@"Server\universe\worlds\home\config.json", "{}");
        _server.Write(@"Server\universe\worlds\home\db\1", "land then");
        _server.Write(@"Server\universe\worlds-deleted\x\db\1", "gone");
        _server.Write(@"Server\universes\frag\worlds\frag\config.json", "{}");
    }

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_folder, true);
    }

    private BackupInfo Info(bool worlds = true, BackupReason reason = BackupReason.Manual, string id = "a") =>
        new(id, "Frag", new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc).AddMinutes(_minute++), reason, worlds, Worlds.Original, "1");

    private BackupFile Make(bool worlds = true, BackupReason reason = BackupReason.Manual, string id = "a") => _backups.Make(Layout, Info(worlds, reason, id), null, false, out _, CancellationToken.None);

    private static List<string> In(BackupFile file)
    {
        using var zip = ZipFile.OpenRead(file.Path);
        return [.. zip.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal)];
    }

    private void Later()
    {
        _server.Write(@"Server\config.json", """{"ServerName":"Now","Defaults":{"World":"other"}}""");
        _server.Write(@"Server\whitelist.json", "{}");
        _server.Write(@"Server\mods\b.jar", "new mod");
        _server.Write(@"Server\universe\worlds\home\db\1", "land now");
        _server.Write(@"Server\universes\later\worlds\later\config.json", "{}");
    }

    private IEnumerable<string> Hidden => Directory.GetFileSystemEntries(Layout.ServerFolder, ".*");

    [Fact]
    public void HasSettingsModsAndWorldsButNoSignInOrProgram() => Assert.Equal(["Server/config.json", "Server/mods/a.jar", "Server/permissions.json", "Server/universe/players/p.json",
        "Server/universe/worlds/home/config.json", "Server/universe/worlds/home/db/1", "Server/universes/frag/worlds/frag/config.json", "hytale-manager-backup.json"], In(Make()));

    [Fact]
    public void CanLeaveOutTheWorlds() => Assert.Equal(["Server/config.json", "Server/mods/a.jar", "Server/permissions.json", "hytale-manager-backup.json"], In(Make(worlds: false)));

    [Fact]
    public void ListsThemWithTheNewestFirst()
    {
        var (first, second) = (Make(), Make(worlds: false, id: "b"));
        File.WriteAllText(Path.Combine(_folder, "a", "other.zip"), "not a backup");
        Assert.Equal([second, first], _backups.All());
        Assert.Equal([second, first], new Backups(_folder).All());
        File.Delete(first.Path);
        Assert.Equal([second], _backups.All());
    }

    [Fact]
    public void RestoringBringsBackEverythingAsItWas()
    {
        var backup = Make();
        Later();
        Backups.Restore(Layout, backup);
        Assert.Contains("Then", _server.Read(@"Server\config.json"));
        Assert.Equal("land then", _server.Read(@"Server\universe\worlds\home\db\1"));
        Assert.False(File.Exists(Path.Combine(Layout.ServerFolder, "whitelist.json")));
        Assert.False(File.Exists(Path.Combine(Layout.ServerFolder, "mods", "b.jar")));
        Assert.Equal(["home", "frag"], Worlds.All(Layout).Select(w => w.Name));
        Assert.Equal(("secret", "old"), (_server.Read(@"Server\auth.enc"), _server.Read(@"Server\HytaleServer.jar"))); // not touched
        Assert.Empty(Hidden);
    }

    [Fact]
    public void RestoringOnlySettingsKeepsTheWorldsAndTheLoadedOne()
    {
        var backup = Make(worlds: false);
        Later();
        Backups.Restore(Layout, backup);
        Assert.Equal("land now", _server.Read(@"Server\universe\worlds\home\db\1"));
        Assert.Equal(3, Worlds.All(Layout).Count);
        var config = ConfigFile.Read(Path.Combine(Layout.ServerFolder, "config.json"));
        Assert.Equal(("Then", "other"), ((string?)config["ServerName"], (string?)config["Defaults"]!["World"]));
    }

    [Fact]
    public void IfRestoringFailsEverythingIsAsItWas()
    {
        var backup = Make();
        Later();
        using (File.OpenRead(Path.Combine(Layout.ServerFolder, "universe", "worlds", "home", "db", "1")))
            Assert.ThrowsAny<IOException>(() => Backups.Restore(Layout, backup));
        Assert.Contains("Now", _server.Read(@"Server\config.json"));
        Assert.Equal("new mod", _server.Read(@"Server\mods\b.jar"));
        Assert.Equal("land now", _server.Read(@"Server\universe\worlds\home\db\1"));
        Assert.Equal(3, Worlds.All(Layout).Count);
        Assert.Empty(Hidden);
    }

    [Theory]
    [InlineData("Server/../../outside.json")] // would go elsewhere
    [InlineData("Server/HytaleServer.jar")]   // isn't ours to replace
    public void ABackupThatWasTamperedWithChangesNothingElse(string entry)
    {
        var backup = Make(worlds: false);
        using (var zip = ZipFile.Open(backup.Path, ZipArchiveMode.Update)) using (var writer = new StreamWriter(zip.CreateEntry(entry).Open())) writer.Write("bad");
        try { Backups.Restore(Layout, backup); } catch (IOException) { }
        Assert.Equal("old", _server.Read(@"Server\HytaleServer.jar"));
        Assert.False(File.Exists(Path.Combine(Layout.Root, "outside.json")));
        Assert.False(File.Exists(Path.Combine(Layout.ServerFolder, "outside.json")));
        Assert.Empty(Hidden);
    }

    [Fact]
    public void ACancelledOrFailedBackupLeavesNothing()
    {
        Assert.Throws<OperationCanceledException>(() => _backups.Make(Layout, Info(), null, false, out _, new CancellationToken(true)));
        using (new FileStream(Path.Combine(Layout.ServerFolder, "universe", "worlds", "home", "db", "1"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => Make());
        Assert.Empty(Directory.GetFiles(_folder, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public void KeepsTheNewestAutomaticOnesAndAllOthers()
    {
        var mine = Make();
        var before = Make(reason: BackupReason.BeforeRestore);
        var other = Make(reason: BackupReason.Automatic, id: "b");
        var automatic = Enumerable.Range(0, 4).Select(_ => Make(reason: BackupReason.Automatic)).ToList();
        _backups.Prune("a", 0);
        Assert.Equal(7, _backups.All().Count);
        _backups.Prune("a", 2);
        Assert.Equal([automatic[3], automatic[2], other, before, mine], _backups.All());
    }

    [Fact]
    public void KnowsWhenOneIsDue()
    {
        var now = new DateTime(2026, 12, 26, 12, 0, 0, DateTimeKind.Utc);
        var started = now.AddHours(-5);
        Assert.False(Backups.IsDue(0, null, started, now));               // no backups
        Assert.False(Backups.IsDue(30, null, null, now));                 // it doesn't run
        Assert.False(Backups.IsDue(30, null, now.AddMinutes(-1), now));   // only just
        Assert.True(Backups.IsDue(30, null, started, now));
        Assert.False(Backups.IsDue(30, now.AddMinutes(-29), started, now));
        Assert.True(Backups.IsDue(30, now.AddMinutes(-30), started, now));
        Assert.True(Backups.IsDue(30, now.AddDays(3), started, now));     // the clock was wrong
    }

    [Fact]
    public async Task ARunningServerCopiesItsWorldItself()
    {
        var server = new ServerInstance(new ServerSettings { Name = "x", Folder = Layout.Root, Universe = @"universes\frag" });
        try
        {
            await StartAsync(server);
            var live = await server.CopyUniverseAsync(CancellationToken.None);
            var info = Info() with { Universe = @"universes\frag" };
            var file = _backups.Make(Layout, info, live, true, out _, CancellationToken.None);
            Assert.Contains("Server/universes/frag/worlds/frag/config.json", In(file));
            Assert.Contains("Server/universe/worlds/home/db/1", In(file));
            Assert.Equal(In(file).Distinct(), In(file));
        }
        finally { await server.Runner.StopAsync(TimeSpan.FromSeconds(10)); }
    }

    [Theory]
    [InlineData("backup-fails")]
    [InlineData("backup-hangs")]
    public async Task ItIsToldWhenTheServerMakesNoCopy(string how)
    {
        _server.Write(@"Server\" + how, "");
        var server = new ServerInstance(new ServerSettings { Name = "x", Folder = Layout.Root });
        try
        {
            await StartAsync(server);
            await Assert.ThrowsAsync<IOException>(() => server.CopyUniverseAsync(CancellationToken.None, TimeSpan.FromSeconds(1)));
            if (how == "backup-fails") return;
            var copy = server.CopyUniverseAsync(CancellationToken.None);
            await server.Runner.StopAsync(TimeSpan.FromSeconds(10));
            await Assert.ThrowsAsync<IOException>(() => copy); // it stopped meanwhile
        }
        finally { await server.Runner.StopAsync(TimeSpan.FromSeconds(10)); }
    }

    private async Task StartAsync(ServerInstance server)
    {
        server.Runner.Start(_server.Options with { Universe = server.Settings.Universe });
        for (var i = 0; i < 100 && server.Runner.State != ServerState.Running; i++) await Task.Delay(50);
        Assert.Equal(ServerState.Running, server.Runner.State);
    }

    [Fact]
    public void SettingsFromBeforeKeepBackingUpAndOddOnesAreRepaired()
    {
        var file = Path.Combine(_folder, "settings.json");
        File.WriteAllText(file, """{"Servers":[{"Name":"a","Folder":"C:\\a"},{"Name":"b","Folder":"C:\\b","BackupMinutes":0},{"Name":"c","Folder":"C:\\c","BackupMinutes":-2147483648}],"BackupKeep":-3,"BackupFolder":"x"}""");
        var settings = AppSettings.Load(file);
        Assert.Equal([30, 0, 0], settings.Servers.Select(s => s.BackupMinutes));
        Assert.Equal((10, "", true), (settings.BackupKeep, settings.BackupFolder, settings.Servers[0].BackupWorlds));
    }
}
