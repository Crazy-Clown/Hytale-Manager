namespace HytaleManager.Tests;

/// <summary>A server folder with small stand-ins for Hytale's files.</summary>
public sealed class TestServer : IDisposable
{
    public ServerLayout Layout { get; } = new(Path.Combine(Path.GetTempPath(), "HytaleManagerTests", Guid.NewGuid().ToString("N")));

    public LaunchOptions Options => new(Layout, Path.Combine(AppContext.BaseDirectory, "FakeServer.exe"));

    public TestServer()
    {
        Write(@"Server\HytaleServer.jar", "old");
        Write("Assets.zip", "old assets");
        Write(@"Server\config.json", "mine");
    }

    public void Write(string path, string text)
    {
        path = Path.Combine(Layout.Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public string Read(string path) => File.ReadAllText(Path.Combine(Layout.Root, path));

    public void Dispose() => Directory.Delete(Layout.Root, recursive: true);
}
