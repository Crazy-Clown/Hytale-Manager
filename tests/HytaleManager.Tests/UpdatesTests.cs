using System.IO.Compression;

namespace HytaleManager.Tests;

public sealed class UpdatesTests : IDisposable
{
    private const string Kim = "11111111-1111-1111-1111-111111111111", Alex = "22222222-2222-2222-2222-222222222222";
    private static readonly DateTime Start = new(2026, 12, 26, 8, 0, 0);
    private readonly TestServer _server = new();

    public void Dispose() => _server.Dispose();

    // As server 0.8.3 prints them; the quote after the name is missing there in the first one.
    private static string Joins(string name, string id) => $"[2026/12/26 15:36:46   INFO]              [Universe|P] Adding player '{name} ({id})";
    private static string Leaves(string name, string id) => $"[2026/12/26 15:37:24   INFO]                   [Universe|P] Removing player '{name}' ({id})";

    [Fact]
    public void ItIsQuietFromWhenTheLastPlayerLeft()
    {
        var players = new PlayerActivity(Start);
        Assert.Equal(TimeSpan.FromMinutes(30), players.QuietFor(Start.AddMinutes(30)));
        players.OnLine(Joins("Kim", Kim), Start.AddMinutes(40));
        players.OnLine(Joins("Alex (the 2nd)", Alex), Start.AddMinutes(41));
        Assert.Equal(2, players.Online);
        players.OnLine(Leaves("Kim", Kim), Start.AddMinutes(50));
        Assert.Equal(TimeSpan.Zero, players.QuietFor(Start.AddMinutes(300)));
        players.OnLine(Leaves("Alex (the 2nd)", Alex), Start.AddMinutes(300));
        Assert.Equal(TimeSpan.FromMinutes(20), players.QuietFor(Start.AddMinutes(320)));

        players.OnLine(Joins("Kim", Kim), Start.AddMinutes(330));
        players.Nobody(Start.AddMinutes(340)); // it crashed
        Assert.Equal(TimeSpan.FromMinutes(5), players.QuietFor(Start.AddMinutes(345)));
        players.Nobody(Start.AddMinutes(350));
        Assert.Equal(TimeSpan.FromMinutes(20), players.QuietFor(Start.AddMinutes(360)));
        Assert.Equal(TimeSpan.FromMinutes(20), PlayerActivity.QuietEverywhere(Start, [new PlayerActivity(Start), players], Start.AddMinutes(360)));
    }

    [Fact]
    public void ChatAndOtherLinesDontCount()
    {
        var players = new PlayerActivity(Start);
        players.OnLine($"[2026/12/26 15:36:46   INFO]  [Chat] Kim: [Universe|P] Adding player 'x ({Alex})", Start.AddMinutes(1));
        players.OnLine($"[2026/12/26 15:37:24   INFO]  [PlayerSystems] Removing player 'Kim (Kim)' from world 'Frag' ({Kim})", Start.AddMinutes(1));
        players.OnLine("[2026/12/26 15:38:35   INFO]  [World|Frag] Removing players...", Start.AddMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(10), players.QuietFor(Start.AddMinutes(10)));
    }

    [Theory]
    [InlineData("default (0): : (empty)", 0)]
    [InlineData("My World (2) (12): : Alex, Kim", 12)]
    [InlineData("[2026/12/26 15:36:46   INFO]  [Chat] Kim: default (0): : (empty)", null)]
    [InlineData("Hello", null)]
    public void TheAnswerToWhoIsCounted(string line, int? count) => Assert.Equal(count, PlayerActivity.WhoCount(line));

    [Fact]
    public async Task TheServerIsAskedWhoIsOn()
    {
        _server.Write(@"Server\config.json", "{}");
        var server = new ServerInstance(new ServerSettings { Name = "x", Folder = _server.Layout.Root });
        Assert.Null(await server.CountPlayersAsync());
        server.Start(_server.Options.JavaExe);
        for (var i = 0; i < 500 && server.Runner.State != ServerState.Running; i++) await Task.Delay(20);
        Assert.Equal(0, await server.CountPlayersAsync());
        _server.Write(@"Server\players", "default (1): : Kim\nFrag (2): : Alex, Sam");
        Assert.Equal(3, await server.CountPlayersAsync());
        await server.Runner.StopAsync(TimeSpan.FromSeconds(20));
    }

    [Fact]
    public void APackageSaysWhichServerIsInIt()
    {
        var package = Path.Combine(_server.Layout.Root, "release_2026.99.zip");
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            using var jar = new MemoryStream();
            using (var inner = new ZipArchive(jar, ZipArchiveMode.Create, leaveOpen: true))
            using (var text = new StreamWriter(inner.CreateEntry("META-INF/MANIFEST.MF").Open())) text.Write("Manifest-Version: 1.0\nImplementation-Version: 0.9.1\n");
            using var entry = zip.CreateEntry("Server/HytaleServer.jar").Open();
            entry.Write(jar.ToArray());
        }
        Assert.Equal("0.9.1", ServerPackage.VersionOf(package)?.Text);
        Assert.Null(ServerPackage.VersionOf(Path.Combine(_server.Layout.Root, "none.zip")));
    }

    [Fact]
    public void NothingIsInstalledByItselfUnlessAskedFor()
    {
        var (app, server) = (new AppSettings(), new ServerSettings());
        Assert.True(app.CheckForAppUpdates && server.CheckForUpdates);
        Assert.False(app.AutoInstallAppUpdates);
        Assert.Equal((UpdateMode.Tell, 90, 120), (server.UpdateMode, server.QuietMinutes, app.AppQuietMinutes));
    }

    [Fact]
    public void ADurationKeepsTheUnitThatFits()
    {
        using var field = new DurationField("x", 5) { Minutes = 2880 };
        Assert.Equal(2880, field.Minutes);
        field.Minutes = 1;
        Assert.Equal(5, field.Minutes);
        Assert.Equal(("90 minutes", "2 hours", "3 days"), (DurationField.TextOf(90), DurationField.TextOf(120), DurationField.TextOf(4320)));
    }
}
