namespace HytaleManager;

/// <summary>A server in the list, with what is going on with it. Its runner's events come on other threads.</summary>
public sealed class ServerInstance
{
    public ServerSettings Settings { get; }
    public ServerRunner Runner { get; }
    public ConsoleLog Console { get; } = new();
    public CommandHistory History { get; } = new();

    public PlayerActivity Players { get; } = new(DateTime.Now);

    /// <summary>The sign-in the server is waiting for.</summary>
    public LoginPrompt? Prompt { get; private set; }

    /// <summary>Nobody can join until it is authorized.</summary>
    public bool NeedsLogin { get; private set; }

    /// <summary>It was authorized, but couldn't renew that. Those who play can go on; it has to be started again before others can join.</summary>
    public bool LostLogin { get; private set; }

    /// <summary>When it was started, while it runs.</summary>
    public DateTime? StartedAt { get; private set; }

    public ServerVersion? Installed { get; private set; }

    /// <summary>Its files are being replaced, so it can't be started.</summary>
    public bool IsInstalling { get; set; }

    /// <summary>What is being done with its files while it is stopped, such as copying a world. It can't be started then.</summary>
    public string? Busy { get; set; }

    /// <summary>Something here changed. Comes on any thread.</summary>
    public event Action? Changed;

    /// <summary>Changes to config files that are saved, and are written once the server has stopped: a running server overwrites its files when it stops.</summary>
    private readonly Dictionary<string, ConfigEdits> _waiting = new(StringComparer.OrdinalIgnoreCase);

    private readonly HytaleAccount? _account;

    /// <summary>What is kept on the disk; null in tests that don't need it.</summary>
    public ServerLogs? Logs { get; }

    /// <param name="account">The sign-in that servers without one of their own use.</param>
    public ServerInstance(ServerSettings settings, HytaleAccount? account = null, ServerLogs? logs = null)
    {
        (Settings, _account, Logs) = (settings, account, logs);
        Runner = new ServerRunner { BeforeLaunch = WriteWaiting, NewSession = NewSessionAsync };
        Runner.Output += Console.AddOutput;
        Runner.Output += line =>
        {
            Players.OnLine(line, DateTime.Now);
            Logs?.OnLine(line, () => WorldTitle);
        };
        Runner.Notice += Note;
        Runner.LoginPrompted += p => { Prompt = p; Changed?.Invoke(); };
        Runner.LoginSucceeded += () => { Prompt = null; NeedsLogin = false; Changed?.Invoke(); };
        Runner.LoginRestored += () => { NeedsLogin = false; Changed?.Invoke(); };
        Runner.LoginNeeded += () => { Prompt = null; NeedsLogin = true; Changed?.Invoke(); };
        Runner.LoginLost += () => { LostLogin = true; Changed?.Invoke(); };
        Runner.StateChanged += state =>
        {
            if (state == ServerState.Starting) StartedAt = DateTime.UtcNow;
            if (state is not (ServerState.Running or ServerState.Stopping)) { Players.Nobody(DateTime.Now); Logs?.Nobody(); }
            if (state is ServerState.Stopped or ServerState.WaitingToRestart or ServerState.Updating) { StartedAt = null; Prompt = null; NeedsLogin = LostLogin = false; }
            if (state == ServerState.Stopped)
            {
                WriteWaiting();
                ReadVersion(); // it may have updated itself
            }
            Changed?.Invoke();
        };
    }

    /// <summary>Whether it starts with the sign-in all servers share. One that has a sign-in of its own keeps it until that stops working.</summary>
    public bool UsesAccount => Settings.UseAccount || !File.Exists(Path.Combine(Layout.ServerFolder, "auth.enc"));

    private async Task<GameSession?> NewSessionAsync(CancellationToken stop)
    {
        if (_account is not { IsSignedIn: true } || !UsesAccount) return null;
        try
        {
            var session = await _account.NewSessionAsync(stop).ConfigureAwait(false);
            Settings.UseAccount = true;
            return session;
        }
        catch (HytaleAccountException ex)
        {
            Note(T($"The server starts without being authorized. {ex.Message}"));
            return null;
        }
    }

    public ServerLayout Layout => ServerLayout.At(Settings.Folder);

    public bool IsStopped => Runner.Finished.IsCompleted;

    public void Note(string text)
    {
        Console.Add($"[Hytale Manager] {text}", LineLevel.Manager);
        Logs?.Note(text);
        AppLog.Write($"“{Settings.Name}”: {text}");
    }

    public void ReadVersion()
    {
        Installed = ServerVersion.OfJar(Layout.Jar);
        Changed?.Invoke();
    }

    /// <summary>Saves changes to a config file: now, or as soon as the server has stopped.</summary>
    /// <exception cref="Exception">The file can't be read or written.</exception>
    public void SaveConfig(string file, ConfigEdits edits)
    {
        lock (_waiting)
        {
            if (IsStopped || !IsFileInUse(file)) { ConfigFile.Write(file, edits); return; }
            if (!_waiting.TryGetValue(file, out var waiting)) _waiting[file] = waiting = new ConfigEdits();
            waiting.AddAll(edits);
        }
    }

    /// <summary>Whether saved changes wait for the server to stop.</summary>
    public bool HasWaitingConfig { get { lock (_waiting) return _waiting.Count > 0; } }

    /// <summary>A config file as it will be, with the changes that are still waiting.</summary>
    public System.Text.Json.Nodes.JsonObject ReadConfig(string file)
    {
        lock (_waiting)
        {
            var root = ConfigFile.Read(file);
            if (_waiting.TryGetValue(file, out var waiting)) waiting.ApplyTo(root);
            return root;
        }
    }

    private void WriteWaiting()
    {
        lock (_waiting)
        {
            foreach (var (file, edits) in _waiting.ToList())
            {
                try
                {
                    ConfigFile.Write(file, edits);
                    _waiting.Remove(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    Note(T($"The new settings could not be written to {file}. {ex.Message}")); // tried again at the next start or stop
                }
            }
        }
    }

    /// <summary>Whether the running server can overwrite this file. It doesn't know the worlds of other universes.</summary>
    private bool IsFileInUse(string file) => !Worlds.All(Layout).Any(w => w.Universe != Settings.Universe && Worlds.ConfigOf(Layout, w).Equals(file, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether the server runs this world, the loaded one or one beside it.</summary>
    public bool IsRunning(GameWorld world) => !IsStopped && world.Universe == Settings.Universe;

    /// <summary>The world the server starts with.</summary>
    public GameWorld ActiveWorld => new(Settings.Universe, DefaultWorld);

    private string WorldTitle => Worlds.Facts(Layout, ActiveWorld).Title;

    /// <summary>Whether this is the world the server starts with.</summary>
    public bool IsActive(GameWorld world) => world.Universe == Settings.Universe && world.Name.Equals(DefaultWorld, StringComparison.OrdinalIgnoreCase);

    /// <summary>Makes this the world the stopped server starts with, alone. One that shared its players with others gets a copy of them.</summary>
    /// <exception cref="Exception">The files can't be read or written.</exception>
    public GameWorld LoadWorld(GameWorld world)
    {
        if (!IsStopped) throw new InvalidOperationException(T("Stop the server first."));
        ConfigFile.Read(ConfigPath); // if that isn't right, nothing is moved
        world = Worlds.Separate(Layout, world);
        var edits = new ConfigEdits();
        edits.Set(["Defaults", "World"], world.Name);
        SaveConfig(ConfigPath, edits);
        Settings.Universe = world.Universe;
        return world;
    }

    public string ConfigPath => Path.Combine(Layout.ServerFolder, "config.json");

    /// <summary>The folder name of the world new players arrive in.</summary>
    public string DefaultWorld
    {
        get
        {
            try { return (string?)ConfigFile.ValueAt(ReadConfig(ConfigPath), ["Defaults", "World"]) is { Length: > 0 } world ? world : "default"; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidOperationException) { return "default"; }
        }
    }

    public bool Send(string command)
    {
        if (!Runner.SendCommand(command)) return false;
        Console.Add("> " + command, LineLevel.Command);
        Logs?.Note("> " + command);
        History.Add(command);
        return true;
    }

    /// <summary>
    /// Has the running server copy the universe it has loaded, which only it can do while the files change. The .zip is for the caller to delete.
    /// </summary>
    /// <exception cref="IOException">It didn't work.</exception><exception cref="OperationCanceledException"/>
    public async Task<string> CopyUniverseAsync(CancellationToken ct, TimeSpan? limit = null)
    {
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string? made = null;
        void Read(string line)
        {
            if (line.Contains("[BackupTask]") && line.Contains("SEVERE")) done.TrySetException(new IOException(T("The server could not make a copy of its world. Its console tells more.")));
            const string says = "Successfully created backup ";
            if (line.Contains("[BackupTask]") && line.IndexOf(says, StringComparison.Ordinal) is > 0 and var at) made = line[(at + says.Length)..].Trim();
            else if (made != null && line.StartsWith("Backup completed", StringComparison.Ordinal)) done.TrySetResult(made);
        }
        void Watch(ServerState state) { if (state != ServerState.Running) done.TrySetException(new IOException(T("The server stopped before its backup was done."))); }
        Runner.Output += Read;
        Runner.StateChanged += Watch;
        try
        {
            if (Runner.State != ServerState.Running || !Runner.SendCommand("/backup")) throw new IOException(T("The server stopped before its backup was done."));
            var file = Path.GetFullPath(Path.Combine(Layout.ServerFolder, await done.Task.WaitAsync(limit ?? TimeSpan.FromMinutes(30), ct).ConfigureAwait(false)));
            // Only from its own place for these: the caller deletes it.
            if (!file.StartsWith(Path.Combine(Layout.ServerFolder, LaunchOptions.BackupDrop) + "\\", StringComparison.OrdinalIgnoreCase) || !File.Exists(file)) throw new IOException(T("The server put its copy somewhere else than it was asked to."));
            return file;
        }
        catch (TimeoutException) { throw new IOException(T("The server didn't finish a copy of its world in time.")); }
        finally
        {
            Runner.Output -= Read;
            Runner.StateChanged -= Watch;
        }
    }

    /// <summary>Asks the running server who is on it. Null if it doesn't answer.</summary>
    public async Task<int?> CountPlayersAsync()
    {
        var (count, last) = (0, DateTime.MinValue);
        void Read(string line)
        {
            if (PlayerActivity.WhoCount(line) is not { } here) return;
            lock (Players) (count, last) = (count + here, DateTime.UtcNow);
        }
        Runner.Output += Read;
        try
        {
            if (!Runner.SendCommand("/who")) return null;
            for (var i = 0; i < 75; i++)
            {
                await Task.Delay(200).ConfigureAwait(false);
                lock (Players) if (last != DateTime.MinValue && DateTime.UtcNow - last > TimeSpan.FromMilliseconds(600)) return count; // a line for each world
            }
            return null;
        }
        finally { Runner.Output -= Read; }
    }

    /// <summary>The port it was started with.</summary>
    public int RunningPort { get; private set; }

    public void Start(string javaExe)
    {
        var port = Settings.Port;
        try { if (IsStopped && Settings.Universe == Worlds.Original) Worlds.NameFirst(Layout, Settings.Name); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Note(T($"The first world could not be named after the server. {ex.Message}")); }
        Runner.Start(new LaunchOptions(Layout, javaExe) { Universe = Settings.Universe, Port = port, MemoryGb = Settings.MemoryGb, RestartAfterCrash = Settings.RestartAfterCrash });
        RunningPort = port;
    }
}
