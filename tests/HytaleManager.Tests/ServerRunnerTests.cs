using System.Collections.Concurrent;

namespace HytaleManager.Tests;

public sealed class ServerRunnerTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private readonly TestServer _server = new();
    private readonly ConcurrentQueue<string> _lines = new();
    private readonly ConcurrentQueue<string> _notices = new();
    private readonly ServerRunner _runner = new((_, _) => Task.CompletedTask);

    public ServerRunnerTests()
    {
        _runner.Output += _lines.Enqueue;
        _runner.Notice += _notices.Enqueue;
    }

    public void Dispose()
    {
        _runner.Kill();
        _runner.Finished.Wait(Limit);
        _server.Dispose();
    }

    private static async Task Until(Func<bool> condition)
    {
        var end = DateTime.UtcNow + Limit;
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < end, "It took too long.");
            await Task.Delay(20);
        }
    }

    private int Starts => _lines.Count(l => l.StartsWith("JAR "));

    private async Task StartAsync(LaunchOptions? options = null)
    {
        _runner.Start(options ?? _server.Options);
        await Until(() => _runner.State == ServerState.Running);
    }

    [Fact]
    public async Task StartsAndStopsCleanly()
    {
        await StartAsync();
        Assert.NotNull(_runner.ProcessId);
        Assert.True(await _runner.StopAsync(Limit));
        Assert.Equal(ServerState.Stopped, _runner.State);
        Assert.Contains("GOT /stop", _lines);
        Assert.DoesNotContain(_lines, l => l.Contains('\x1b')); // no colour codes
        Assert.Equal(1, Starts);
    }

    [Fact]
    public async Task StopTypedInTheConsoleIsNotACrash()
    {
        await StartAsync();
        _runner.SendCommand("/stop");
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(1, Starts);
    }

    [Fact]
    public async Task AccentsArriveWhole()
    {
        await StartAsync();
        _runner.SendCommand("say Héllo — 你好");
        await Until(() => _lines.Contains("GOT say Héllo — 你好"));
    }

    [Fact]
    public async Task ExitCode8InstallsTheUpdateAndStartsAgain()
    {
        await StartAsync();
        _runner.SendCommand("/update apply --confirm");
        await Until(() => _lines.Contains("JAR new"));
        Assert.Equal("new assets", _server.Read("Assets.zip"));
        Assert.Equal("mine", _server.Read(@"Server\config.json"));
        Assert.False(Directory.Exists(_server.Layout.Staging));
        Assert.True(await _runner.StopAsync(Limit));
    }

    [Fact]
    public async Task ExitCode8WithoutAnUpdateDoesNotGoRoundForever()
    {
        await StartAsync();
        for (var start = 1; start <= 1 + CrashRestarts.MaxPerHour; start++)
        {
            await Until(() => Starts == start && _runner.State == ServerState.Running);
            _runner.SendCommand("exit 8");
        }
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(1 + CrashRestarts.MaxPerHour, Starts);
    }

    [Fact]
    public async Task CrashStartsItAgainOnlyIfWanted()
    {
        await StartAsync();
        _runner.SendCommand("exit 1");
        await Until(() => Starts == 2);
        Assert.True(await _runner.StopAsync(Limit));

        await StartAsync(_server.Options with { RestartAfterCrash = false });
        _runner.SendCommand("exit 1");
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(3, Starts);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(ExitCodes.Interrupted)]
    public async Task SomeExitsAreNotWorthARestart(int code)
    {
        await StartAsync();
        _runner.SendCommand($"exit {code}");
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(1, Starts);
        Assert.Contains(ExitCodes.Hopeless(code) ?? "The server has stopped.", _notices);
    }

    [Fact]
    public async Task SaysThatItNeedsASignIn()
    {
        var needed = 0;
        _runner.LoginNeeded += () => needed++;
        await StartAsync();
        await Until(() => needed == 1);
    }

    [Fact]
    public async Task AServerThatKeptItsSignInIsntAskedForItAgain()
    {
        _server.Write(@"Server\auth.enc", "kept");
        var needed = 0;
        _runner.LoginNeeded += () => needed++;
        await StartAsync();
        Assert.True(await _runner.StopAsync(Limit)); // all it printed was read
        Assert.Equal(0, needed);
    }

    [Fact]
    public async Task CrashRightAfterAnUpdateLeavesItStopped()
    {
        _server.Write(@"updater\staging\Server\HytaleServer.jar", "broken");
        _server.Write(@"Server\crash-at-start", "");
        _runner.Start(_server.Options);
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(1, Starts);
        Assert.Contains(_notices, n => n.Contains(_server.Layout.UpdateBackup));
    }

    [Fact]
    public async Task StopCallsOffARestart()
    {
        var runner = new ServerRunner(Task.Delay);
        _server.Write(@"Server\crash-at-start", "");
        runner.Start(_server.Options);
        await Until(() => runner.State == ServerState.WaitingToRestart);
        Assert.True(await runner.StopAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(ServerState.Stopped, runner.State);
    }

    [Fact]
    public async Task ServerThatHangsCanBeEnded()
    {
        await StartAsync();
        _runner.SendCommand("hang");
        await Until(() => _lines.Contains("GOT hang"));
        Assert.False(await _runner.StopAsync(TimeSpan.FromMilliseconds(300)));
        _runner.Kill();
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(1, Starts);
    }

    [Fact]
    public async Task SecondServerFromTheSameFolderIsRefused()
    {
        await StartAsync();
        Assert.Throws<InvalidOperationException>(() => new ServerRunner().Start(_server.Options));
    }

    [Fact]
    public async Task JavaThatDoesNotStartIsReported()
    {
        _runner.Start(_server.Options with { JavaExe = Path.Combine(_server.Layout.Root, "no-java.exe") });
        await _runner.Finished.WaitAsync(Limit);
        Assert.Equal(ServerState.Stopped, _runner.State);
        Assert.Single(_notices);
    }

    [Fact]
    public async Task SignInIsShownAndKept()
    {
        LoginPrompt? prompt = null;
        _runner.LoginPrompted += p => prompt = p;
        await StartAsync();
        _runner.SendCommand(DeviceLogin.Command);
        await Until(() => _lines.Contains("GOT " + DeviceLogin.KeepCommand));
        Assert.Equal(new LoginPrompt("https://oauth.accounts.hytale.com/oauth2/device/verify?user_code=DaupF9Nq", "DaupF9Nq"), prompt);
    }
}
