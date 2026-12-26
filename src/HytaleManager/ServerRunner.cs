using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace HytaleManager;

public enum ServerState { Stopped, Updating, Starting, Running, Stopping, WaitingToRestart }

/// <summary>
/// Runs one Hytale server and keeps it running: puts its updates in place and starts it again after them, and after a crash.
/// Its console is redirected, so commands can be sent and it can be stopped cleanly. All events come on background threads.
/// </summary>
public sealed partial class ServerRunner
{
    /// <summary>A crash this soon after an update is blamed on the update, as in Hytale's own start script.</summary>
    private static readonly TimeSpan SoonAfterUpdate = TimeSpan.FromSeconds(30);

    private readonly Lock _lock = new();
    private readonly Func<TimeSpan, CancellationToken, Task> _wait;
    private readonly CrashRestarts _crashes = new();

    private Process? _process;           // only while it runs
    private bool _stopRequested;
    private CancellationTokenSource _stop = new();
    private DeviceLogin _login = new();
    private Task _loop = Task.CompletedTask;
    private ServerState _state = ServerState.Stopped;

    /// <param name="wait">How to wait before a restart; tests don't.</param>
    public ServerRunner(Func<TimeSpan, CancellationToken, Task>? wait = null) => _wait = wait ?? Task.Delay;

    /// <summary>A line the server printed, without colour codes.</summary>
    public event Action<string>? Output;

    /// <summary>Something Hytale Manager itself has to say about the server.</summary>
    public event Action<string>? Notice;

    /// <summary>Called before every start, also one after a crash, while nothing has the server's files open.</summary>
    public Action? BeforeLaunch { get; init; }

    /// <summary>Gets what the server signs in with, before every start. Null if it has a sign-in of its own, or none.</summary>
    public Func<CancellationToken, Task<GameSession?>>? NewSession { get; init; }

    public event Action<ServerState>? StateChanged;
    public event Action<LoginPrompt>? LoginPrompted;
    public event Action? LoginSucceeded;
    public event Action? LoginNeeded;

    /// <summary>The server found the sign-in it had kept.</summary>
    public event Action? LoginRestored;

    /// <summary>The running server can't renew its sign-in any more.</summary>
    public event Action? LoginLost;

    public ServerState State { get { lock (_lock) return _state; } }

    public int? ProcessId { get { lock (_lock) return _process?.Id; } }

    /// <summary>Done when the server has stopped and won't be started again.</summary>
    public Task Finished { get { lock (_lock) return _loop; } }

    public void Start(LaunchOptions options)
    {
        lock (_lock)
        {
            if (!_loop.IsCompleted) throw new InvalidOperationException(T("The server is already running."));
            if (options.Layout.Problem() is { } problem) throw new InvalidOperationException(problem);
            if (options.Layout.IsInUse())
                throw new InvalidOperationException(T("A server is already running from this folder, started by something else. Stop that one first."));
            _stopRequested = false;
            _stop = new CancellationTokenSource();
            _crashes.Reset();
            var token = _stop.Token;
            _loop = Task.Run(() => KeepRunningAsync(options, token));
        }
    }

    private async Task KeepRunningAsync(LaunchOptions options, CancellationToken stop)
    {
        try
        {
            while (await RunOnceAsync(options, stop).ConfigureAwait(false)) { }
        }
        catch (OperationCanceledException) { } // stopped while waiting to start again
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            Notice?.Invoke(T($"The server could not be started: {ex.Message}"));
        }
        finally { SetState(ServerState.Stopped); }
    }

    /// <summary>One run of the server, from start to exit. True if it is to be started again.</summary>
    private async Task<bool> RunOnceAsync(LaunchOptions options, CancellationToken stop)
    {
        BeforeLaunch?.Invoke();
        var updated = false;
        if (StagedUpdate.IsReady(options.Layout))
        {
            SetState(ServerState.Updating);
            Notice?.Invoke(T("Installing the update the server downloaded..."));
            StagedUpdate.Apply(options.Layout);
            updated = true;
        }

        SetState(ServerState.Starting);
        var session = NewSession == null ? null : await NewSession(stop).ConfigureAwait(false);
        var ran = Stopwatch.StartNew();
        if (Launch(options, session) is not { } process) return false;
        int code;
        using (process)
        {
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false); // and until all it printed was read
            code = process.ExitCode;
            lock (_lock) _process = null;
        }

        bool asked;
        lock (_lock) asked = _stopRequested;
        if (asked || code is ExitCodes.Normal or ExitCodes.Interrupted)
        {
            Notice?.Invoke(T("The server has stopped."));
            return false;
        }
        if (code == StagedUpdate.ExitCode && StagedUpdate.IsReady(options.Layout)) return true;

        // An exit for an update that isn't there counts as a crash, so it can't go round forever.
        Notice?.Invoke(T($"The server stopped unexpectedly (exit code {code})."));
        if (updated && ran.Elapsed < SoonAfterUpdate)
        {
            Notice?.Invoke(T($"This was right after an update, so it is not started again. The previous version is in {options.Layout.UpdateBackup}"));
            return false;
        }
        if (ExitCodes.Hopeless(code) is { } reason)
        {
            Notice?.Invoke(reason);
            return false;
        }
        if (!options.RestartAfterCrash) return false;
        if (_crashes.Next(DateTime.UtcNow) is not { } wait)
        {
            Notice?.Invoke(T($"It was started again {CrashRestarts.MaxPerHour} times within an hour already, so it is left stopped."));
            return false;
        }
        Notice?.Invoke(T($"Starting it again in {wait.TotalSeconds:0} seconds."));
        SetState(ServerState.WaitingToRestart);
        await _wait(wait, stop).ConfigureAwait(false);
        return true;
    }

    /// <summary>Starts the process, or returns null if the server was told to stop meanwhile.</summary>
    private Process? Launch(LaunchOptions options, GameSession? session)
    {
        var utf8 = new UTF8Encoding(false);
        var info = new ProcessStartInfo(options.JavaExe)
        {
            WorkingDirectory = options.Layout.ServerFolder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
            StandardErrorEncoding = utf8,
        };
        foreach (var argument in options.Arguments()) info.ArgumentList.Add(argument);
        // Not as arguments, which every program on the PC can see.
        if (session != null) (info.Environment["HYTALE_SERVER_SESSION_TOKEN"], info.Environment["HYTALE_SERVER_IDENTITY_TOKEN"]) = (session.SessionToken, session.IdentityToken);

        var login = new DeviceLogin();
        login.Prompted += p => LoginPrompted?.Invoke(p);
        login.Succeeded += () =>
        {
            SendCommand(DeviceLogin.KeepCommand);
            LoginSucceeded?.Invoke();
        };
        login.Needed += () => LoginNeeded?.Invoke();
        login.Restored += () => LoginRestored?.Invoke();
        login.Lost += () => LoginLost?.Invoke();
        var process = new Process { StartInfo = info };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data, login); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) OnLine(e.Data, login); };

        lock (_lock)
        {
            if (_stopRequested) { process.Dispose(); return null; }
            try { process.Start(); }
            catch { process.Dispose(); throw; }
            _process = process;
            _login = login;
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        return process;
    }

    private void OnLine(string line, DeviceLogin login)
    {
        line = ColourCodes().Replace(line, "");
        Output?.Invoke(line);
        if (State == ServerState.Starting && line.Contains("Hytale Server Booted!", StringComparison.OrdinalIgnoreCase)) SetState(ServerState.Running);
        login.Read(line);
    }

    /// <summary>Sends a line to the server's console. False if it isn't running.</summary>
    public bool SendCommand(string command)
    {
        var isStop = command.Trim().TrimStart('/').Equals("stop", StringComparison.OrdinalIgnoreCase);
        lock (_lock)
        {
            if (_process == null) return false;
            if (isStop) _stopRequested = true;
            _login.CommandSent(command);
            try
            {
                _process.StandardInput.WriteLine(command);
                _process.StandardInput.Flush();
            }
            catch (IOException) { return false; } // just exited
        }
        if (isStop) SetState(ServerState.Stopping);
        return true;
    }

    /// <summary>Tells the server to save and stop, or calls off a restart. True once it has stopped, false if it takes longer than this.</summary>
    public async Task<bool> StopAsync(TimeSpan timeout)
    {
        Task loop;
        lock (_lock)
        {
            loop = _loop;
            _stopRequested = true;
            _stop.Cancel();
        }
        SendCommand("/stop");
        return await Task.WhenAny(loop, Task.Delay(timeout)).ConfigureAwait(false) == loop;
    }

    /// <summary>Ends the server at once, without saving.</summary>
    public void Kill()
    {
        lock (_lock)
        {
            _stopRequested = true;
            _stop.Cancel();
            try { _process?.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { } // just exited
        }
    }

    private void SetState(ServerState state)
    {
        lock (_lock)
        {
            if (_state == state) return;
            // A late "booted" or "stopping" must not hide that the server has stopped.
            if (state is ServerState.Running or ServerState.Stopping && _process == null) return;
            if (state == ServerState.Running && _state != ServerState.Starting) return;
            _state = state;
        }
        StateChanged?.Invoke(state);
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex ColourCodes();
}
