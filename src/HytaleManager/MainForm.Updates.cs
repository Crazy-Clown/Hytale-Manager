using System.ComponentModel;

namespace HytaleManager;

// The Updates page. New versions of the server are looked for by themselves, and installed by themselves if the user wants that:
// when nobody has played for a while, or after warning those who do. New versions of Hytale Manager itself come from GitHub.
internal sealed partial class MainForm
{
    private static readonly TimeSpan StopLimit = TimeSpan.FromMinutes(5), TryAgainAfter = TimeSpan.FromMinutes(30), AppCheckEvery = TimeSpan.FromHours(1);

    private Stack _updatesPage = null!;
    private Box _versionBox = null!;
    private readonly Note _versionText = new(), _versionPlan = new(colour: Theme.Muted), _appText = new(), _appPlan = new(colour: Theme.Muted);
    private readonly Choice _channel = new(T("Channel"), T("Release"), T("Pre-release")), _updateMode = new(T("When there is a new version")) { Wide = 330 };
    private readonly PushButton _update = new(T("Update Now"), Glyphs.Download, ButtonLook.Gold), _checkNow = new(T("Check Now"), Glyphs.Restart), _hytalesOwn = new(T("Hytale's Own Update Settings..."), Glyphs.Settings),
        _appInstall = new(T("Update Now"), Glyphs.Download, ButtonLook.Gold), _appNews = new(T("What's New"), Glyphs.Open), _appCheckNow = new(T("Check Now"), Glyphs.Restart), _appKey = new(T("Access Key..."), Glyphs.Key);
    private readonly Toggle _checkServer = new(T("Look for new versions every")), _checkApp = new(T("Look for new versions every hour")), _appAuto = new(T("Install them after nobody has played on any server for"));
    private readonly DurationField _checkEvery = new(T("Time between checks"), 5), _updateWait = new(T("Time to wait"), 1), _appWait = new(T("Time without players"), 1);
    private readonly Note _updateWaitText = new();
    private Row _updateWaitRow = null!;
    private readonly System.Windows.Forms.Timer _updateTimer = new() { Interval = 60_000 };

    private readonly DateTime _openedAt = DateTime.Now;
    private readonly Dictionary<string, DateTime> _checkedAt = [], _nextCheck = [];       // by channel
    private readonly Dictionary<ServerInstance, DateTime> _notBefore = [], _installAt = []; // tried in vain; players were warned
    private readonly HashSet<string> _toldOf = [];
    private bool _checking, _looking; // for a server version; the minute's round is going on

    private Control BuildUpdatesPage()
    {
        void Change(Action<ServerSettings> change)
        {
            if (_filling || Server is not { } server) return;
            change(server.Settings);
            _installAt.Remove(server);
            LeaveTimeToChoose(server);
            Save();
            RefreshAll();
        }
        _channel.Chosen += async i =>
        {
            if (Server == null) return;
            Change(s => s.Patchline = i == 1 ? ServerVersion.PreRelease : ServerVersion.Release);
            await CheckVersionsAsync([Server.Settings.Patchline]);
        };
        _update.Click += async (_, _) => { if (Server is { } s) await UpdateServerAsync(s); };
        _checkNow.Click += async (_, _) => { if (Server is { } s) await CheckVersionsAsync([s.Settings.Patchline]); };
        _checkServer.CheckedChanged += (_, _) => Change(s => s.CheckForUpdates = _checkServer.Checked);
        _checkEvery.ValueChanged += () => Change(s => s.CheckMinutes = _checkEvery.Minutes);
        _updateMode.Chosen += i => Change(s => s.UpdateMode = (UpdateMode)i);
        _updateWait.ValueChanged += () => Change(s => { if (s.UpdateMode == UpdateMode.AfterWarning) s.WarnMinutes = _updateWait.Minutes; else s.QuietMinutes = _updateWait.Minutes; });
        _hytalesOwn.Click += (_, _) => { GoTo(_gamePage); _gamePage.SearchFor("update"); };

        void ChangeApp(Action change)
        {
            if (_filling) return;
            change();
            _appNotBefore = DateTime.Now.AddMinutes(1);
            Save();
            RefreshAll();
        }
        _checkApp.CheckedChanged += (_, _) => ChangeApp(() => _settings.CheckForAppUpdates = _checkApp.Checked);
        _appAuto.CheckedChanged += (_, _) => ChangeApp(() => (_settings.AutoInstallAppUpdates, _settings.AppUpdateTried) = (_appAuto.Checked, null));
        _appWait.ValueChanged += () => ChangeApp(() => _settings.AppQuietMinutes = _appWait.Minutes);
        _appCheckNow.Click += async (_, _) => await CheckAppAsync();
        _appKey.Click += async (_, _) => await AskForKeyAsync();
        _appInstall.Click += async (_, _) => await UpdateAppAsync(automatic: false);
        _appNews.Click += (_, _) => { if (_appRelease is { } r) OpenPage(r.Page.AbsoluteUri); };

        static Note Label(string text) => new(text, Theme.Body, Theme.Text);
        _updateWaitRow = new Row(_updateWaitText, _updateWait);
        _versionBox = new Box(T("Server"), Glyphs.Server, new Stack
        {
            Gap = 16,
            Controls =
            {
                _versionText, new Row(_update, _checkNow, _channel),
                new Row(_checkServer, _checkEvery),
                new Row(Label(T("When there is a new version:")), _updateMode), _updateWaitRow, _versionPlan,
                new Note(T("An update keeps your worlds, settings and mods. A copy of them and the old version goes to updater\\backup first. A server that runs is stopped safely, and started again afterwards."), colour: Theme.Muted),
                new Note(T("The Hytale server also has an updater of its own, which can tell players in the game. It only works for servers with a sign-in of their own, not with the one Hytale Manager shares among them."), colour: Theme.Muted),
                new Row(_hytalesOwn),
            },
        });
        (_filling, _checkApp.Checked, _appAuto.Checked, _appWait.Minutes) = (true, _settings.CheckForAppUpdates, _settings.AutoInstallAppUpdates, _settings.AppQuietMinutes);
        _filling = false;
        _updateTimer.Tick += async (_, _) => await LookAfterUpdatesAsync();
        Disposed += (_, _) => _updateTimer.Dispose();
        return _updatesPage = NewPage(_versionBox, new Box(T("Hytale Manager"), Glyphs.Download, new Stack
        {
            Gap = 16, Controls = { _appText, new Row(_appInstall, _appCheckNow, _appNews, _appKey), _checkApp, new Row(_appAuto, _appWait), _appPlan },
        }));
    }

    private void FillUpdates()
    {
        if (Server?.Settings is not { } settings) return;
        _filling = true;
        (_checkServer.Checked, _checkEvery.Minutes) = (settings.CheckForUpdates, settings.CheckMinutes);
        ShowUpdateWait(settings);
        _filling = false;
    }

    private void ShowUpdateWait(ServerSettings settings)
    {
        var minutes = settings.UpdateMode == UpdateMode.AfterWarning ? settings.WarnMinutes : settings.QuietMinutes;
        if (_updateWait.Minutes != minutes) _updateWait.Minutes = minutes;
    }

    /// <summary>The newest version of the server's channel, if the server has an older one.</summary>
    private ServerVersion? NewerFor(ServerInstance server) =>
        server.Installed is { } installed && _newest.GetValueOrDefault(server.Settings.Patchline) is { } newest && newest.CompareTo(installed) > 0 ? newest : null;

    private void RefreshUpdates()
    {
        var waiting = _servers.All.Count(s => NewerFor(s) != null) + (_appRelease != null ? 1 : 0);
        var button = _pages.Find(p => p.Page == _updatesPage).Button;
        var title = waiting > 0 ? T($"Updates ({waiting})") : T("Updates");
        if (button.Text != title) { button.Text = title; button.Invalidate(); }
        if (!_updatesPage.Visible) return;

        Stack.Show(_versionBox, Server != null, layOut: false);
        if (Server is { } server)
        {
            var settings = server.Settings;
            var newer = NewerFor(server);
            var newest = _newest.GetValueOrDefault(settings.Patchline);
            _versionText.Set((server.Installed == null ? T("No version found in this folder.")
                : newer != null ? T($"Version {newer} is available. “{settings.Name}” has {server.Installed}.")
                : newest != null ? T($"“{settings.Name}” has version {server.Installed}, the newest.") : T($"“{settings.Name}” has version {server.Installed}. Looking for a newer one didn't work, or isn't done yet."))
                + (_checking ? " " + T("Checking...") : _checkedAt.TryGetValue(settings.Patchline, out var at) ? " " + T($"Last checked {at:g}.") : ""), newer != null ? Theme.GoldLight : Theme.Second);
            _channel.Set([(T("Release"), null), (T("Pre-release"), null)], settings.Patchline == ServerVersion.PreRelease ? 1 : 0);
            Stack.Show(_update, newer != null, layOut: false);
            _update.Enabled = CanUpdate(server);
            _checkNow.Enabled = !_checking;
            _checkEvery.Enabled = _updateMode.Enabled = settings.CheckForUpdates;
            _updateMode.Set([(T("Only tell me"), null), (T("Install it when nobody is playing"), null), (T("Install it after warning the players"), null)], (int)settings.UpdateMode);
            _updateWaitText.Set(settings.UpdateMode == UpdateMode.AfterWarning ? T("Warn them this long before:") : T("After nobody has played for:"));
            (_filling, var before) = (true, _filling);
            ShowUpdateWait(settings);
            _filling = before;
            Stack.Show(_updateWaitRow, settings.UpdateMode != UpdateMode.Tell, layOut: false);
            _updateWait.Enabled = settings.CheckForUpdates;
            _versionPlan.Set(!settings.CheckForUpdates ? T("New versions are only looked for with Check Now.")
                : _installAt.TryGetValue(server, out var when) ? T($"Version {newer} is installed at {when:t}. The players have been told.")
                : _notBefore.TryGetValue(server, out var again) && again > DateTime.Now.AddMinutes(2) && newer != null && settings.UpdateMode != UpdateMode.Tell ? T($"The update is tried again at {again:t}. The console says why.")
                : newer != null && settings.UpdateMode == UpdateMode.WhenQuiet ? T($"Version {newer} is installed once nobody has played for {DurationField.TextOf(settings.QuietMinutes)}.") : "");
            Stack.Show(_versionPlan, _versionPlan.Text.Length > 0, layOut: false);
        }

        _appText.Set(_appUpdating ? T("Updating...") : _appChecking ? T("Checking GitHub...")
            : _appRelease is { } release ? T($"Version {release.Text} is available. This is {AppUpdate.Current}.")
            : T($"This is version {AppUpdate.Current}.") + " " + _appSaid, _appRelease != null ? Theme.GoldLight : Theme.Second);
        Stack.Show(_appInstall, _appRelease != null, layOut: false);
        Stack.Show(_appNews, _appRelease != null, layOut: false);
        Stack.Show(_appKey, _gitHubKey.IsSet); // updates are public: only somebody who saved one before has a use for this
        _appInstall.Enabled = _appCheckNow.Enabled = _appKey.Enabled = !_appChecking && !_appUpdating;
        _appAuto.Enabled = _settings.CheckForAppUpdates;
        _appWait.Enabled = _settings is { CheckForAppUpdates: true, AutoInstallAppUpdates: true };
        _appPlan.Set(_appRelease is { } r && _appWait.Enabled
            ? _settings.AppUpdateTried == r.Text ? T($"Version {r.Text} could not be installed by itself, so that isn't tried again. Use Update Now.") : T("It is installed by itself. Servers that run are stopped safely, and the same ones are started again.") : "");
        Stack.Show(_appPlan, _appPlan.Text.Length > 0, layOut: false);
        foreach (Control box in _updatesPage.Controls) box.PerformLayout();
        _updatesPage.PerformLayout();
    }

    // ───────────────────────────── Every minute ─────────────────────────────

    private async Task LookAfterUpdatesAsync()
    {
        if (_looking || _closing) return;
        _looking = true;
        try
        {
            var due = _servers.All.Where(s => s.Settings.CheckForUpdates && IsDue(s.Settings)).Select(s => s.Settings.Patchline).Distinct().ToList();
            if (due.Count > 0) await CheckVersionsAsync(due);
            if (_settings.CheckForAppUpdates && DateTime.Now >= _nextAppCheck) await CheckAppAsync();
            foreach (var server in _servers.All.ToList()) await UpdateByItselfAsync(server);
            await UpdateAppByItselfAsync();
        }
        finally { _looking = false; }
    }

    private bool IsDue(ServerSettings settings)
    {
        var now = DateTime.Now;
        return now >= _nextCheck.GetValueOrDefault(settings.Patchline) && (!_checkedAt.TryGetValue(settings.Patchline, out var last) || now - last >= TimeSpan.FromMinutes(settings.CheckMinutes));
    }

    /// <summary>Going from 90 minutes to 2 hours passes through 2 minutes: nothing is installed while the time is being chosen.</summary>
    private void LeaveTimeToChoose(ServerInstance server)
    {
        var settled = DateTime.Now.AddMinutes(1);
        if (_notBefore.GetValueOrDefault(server) < settled) _notBefore[server] = settled;
    }

    /// <summary>Looks for the newest version of these channels.</summary>
    private async Task CheckVersionsAsync(IReadOnlyList<string> channels)
    {
        _checking = true;
        RefreshAll();
        foreach (var channel in channels)
        {
            try
            {
                _newest[channel] = await ServerVersion.LatestAsync(Http, channel);
                _checkedAt[channel] = DateTime.Now;
                AppLog.Write($"The newest Hytale server ({channel}) is {_newest[channel]}.");
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or System.Xml.XmlException)
            {
                AppLog.Failed($"looking for a new Hytale server ({channel})", ex);
                _nextCheck[channel] = DateTime.Now.AddMinutes(5);
            }
        }
        _checking = false;
        foreach (var server in _servers.All)
            if (NewerFor(server) is { } newer && _toldOf.Add($"{server.Settings.Id} {newer}"))
            {
                server.Note(T($"Version {newer} of the server is available; this is {server.Installed}. See the Updates page."));
                if (!Visible) _tray.ShowBalloonTip(8000, T($"“{server.Settings.Name}” can be updated"), T($"Version {newer} of the Hytale server is available."), ToolTipIcon.Info);
            }
        RefreshAll();
    }

    // ───────────────────────────── The server ─────────────────────────────

    private bool CanUpdate(ServerInstance server) => server is { IsInstalling: false, Busy: null } && _install == null && !_closing && (server.IsStopped || server.Runner.State == ServerState.Running);

    private async Task UpdateServerAsync(ServerInstance server)
    {
        if (!CanUpdate(server)) return;
        var text = T($"It goes from {server.Installed} to {_newest.GetValueOrDefault(server.Settings.Patchline)}. Your worlds, settings and mods stay.\n\nA copy of the worlds and the old version is kept in updater\\backup, in place of the one from the update before.");
        if (!server.IsStopped) text += "\n\n" + T("The server keeps running while the update is downloaded. Then it saves and stops, and starts again afterwards. Anyone playing is disconnected.");
        if (!Ask.Sure(this, T($"Update “{server.Settings.Name}”?"), text, T("Update"))) return;
        await RunInstallAsync(server.Settings.Name, server.Layout, server.Settings.Patchline, server);
    }

    private async Task UpdateByItselfAsync(ServerInstance server)
    {
        var settings = server.Settings;
        if (!settings.CheckForUpdates || settings.UpdateMode == UpdateMode.Tell || NewerFor(server) is not { } newer) { _installAt.Remove(server); return; }
        if (!CanUpdate(server) || DateTime.Now < _notBefore.GetValueOrDefault(server) || _servers.All.All(s => s != server)) return;
        if (server.IsStopped && server.Layout.IsInUse()) return; // something else runs it, so nobody knows who plays on it

        if (settings.UpdateMode == UpdateMode.WhenQuiet)
        {
            var quiet = TimeSpan.FromMinutes(settings.QuietMinutes);
            if (server.Players.QuietFor(DateTime.Now) < quiet || !await NobodyIsOnAsync(server)) return;
            server.Note(T($"Installing version {newer}: nobody has played for {DurationField.TextOf(settings.QuietMinutes)}."));
            await RunInstallAsync(settings.Name, server.Layout, settings.Patchline, server, async () => server.Players.QuietFor(DateTime.Now) >= quiet && await NobodyIsOnAsync(server));
            return;
        }

        if (!server.IsStopped && await server.CountPlayersAsync() != 0) // also if it doesn't answer: then somebody may be there
        {
            if (!_installAt.TryGetValue(server, out var when)) _installAt[server] = when = DateTime.Now.AddMinutes(settings.WarnMinutes);
            var left = (int)Math.Ceiling((when - DateTime.Now).TotalMinutes - 0.1);
            if (left > 0)
            {
                if (left == settings.WarnMinutes || left is 60 or 30 or 15 or 10 or 5 or 2 or 1)
                    server.Send(left == 1 ? T("/say The server restarts for an update in 1 minute.") : T($"/say The server restarts for an update in {left} minutes."));
                RefreshUpdates();
                return;
            }
        }
        _installAt.Remove(server);
        server.Note(T($"Installing version {newer}."));
        await RunInstallAsync(settings.Name, server.Layout, settings.Patchline, server, () => Task.FromResult(true));
    }

    /// <summary>Asks a running server, in case somebody was missed.</summary>
    private async Task<bool> NobodyIsOnAsync(ServerInstance server)
    {
        if (server.IsStopped) return true;
        switch (await server.CountPlayersAsync())
        {
            case 0: return true;
            case null:
                server.Note(T("The update waits: the server didn't answer /who, so it isn't certain that nobody is on it. It is tried again in 30 minutes."));
                _notBefore[server] = DateTime.Now + TryAgainAfter;
                return false;
            default:
                server.Players.Seen(DateTime.Now);
                return false;
        }
    }

    /// <summary>Downloads the server and puts it in this folder. False if it didn't work or was cancelled.</summary>
    /// <param name="server">The server to update; it runs until everything is downloaded, and again afterwards. Null for a new one.</param>
    /// <param name="stillGood">For an update by itself, which asks nothing: whether it may go on now that everything is downloaded.</param>
    private async Task<bool> RunInstallAsync(string name, ServerLayout layout, string patchline, ServerInstance? server = null, Func<Task<bool>>? stillGood = null)
    {
        if (_install != null) return false;
        using var install = _install = new CancellationTokenSource();
        var alone = _installAlone = stillGood != null;
        _installName = name;
        AppLog.Write($"Installing the server “{name}” ({patchline}) in {layout.Root}.");
        ShowProgress(new InstallProgress(T("Getting ready...")));
        RefreshAll();
        var ran = false;
        string? failed = null;
        try
        {
            var progress = new Progress<InstallProgress>(ShowProgress);
            var package = await _downloader.GetPackageAsync(patchline, progress, install.Token);
            if (server != null)
            {
                if (await Task.Run(() => ServerPackage.VersionOf(package)) is { } got && server.Installed is { } has && got.CompareTo(has) <= 0)
                    throw new IOException(T($"Hytale's downloader still gives version {got}, although {_newest.GetValueOrDefault(patchline)} was announced. Try again later."));
                if (stillGood != null && !await stillGood())
                {
                    server.Note(T("The update is downloaded, and waits because somebody is playing."));
                    return false;
                }
                install.Token.ThrowIfCancellationRequested();
                ran = !server.IsStopped;
                if (ran && !alone) await StopServerAsync(server);
                else if (ran && !await server.Runner.StopAsync(StopLimit))
                {
                    server.Runner.Kill();
                    await server.Runner.Finished;
                    server.Note(T($"It didn't stop within {StopLimit.TotalMinutes:0} minutes, so it was ended."));
                }
                server.IsInstalling = true;
            }
            await ServerPackage.InstallAsync(package, layout, progress, install.Token);
            server?.Note(T("The update is installed."));
            AppLog.Write($"“{name}” is installed.");
            return true;
        }
        catch (OperationCanceledException) when (install.IsCancellationRequested) { failed = _installNeedsLogin ? T("Hytale wants you to sign in for the download. Use Update Now on the Updates page.") : T("It was cancelled."); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or HttpRequestException or OperationCanceledException or Win32Exception)
        {
            failed = ex.Message;
            if (!_closing && !alone) Ask.Tell(this, T("The server could not be installed"), failed);
        }
        finally
        {
            _install = null;
            _installPrompt = null;
            if (failed != null) AppLog.Write($"“{name}” was not installed. {failed}");
            _installAlone = _installNeedsLogin = false;
            if (server != null)
            {
                server.IsInstalling = false;
                if (failed != null)
                {
                    server.Note(T($"The server was not updated. {failed}"));
                    _notBefore[server] = DateTime.Now + TryAgainAfter;
                }
                await Task.Run(server.ReadVersion);
                if (ran) StartServer(server); // also if it didn't work: the players get their server back
            }
            RefreshAll();
        }
        return false;
    }

    private bool _installAlone, _installNeedsLogin;
}
