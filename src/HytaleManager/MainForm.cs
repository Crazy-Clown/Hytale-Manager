using System.ComponentModel;
using System.Diagnostics;

namespace HytaleManager;

/// <summary>The window: the pages at the left, and above every page what needs attention. The pages are in the other MainForm files.</summary>
internal sealed partial class MainForm : Form
{
    private readonly string _settingsFile;
    private readonly AppSettings _settings;
    private readonly ServerList _servers;
    private readonly HytaleAccount _account;
    private JavaInstall? _java;
    private bool _javaLooked;
    private int _refreshAsked;

    private readonly List<(NavButton Button, Control Page)> _pages = [];
    private readonly Panel _content = new() { BackColor = Theme.Base };
    private readonly Stack _notices = new() { Gap = 12, BackColor = Theme.Base, AutoScroll = true };
    private readonly Stack _navigation = new() { Gap = 4, BackColor = Theme.Side };
    private readonly PushButton _quit = new(T("Exit"), Glyphs.Power);
    private readonly Choice _choice = new(T("Server")) { Wide = 260 };
    private readonly PushButton _new = new(T("New Server"), Glyphs.Add, ButtonLook.Gold);
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };

    private ServerInstance? Server => _servers.Selected;

    private readonly bool _updated;
    private bool _hidden;

    /// <param name="hidden">Start in the notification area.</param>
    /// <param name="updated">This version has just taken the place of an older one.</param>
    public MainForm(string settingsFile, bool hidden = false, bool updated = false)
    {
        (_hidden, _updated) = (hidden, updated);
        if (hidden) Opacity = 0; // it is shown for a moment before it can be hidden
        _settingsFile = settingsFile;
        _settings = AppSettings.Load(settingsFile);
        var data = Path.GetDirectoryName(settingsFile)!;
        AppLog.Open(Path.Combine(data, "logs"), _settings.LogDays);
        AppLog.Write($"Servers: {(_settings.Servers.Count == 0 ? "none" : string.Join("; ", _settings.Servers.Select(s => $"“{s.Name}” in {s.Folder}, port {s.Port}, log folder {s.Id}")))}{(updated ? ". This version was just installed" : "")}");
        _gitHubKey = new GitHubKey(Path.Combine(data, "github.dat"));
        _gitHub = new HttpClient(_gitHubKey) { Timeout = TimeSpan.FromMinutes(5) };
        _gitHub.DefaultRequestHeaders.UserAgent.ParseAdd("Hytale-Manager");
        _account = new HytaleAccount(Http, Path.Combine(data, "account.dat"));
        _servers = new ServerList(_settings, account: _account, logFolder: Path.Combine(data, "logs"));
        _appFiles = new AppUpdateFiles(Path.Combine(data, AppUpdateFiles.FolderName));
        _downloader = new HytaleDownloader(Http, Path.Combine(data, "downloader"), Path.Combine(data, "downloads"));

        (Text, AutoScaleMode, BackColor, ForeColor, Font, DoubleBuffered) = ("Hytale Manager", AutoScaleMode.None, Theme.Base, Theme.Text, Theme.Body, true);
        var room = Screen.PrimaryScreen?.WorkingArea.Size ?? new Size(1280, 800);
        ClientSize = new Size(Math.Min(Theme.U(1180), room.Width * 9 / 10), Math.Min(Theme.U(800), room.Height * 9 / 10));
        MinimumSize = new Size(Theme.U(820), Theme.U(660));
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!); }
        catch (Exception ex) when (ex is ArgumentException or IOException) { }

        AddPage(T("Servers"), Glyphs.Servers, BuildServersPage());
        AddPage(T("Console"), Glyphs.Console, BuildConsolePage());
        AddPage(T("Game Settings"), Glyphs.Settings, _gamePage);
        AddPage(T("Worlds"), Glyphs.World, BuildWorldsPage());
        AddPage(T("Backups"), Glyphs.Save, BuildBackupsPage());
        AddPage(T("Logs"), Glyphs.Log, BuildLogsPage());
        AddPage(T("Network"), Glyphs.Network, BuildNetworkPage());
        AddPage(T("Updates"), Glyphs.Download, BuildUpdatesPage());
        AddPage(T("Options"), Glyphs.Options, BuildOptionsPage());
        AddPage(T("About"), Glyphs.About, BuildAboutPage());
        BuildNotices();
        BuildTray();
        Controls.AddRange([_content, _notices, _navigation, _quit, _choice, _new]);
        _choice.Chosen += i => SelectServer(_servers.All[i]);
        _new.Click += async (_, _) => await NewServerAsync();
        _quit.Click += async (_, _) => await ExitAsync();
        _gamePage.RestartWanted += async s => await RestartServerAsync(s);

        foreach (var server in _servers.All) Watch(server);
        _timer.Tick += (_, _) => RefreshAll();
        _pages[0].Button.Checked = true;
        ShowServer();
    }

    private void Watch(ServerInstance server)
    {
        server.Changed += () => { if (Interlocked.Exchange(ref _refreshAsked, 1) == 0) OnUi(RefreshAll); };
        if (server.Logs is { } logs) logs.VisitsChanged += () => OnUi(() => { if (_logsPage.Visible && ShowsVisits && server == Server) FillLogs(); });
        server.Runner.StateChanged += state => OnUi(() =>
        {
            TellFromTray(server, state);
            AppLog.Write($"“{server.Settings.Name}” is {state}.");
            if (state == ServerState.Running) Save(); // it may have started to use the shared sign-in
        });
    }

    // ───────────────────────────── Layout ─────────────────────────────

    private void AddPage(string title, string icon, Control page)
    {
        page.Visible = false;
        _content.Controls.Add(page);
        page.Dock = DockStyle.Fill;
        var button = new NavButton(title, icon);
        button.Click += (_, _) => { }; // the arrow keys choose too
        button.CheckedChanged += (_, _) =>
        {
            if (!button.Checked) return;
            if (_gamePage.Visible && page != _gamePage && !_gamePage.MayLeave())
            {
                BeginInvoke(() => _pages.Find(p => p.Page == _gamePage).Button.Checked = true);
                return;
            }
            foreach (var (_, other) in _pages) other.Visible = other == page;
            if (page == _gamePage) _gamePage.Show(Server);
            if (page == _networkPage) _ = CheckFirewallAsync();
            if (page == _worldsPage) FillWorlds();
            if (page == _logsPage) FillLogs();
            if (page == _backupsPage) _ = ReadBackupsAsync();
            RefreshAll();
        };
        _pages.Add((button, page));
        _navigation.Controls.Add(button);
    }

    private void GoTo(Control page) => _pages.Find(p => p.Page == page).Button.Checked = true;

    private static int Top_ => Theme.U(60);
    private static int Side_ => Theme.U(220);

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_quit == null || WindowState == FormWindowState.Minimized) return;
        var (wide, high) = (ClientSize.Width, ClientSize.Height);
        _navigation.SetBounds(Theme.U(10), Top_ + Theme.U(14), Side_ - Theme.U(20), Math.Max(0, high - Top_ - Theme.U(80)));
        _quit.SetBounds(Theme.U(10), high - Theme.U(50), Side_ - Theme.U(20), Theme.U(38));
        var add = _new.GetPreferredSize(Size.Empty);
        _new.SetBounds(wide - Theme.U(20) - add.Width, (Top_ - add.Height) / 2, add.Width, add.Height);
        _choice.SetBounds(_new.Left - Theme.U(272), (Top_ - Theme.U(36)) / 2, Theme.U(260), Theme.U(36));
        var width = wide - Side_ - Theme.U(1);
        var notices = _notices.Controls.Cast<Control>().Any(Stack.IsShown) ? _notices.GetPreferredSize(new Size(width, 0)).Height : 0;
        // They leave the page room to be used, and scroll themselves if they don't fit.
        var room = Math.Max(0, high - Top_ - 1);
        notices = Math.Min(notices, Math.Max(room / 2, room - Theme.U(260)));
        _notices.SetBounds(Side_ + Theme.U(1), Top_ + 1, width, notices);
        _content.SetBounds(Side_ + Theme.U(1), Top_ + 1 + notices, width, Math.Max(0, high - Top_ - 1 - notices));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using var side = new SolidBrush(Theme.Side);
        using var line = new SolidBrush(Theme.Border);
        g.FillRectangle(side, 0, 0, ClientSize.Width, Top_);
        g.FillRectangle(side, 0, Top_, Side_, ClientSize.Height);
        g.FillRectangle(line, 0, Top_, ClientSize.Width, 1);
        g.FillRectangle(line, Side_, Top_, Theme.U(1), ClientSize.Height);
        AppIcon.Paint(g, new Rectangle(Theme.U(18), (Top_ - Theme.U(30)) / 2, Theme.U(30), Theme.U(30)));
        Theme.Write(g, "Hytale Manager", Theme.Brand, new Rectangle(Theme.U(58), 0, Theme.U(200), Top_), Color.White);
    }

    protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); Invalidate(); }
    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.Dress(this); }

    // ───────────────────────────── Keeping up ─────────────────────────────

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _timer.Start();
        _updateTimer.Start();
        _ = Task.Run(() => { foreach (var server in _servers.All.ToList()) server.Logs?.ImportVisits(server.Layout); }).ContinueWith(_ => OnUi(() => { if (_logsPage.Visible) FillLogs(); }), TaskScheduler.Default);
        if (_hidden)
        {
            _hintShown = true;
            HideToTray();
            Opacity = 1;
        }
        if (Environment.ProcessPath is { } exe) _ = AppUpdate.CleanUpAsync(exe, _updated);
        _ = Task.Run(() => { foreach (var server in _servers.All.ToList()) server.ReadVersion(); }).ContinueWith(_ => OnUi(async () => await LookAfterUpdatesAsync()), TaskScheduler.Default);
        _ = KeepAccountAsync();
        await ReadBackupsAsync(); // tells when the next ones are due
        await FindJavaAsync();
        foreach (var server in _servers.All.Where(s => s.Settings.StartWithManager || _settings.StartAfterUpdate.Contains(s.Settings.Id)).ToList()) StartServer(server);
        if (_settings.StartAfterUpdate.Count == 0) return;
        _settings.StartAfterUpdate = [];
        Save();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (_java == null && _javaLooked) _ = FindJavaAsync(); // perhaps it was installed meanwhile
    }

    private void RefreshAll()
    {
        Interlocked.Exchange(ref _refreshAsked, 0);
        if (IsDisposed) return;
        _choice.Set([.. _servers.All.Select(s => (s.Settings.Name, (Color?)ServerColours.All[s.Settings.Colour].Colour))], _servers.All.ToList().IndexOf(Server!));
        Stack.Show(_choice, _servers.All.Count > 0, layOut: false);
        _new.Enabled = _install == null && !_addingServer;
        (_quit.Text, _quit.Enabled) = (ExitText, !_closing);
        RefreshTray();
        RefreshServers();
        RefreshWorlds();
        RefreshConsole();
        RefreshNetwork();
        RefreshUpdates();
        RefreshOptions();
        RefreshNotices();
        RefreshBackups();
        _gamePage.ShowState();
    }

    private void SelectServer(ServerInstance server)
    {
        if (server == Server) return;
        if (_gamePage.Visible && !_gamePage.MayLeave()) { RefreshAll(); return; }
        _servers.Selected = server;
        Save();
        ShowServer();
    }

    /// <summary>Another server is shown.</summary>
    private void ShowServer()
    {
        FillOptions();
        FillUpdates();
        FillNetwork();
        ShowConsoleAgain();
        if (_gamePage.Visible) _gamePage.Show(Server);
        if (_networkPage.Visible) _ = CheckFirewallAsync();
        if (_logsPage.Visible) FillLogs();
        RefreshAll();
    }

    private async Task FindJavaAsync()
    {
        var chosen = _settings.JavaExe;
        if (_javaInstalling) return; // it is being put in place
        _java = await Task.Run(() => chosen.Length > 0 && JavaFinder.Read(chosen) is { Major: >= JavaFinder.Needed } own ? own : JavaFinder.Find());
        if (!_javaLooked || _java != null) AppLog.Write(_java is { } java ? $"Java {java.Major}: {java.Exe}" : "No suitable Java was found.");
        _javaLooked = true;
        RefreshAll();
    }

    private void Save()
    {
        try { _settings.Save(_settingsFile); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("The settings could not be saved"), ex.Message); }
    }

    private void OnUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { } // the window is closing
    }

    internal static void OpenFolder(IWin32Window owner, string folder)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\""))?.Dispose(); }
        catch (Win32Exception ex) { Ask.Tell(owner, T("The folder could not be opened"), ex.Message); }
    }

    private void OpenPage(string url)
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Win32Exception) { Ask.Tell(this, T("No browser could be opened"), T($"The address is: {url}")); }
    }

    private static void Copy(string text)
    {
        try { Clipboard.SetText(text); }
        catch (System.Runtime.InteropServices.ExternalException) { } // another program has the clipboard open
    }

    // ───────────────────────────── Start and stop ─────────────────────────────

    private bool CanStart(ServerInstance server) => server is { IsStopped: true, IsInstalling: false, Busy: null } && _java != null && !_closing;

    private void StartServer(ServerInstance server)
    {
        if (!CanStart(server)) return;
        if (_servers.WhyNotStart(server) is { } reason) { Ask.Tell(this, T($"“{server.Settings.Name}” can't start"), reason); return; }
        try { server.Start(_java!.Exe); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            Ask.Tell(this, T($"“{server.Settings.Name}” can't start"), ex.Message);
            return;
        }
        _ = KeepFirewallAsync(server, asked: false);
    }

    /// <summary>Stops the server; if it takes very long, asks whether to end it.</summary>
    private async Task StopServerAsync(ServerInstance server)
    {
        while (!await server.Runner.StopAsync(TimeSpan.FromMinutes(1)))
        {
            if (Ask.SureOfRisk(this, T($"“{server.Settings.Name}” is still stopping"),
                    T("It may be saving a large world. If you end it now, anything it hasn't saved yet is lost."), T("End It Now"), T("Keep Waiting")))
                server.Runner.Kill();
        }
    }

    private async Task RestartServerAsync(ServerInstance server)
    {
        if (!_restarting.Add(server)) return; // it waits for something already
        try
        {
            await BackupDoneAsync(server);
            await StopServerAsync(server);
        }
        finally { _restarting.Remove(server); }
        if (!_closing) StartServer(server);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _gitHub.Dispose();
        }
        base.Dispose(disposing);
    }
}

/// <summary>The app's own sign: a gold portal on a midnight tile.</summary>
internal static class AppIcon
{
    public static void Paint(Graphics g, Rectangle r)
    {
        float U(float part) => r.Width * part;
        var before = g.SmoothingMode;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using (var tile = Theme.Rounded(new RectangleF(r.X, r.Y, r.Width - 1, r.Height - 1), U(0.22f)))
        using (var face = new System.Drawing.Drawing2D.LinearGradientBrush(r, Color.FromArgb(0x3A, 0x24, 0x5E), Color.FromArgb(0x15, 0x13, 0x33), 90f)) g.FillPath(face, tile);
        var ring = new RectangleF(r.X + U(0.27f), r.Y + U(0.17f), U(0.46f), U(0.62f));
        using (var glow = new System.Drawing.Drawing2D.LinearGradientBrush(ring, Color.FromArgb(0xD9, 0xA6, 0xFF), Color.FromArgb(0x6A, 0x2C, 0xD8), 90f)) g.FillEllipse(glow, ring);
        using (var gold = new Pen(Theme.GoldLight, U(0.1f))) g.DrawEllipse(gold, ring);
        using (var step = new SolidBrush(Theme.Gold)) g.FillRectangle(step, r.X + U(0.22f), r.Y + U(0.78f), U(0.56f), U(0.08f));
        g.SmoothingMode = before;
    }
}
