using System.ComponentModel;

namespace HytaleManager;

// The Servers page, and installing and updating servers.
internal sealed partial class MainForm
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };
    private readonly HytaleDownloader _downloader;
    private readonly Dictionary<string, ServerVersion?> _newest = []; // by channel
    private CancellationTokenSource? _install; // while a server is being installed or updated
    private string _installName = "";

    private readonly PushButton _start = new(T("Start"), Glyphs.Play, ButtonLook.Gold), _stop = new(T("Stop"), Glyphs.Stop, ButtonLook.Danger),
        _restartNow = new(T("Restart"), Glyphs.Restart), _folder = new(T("Open Folder"), Glyphs.Folder), _delete = new(T("Delete..."), Glyphs.Remove);
    private Banner _banner = null!;
    private readonly CardGrid _cards = new();
    private readonly Facts _facts = new();
    private readonly Note _cloudText = new(colour: Theme.Amber);
    private Box _factsBox = null!, _cloudBox = null!;
    private readonly Note _cardsTitle = new(T("Your servers"), Theme.Heading, Theme.Second);

    private static Stack NewPage(params Control[] controls)
    {
        var page = new Stack { AutoScroll = true, Gap = 18, Padding = new Padding(Theme.U(28), Theme.U(24), Theme.U(28), Theme.U(28)), BackColor = Theme.Base };
        page.Controls.AddRange(controls);
        return page;
    }

    private Control BuildServersPage()
    {
        _banner = new Banner(new Row(_start, _stop, _restartNow, _folder, _delete));
        _start.Click += (_, _) => { if (Server is { } s) StartServer(s); else _ = NewServerAsync(); };
        _stop.Click += async (_, _) => { if (Server is { } s) await StopServerAsync(s); };
        _restartNow.Click += async (_, _) => { if (Server is { } s) await RestartServerAsync(s); };
        _folder.Click += (_, _) => { if (Server is { } s) OpenFolder(this, s.Layout.Root); };
        _delete.Click += async (_, _) => await DeleteServerAsync();
        _factsBox = new Box("", "", _facts);
        _cloudBox = new Box("", "", _cloudText) { EdgeColour = Theme.Amber };
        return NewPage(_banner, _cloudBox, _factsBox, _cardsTitle, _cards);
    }

    private static string StateText(ServerInstance server) => server is { Busy: { } busy, IsStopped: true } ? busy : server.IsInstalling ? T("Installing") : server.Runner.State switch
    {
        ServerState.Stopped => T("Stopped"),
        ServerState.Updating => T("Installing an update"),
        ServerState.Starting => T("Starting"),
        ServerState.Running => server.NeedsLogin || server.LostLogin ? T("Running, not authorized") : T("Running"),
        ServerState.Stopping => T("Stopping"),
        _ => T("Crashed; starting again soon"),
    };

    private static bool CanStop(ServerInstance server) => !server.IsStopped && server.Runner.State != ServerState.Stopping;

    private void RefreshServers()
    {
        var page = (Stack)_pages[0].Page;
        var server = Server;
        foreach (var control in new Control[] { _factsBox, _cardsTitle, _cards }) Stack.Show(control, server != null, layOut: false);
        Stack.Show(_stop, server is { IsStopped: false }, layOut: false);
        Stack.Show(_start, server == null || server.IsStopped, layOut: false);
        Stack.Show(_restartNow, server is { IsStopped: false }, layOut: false);
        Stack.Show(_folder, server != null, layOut: false);
        Stack.Show(_delete, server != null, layOut: false);
        _delete.Enabled = server is { IsInstalling: false, Busy: null } && !_closing;
        _start.Text = server == null ? T("Add a Server") : T("Start");
        _start.Icon = server == null ? Glyphs.Add : Glyphs.Play;
        _start.Enabled = server == null ? _install == null : CanStart(server);

        foreach (var gone in _cards.Controls.Cast<ServerCard>().Where(c => !_servers.All.Contains(c.Server)).ToList()) gone.Dispose();
        foreach (var added in _servers.All.Where(s => _cards.Controls.Cast<ServerCard>().All(c => c.Server != s)).ToList())
        {
            var card = new ServerCard(added);
            card.Click += (_, _) => SelectServer(added);
            card.StartClicked += () => StartServer(added);
            card.StopClicked += async () => await StopServerAsync(added);
            _cards.Controls.Add(card);
        }
        foreach (ServerCard card in _cards.Controls)
            card.Set(StateText(card.Server), T($"Port {card.Server.Settings.Port}   ·   {card.Server.Installed?.Text ?? T("no version")}"), card.Server == server && _servers.All.Count > 1, CanStart(card.Server), CanStop(card.Server));
        var running = _servers.All.Count(s => s.Runner.State == ServerState.Running);
        _cardsTitle.Set(T($"Your servers: {running} of {_servers.All.Count} running"));

        if (server == null)
        {
            _banner.Set(T("Welcome"), T("Hytale Manager"), T("Download a Hytale server, or add one you already have."), false);
            Stack.Show(_cloudBox, false, layOut: false);
        }
        else
        {
            var up = server.StartedAt is { } since ? DateTime.UtcNow - since : (TimeSpan?)null;
            _banner.Set(T("Hytale server"), server.Settings.Name, StateText(server) + (up is { } t ? $"   ·   {UptimeText(t)}" : ""), server.Runner.State == ServerState.Running);
            _stop.Enabled = _restartNow.Enabled = CanStop(server);
            _facts.Set(
                (T("Status"), StateText(server), Theme.StateColour(server.Runner.State)),
                (T("Port (UDP)"), $"{server.Settings.Port}", Theme.Text),
                (T("World"), WorldText(server), Theme.Text),
                (T("Players"), PlayersText(server), server.Players.Online > 0 ? Theme.Green : Theme.Text),
                (T("Memory used"), MemoryText(server), Theme.Text),
                (T("Version"), (server.Installed?.Text ?? T("none")) + (NewerFor(server) is { } newer ? T($" ({newer} is out)") : ""), NewerFor(server) == null ? Theme.Text : Theme.GoldLight));
            var synced = SyncedFolders.Of(server.Settings.Folder);
            _cloudText.Set(T($"This server is in a folder that {synced} copies to the internet. That can lock its files while they change and damage the world. Move the server to an ordinary folder."));
            Stack.Show(_cloudBox, synced != null, layOut: false);
        }
        _banner.PerformLayout();
        page.PerformLayout();
    }

    private static string UptimeText(TimeSpan t) => t.TotalDays >= 1 ? T($"up for {(int)t.TotalDays} d {t.Hours} h") : t.TotalHours >= 1 ? T($"up for {t.Hours} h {t.Minutes} min")
        : t.TotalMinutes >= 1 ? T($"up for {t.Minutes} min") : T($"up for {t.Seconds} s");

    private static string PlayersText(ServerInstance server) => server.Players.Names switch
    {
        _ when server.IsStopped => "–",
        [] => T("nobody"),
        { Count: <= 3 } names => string.Join(", ", names),
        var names => T($"{names.Count} online"),
    };

    private static string WorldText(ServerInstance server)
    {
        var world = server.ActiveWorld;
        return File.Exists(Worlds.ConfigOf(server.Layout, world)) ? Worlds.Facts(server.Layout, world).Title : T("not made yet");
    }

    private static string MemoryText(ServerInstance server)
    {
        if (server.Runner.ProcessId is not { } id) return "–";
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(id);
            return T($"{process.WorkingSet64 / 1073741824.0:0.0} GB");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception) { return "–"; } // just ended
    }

    // ───────────────────────────── Installing ─────────────────────────────

    private bool _addingServer;

    private async Task NewServerAsync()
    {
        if (_addingServer || _install != null || _closing) return; // it waits for a sign-in in the window behind, so it could be asked for twice
        _addingServer = true;
        RefreshAll();
        try { await AddNewServerAsync(); }
        finally
        {
            _addingServer = false;
            RefreshAll();
        }
    }

    /// <summary>Before a server is added that has no sign-in of its own: whether to sign in now, so that it is authorized from its first start. False to add none.</summary>
    private async Task<bool> OfferSignInAsync()
    {
        if (_account.IsSignedIn || _signIn != null) return true;
        var answer = Ask.Choose(this, T("Sign in to Hytale first?"),
            T("Players can only join a server that is authorized with a Hytale account, and Hytale Manager isn't signed in yet. Sign in once, and this server and all others without a sign-in of their own are authorized whenever they start.\n\nThe code to approve appears at the top of the window. With Later, the server is added all the same, and you can sign in when it runs or on the Options page."),
            [T("Sign In Now"), T("Later"), T("Cancel")], 2);
        if (answer == 0) await SignInAsync(); // if that doesn't work it has been said, and it can be done later
        return answer != 2 && !_closing;
    }

    private async Task AddNewServerAsync()
    {
        if (AskForServer(out var existing) is not { } plan) return;
        if (existing) { await AddExistingAsync(plan.Name); return; }
        await OfferJavaAsync(); // without it the server can be set up all the same
        if (!_closing && await OfferSignInAsync()) await InstallNewAsync(plan);
    }

    private async Task AddExistingAsync(string name)
    {
        using var dialog = new FolderBrowserDialog { Description = T("Choose the folder that holds Assets.zip and the Server folder"), UseDescriptionForTitle = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var layout = ServerLayout.At(dialog.SelectedPath);
        if ((layout.Problem() ?? _servers.FolderProblem(layout.Root)) is { } problem) { Ask.Tell(this, T("That folder can't be added"), problem); return; }
        if (File.Exists(Path.Combine(layout.ServerFolder, "auth.enc")) || await OfferSignInAsync()) AddServer(name, layout.Root);
    }

    private ServerInstance AddServer(string name, string folder, Action<ServerSettings>? set = null)
    {
        var server = _servers.Add(name, folder);
        set?.Invoke(server.Settings);
        Watch(server);
        Task.Run(server.ReadVersion);
        Task.Run(() => server.Logs?.ImportVisits(server.Layout));
        Save();
        GoTo(_pages[0].Page);
        ShowServer();
        _ = CheckVersionsAsync([server.Settings.Patchline]);
        _ = KeepFirewallAsync(server, asked: false);
        return server;
    }
}
