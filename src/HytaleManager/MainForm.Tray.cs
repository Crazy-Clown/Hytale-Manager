using System.Runtime.InteropServices;

namespace HytaleManager;

// The icon in the notification area. Closing or minimizing the window leaves the app and its servers running there; only Exit ends it.
internal sealed partial class MainForm
{
    /// <summary>How long the servers get to save and stop when Windows shuts down.</summary>
    private static readonly TimeSpan ShutdownLimit = TimeSpan.FromSeconds(30);

    private NotifyIcon _tray = null!;
    private bool _hintShown;
    private bool _closing;   // exit was confirmed: the servers are stopping
    private bool _exiting;   // everything has stopped: the window may really close
    private FormWindowState _shownAs = FormWindowState.Normal;

    private void BuildTray()
    {
        var menu = MenuLook.NewMenu();
        menu.Items.Add("-"); // a menu that is empty doesn't open
        menu.Opening += (_, e) => { FillTrayMenu(menu); e.Cancel = false; };
        _tray = new NotifyIcon { Icon = Icon ?? SystemIcons.Application, Text = "Hytale Manager", ContextMenuStrip = menu, Visible = true };
        _tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowWindow(); };
        _tray.BalloonTipClicked += (_, _) => ShowWindow();

        var listener = RunningCopy.Listen(() => OnUi(() => { if (!_exiting) ShowWindow(); }));
        Disposed += (_, _) => { listener.Dispose(); _tray.Dispose(); menu.Dispose(); };
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized) HideToTray();
            else if (Visible) _shownAs = WindowState;
        };
    }

    private void FillTrayMenu(ContextMenuStrip menu)
    {
        while (menu.Items.Count > 0) menu.Items[0].Dispose(); // also takes it out
        ToolStripMenuItem Item(string text, Action click, bool enabled = true) => new(text.Replace("&", "&&"), null, (_, _) => click()) { Enabled = enabled };
        var open = Item(T("Open Hytale Manager"), ShowWindow);
        open.Font = Theme.Bold;
        menu.Items.Add(open);
        menu.Items.Add(new ToolStripSeparator());
        foreach (var server in _servers.All)
        {
            var sub = new ToolStripMenuItem($"{server.Settings.Name}: {StateText(server)}".Replace("&", "&&"));
            ((ToolStripDropDownMenu)sub.DropDown).ShowImageMargin = false;
            sub.DropDownItems.AddRange(
            [
                Item(T("Start"), () => StartServer(server), CanStart(server)),
                Item(T("Stop"), async () => await StopServerAsync(server), CanStop(server)),
                Item(T("Restart"), async () => await RestartServerAsync(server), CanStop(server)),
                Item(T("Console"), () => { ShowWindow(); SelectServer(server); if (Server == server) GoTo(_pages[1].Page); }),
            ]);
            menu.Items.Add(sub);
        }
        if (_servers.All.Count > 0) menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(Item(ExitText, async () => await ExitAsync(), !_closing));
    }

    private List<ServerInstance> RunningServers => [.. _servers.All.Where(s => !s.IsStopped)];

    private string ExitText => _closing ? T("Stopping Servers...") : RunningServers.Count > 0 ? T("Stop Servers and Exit") : T("Exit");

    private void RefreshTray()
    {
        var text = RunningServers.Count switch { 0 => T("Hytale Manager: no server is running"), 1 => T("Hytale Manager: 1 server is running"), var n => T($"Hytale Manager: {n} servers are running") };
        if (_tray.Text != text) _tray.Text = text;
    }

    /// <summary>Brings the window back from the notification area, or to the front.</summary>
    internal void ShowWindow()
    {
        Show();
        if (WindowState == FormWindowState.Minimized) WindowState = _shownAs;
        RefreshAll(); // pages that can't be seen aren't kept up to date
        Activate();
        // A question on top of the window is what can be answered now.
        if (OwnedForms.LastOrDefault(f => f is { Visible: true, Modal: true }) is { } question) question.Activate();
    }

    private void HideToTray()
    {
        Hide();
        if (_hintShown) return;
        _hintShown = true;
        _tray.ShowBalloonTip(5000, T("Hytale Manager is still running"),
            T("It stays in the notification area, and so do your servers. Right-click its icon to open it again, or to exit."), ToolTipIcon.Info);
    }

    /// <summary>While the window is hidden, what happens to a server is told by the icon.</summary>
    private void TellFromTray(ServerInstance server, ServerState state)
    {
        if (Visible || _closing) return;
        if (state == ServerState.WaitingToRestart)
            _tray.ShowBalloonTip(8000, T($"“{server.Settings.Name}” stopped unexpectedly"), T("It is started again shortly. Its console says more."), ToolTipIcon.Warning);
        else if (state == ServerState.Stopped)
            _tray.ShowBalloonTip(8000, T($"“{server.Settings.Name}” has stopped"), T("Its console says more."), ToolTipIcon.Info);
    }

    /// <summary>Ends the app. Asks first if servers are running, and lets them save and stop.</summary>
    private async Task ExitAsync()
    {
        if (_closing) return;
        if (Visible && !CanFocus) { ShowWindow(); return; } // a question is open: that one comes first
        if (_gamePage.HasUnsaved)
        {
            ShowWindow();
            if (!_gamePage.MayLeave()) return;
        }
        var running = RunningServers;
        if (running.Count > 0 || _install != null)
        {
            ShowWindow();
            var text = string.Join("\n\n", new[]
            {
                running.Count switch
                {
                    0 => "",
                    1 => T($"“{running[0].Settings.Name}” is still running. It saves its worlds and stops first, and anyone playing on it is disconnected."),
                    _ => T($"{running.Count} servers are still running: {string.Join(", ", running.Select(s => s.Settings.Name))}. They save their worlds and stop first, and anyone playing on them is disconnected."),
                },
                _install != null ? T("A server is being installed. That is cancelled.") : "",
                running.Count > 0 ? T("To keep them running, close the window instead: Hytale Manager then stays in the notification area.") : "",
            }.Where(t => t.Length > 0));
            if (Ask.Choose(this, T("Exit Hytale Manager?"), text, [running.Count > 0 ? T("Stop Servers and Exit") : T("Exit"), T("Cancel")], 1, ButtonLook.Danger, standard: 1) != 0) return;
        }
        if (_closing) return;
        _closing = true;
        AppLog.Write("Exit was chosen.");
        RefreshAll();
        _install?.Cancel();
        _signIn?.Cancel();
        _javaWork?.Cancel();
        _backupWork?.Cancel();
        await Task.WhenAll(RunningServers.Select(StopServerAsync)); // as it is now: one may have started or stopped while it asked
        while (_install != null || _backupWork != null || _servers.All.Any(s => s.Busy != null)) await Task.Delay(100); // files that are being put in place or deleted are finished
        _exiting = true;
        Close();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_exiting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }
        if (!_exiting) StopServersNow(e.CloseReason == CloseReason.WindowsShutDown);
        _exiting = true;
        Save();
        AppLog.Write($"Closing ({e.CloseReason}).");
        _tray.Visible = false;
        base.OnFormClosing(e);
    }

    /// <summary>Windows shuts down, or something else ends the app: the servers get a moment to save. Windows is told why it has to wait, or it would end them at once.</summary>
    private void StopServersNow(bool shutdown)
    {
        _closing = true;
        _install?.Cancel();
        _signIn?.Cancel();
        var running = RunningServers;
        if (running.Count == 0) return;
        var told = shutdown && IsHandleCreated && ShutdownBlockReasonCreate(Handle, T("Stopping the Hytale servers and saving their worlds…"));
        try
        {
            var stopping = running.Select(s => (Server: s, Stopped: s.Runner.StopAsync(ShutdownLimit))).ToList();
            foreach (var (server, stopped) in stopping)
            {
                if (stopped.GetAwaiter().GetResult()) continue;
                server.Runner.Kill();
                server.Runner.Finished.Wait(TimeSpan.FromSeconds(3));
            }
        }
        finally { if (told) ShutdownBlockReasonDestroy(Handle); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr window, string reason);

    [DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr window);
}
