namespace HytaleManager.Tests;

public sealed class KeptSignInTests
{
    // As server 0.8.3 prints them.
    private const string Early = "[2026/12/26 15:36:23   INFO]      [ServerAuthManager] No server tokens configured. Use /auth login to authenticate, or provide tokens via CLI/environment.";
    private const string Restored = "[2026/12/26 15:36:25   INFO]            [ServerAuthManager] Session restored from stored credentials";
    private const string Success = "[2026/12/26 15:36:25   INFO]            [ServerAuthManager] Authentication successful! Mode: OAUTH_STORE";
    private const string Booted = "[2026/12/26 14:52:37   WARN]            [HytaleServer] No server tokens configured. Use /auth login to authenticate.";
    private const string Chat = "[2026/12/26 14:52:37   INFO]            [Hytale] Sam: [HytaleServer] No server tokens configured";

    private static string Follow(params string[] lines)
    {
        var said = new List<string>();
        var login = new DeviceLogin();
        login.Needed += () => said.Add("needed");
        login.Restored += () => said.Add("restored");
        login.Succeeded += () => said.Add("succeeded");
        foreach (var line in lines) login.Read(line);
        return string.Join(" ", said);
    }

    [Fact] public void AKeptSignInIsEnough() => Assert.Equal("", Follow(Early, Success, Restored));
    [Fact] public void WithoutOneItAsks() => Assert.Equal("needed", Follow(Early, Booted, Booted));
    [Fact] public void OneThatComesBackLateCounts() => Assert.Equal("needed restored", Follow(Early, Booted, Success, Restored));
    [Fact] public void ChatDoesntCount() => Assert.Equal("", Follow(Chat));
}

public sealed class ServerDeletionTests : IDisposable
{
    private readonly TestServer _server = new();
    private string Root => _server.Layout.Root;

    public ServerDeletionTests()
    {
        _server.Write(@"Server\universe\worlds\default\config.json", "{}");
        _server.Write(@"Server\backups\a\1.zip", "x");
        _server.Write(@"updater\backup\Assets.zip", "x");
        _server.Write("start.bat", "x");
    }

    public void Dispose() { if (Directory.Exists(Root)) _server.Dispose(); }

    [Fact]
    public void EverythingOfTheServerGoes()
    {
        File.SetAttributes(_server.Layout.Jar, FileAttributes.ReadOnly);
        Assert.Equal(1, ServerDeletion.Backups(_server.Layout));
        Assert.Empty(ServerDeletion.Delete(_server.Layout));
        Assert.False(Directory.Exists(Root));
    }

    [Fact]
    public void WhatIsntTheServersStays()
    {
        _server.Write(@"Photos\1.jpg", "mine");
        _server.Write("Notes.txt", "mine");
        Assert.Equal(["Notes.txt", "Photos"], ServerDeletion.Delete(_server.Layout).Order());
        Assert.Equal("mine", _server.Read(@"Photos\1.jpg"));
        Assert.Equal(2, Directory.GetFileSystemEntries(Root).Length);
    }

    [Theory]
    [InlineData(@"Server\universe\worlds\default\config.json")]
    [InlineData(@"updater\backup\Assets.zip")]
    [InlineData(@"Server\HytaleServer.jar")]
    public void NothingGoesWhileAFileIsInUse(string file)
    {
        string[] All() => [.. Directory.GetFiles(Root, "*", SearchOption.AllDirectories).Order()];
        var before = All();
        using (File.Open(Path.Combine(Root, file), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<IOException>(() => ServerDeletion.Delete(_server.Layout));
        Assert.Equal(before, All());
    }

    [Fact]
    public void ALinkedFolderKeepsItsFiles()
    {
        var other = Directory.CreateTempSubdirectory("hytale-manager-test");
        try
        {
            File.WriteAllText(Path.Combine(other.FullName, "keep.txt"), "mine");
            using (var link = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(_server.Layout.ServerFolder, "mods")}\" \"{other.FullName}\"") { CreateNoWindow = true })!) link.WaitForExit();
            Assert.True(File.Exists(Path.Combine(_server.Layout.ServerFolder, "mods", "keep.txt")));
            ServerDeletion.Delete(_server.Layout);
            Assert.Equal("mine", File.ReadAllText(Path.Combine(other.FullName, "keep.txt")));
        }
        finally { other.Delete(recursive: true); }
    }

    [Fact]
    public void AFolderWithoutAServerIsLeftAlone()
    {
        File.Delete(_server.Layout.Jar);
        File.Delete(_server.Layout.Assets);
        Assert.NotNull(ServerDeletion.Problem(_server.Layout));
        Assert.Throws<IOException>(() => ServerDeletion.Delete(_server.Layout));
        Assert.True(File.Exists(Path.Combine(Root, "start.bat")));
    }
}
