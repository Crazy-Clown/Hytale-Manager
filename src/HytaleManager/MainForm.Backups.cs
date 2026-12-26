using System.Text.Json;

namespace HytaleManager;

// The Backups page: makes backups of all servers, by hand or every so often, and puts them back.
internal sealed partial class MainForm
{
    private Backups _backups = null!;
    private Stack _backupsPage = null!;
    private readonly Stack _backupRows = new() { Gap = 14 };
    private readonly Note _backupText = new(), _backupPlace = new(colour: Theme.Muted);
    private readonly PushButton _backUpAll = new(T("Back Up All Servers"), Glyphs.Save, ButtonLook.Gold), _backupCancel = new(T("Cancel")), _backupRestore = new(T("Restore..."), Glyphs.Restart),
        _backupDelete = new(T("Delete..."), Glyphs.Remove), _backupFolder = new(T("Open Folder"), Glyphs.Folder), _backupMove = new(T("Another Folder..."));
    private readonly Choice _backupOf = new(T("Server")) { Wide = 230 }, _backupKeep = new(T("How many automatic backups are kept")) { Wide = 110 };
    private readonly VisitList _backupList = new(T("Server"), T("Made"), T("Contains"), T("How"), T("Size")) { Tall = 280, AccessibleName = T("Backups") };

    private IReadOnlyList<BackupFile> _backupFiles = [];
    private IReadOnlyList<(string? Id, string Name)> _backupServers = [];
    private readonly List<(ServerInstance Server, Note Name, Note Last, PushButton Now)> _backupRow = [];
    private readonly Dictionary<ServerInstance, DateTime> _backupNotBefore = []; // one that failed isn't tried again every minute
    private CancellationTokenSource? _backupWork; // while backups are made or put back: one after the other, for the disk
    private ServerInstance? _backingUp;

    private string BackupFolder => _settings.BackupFolder is { Length: > 0 } chosen ? chosen : Path.Combine(Path.GetDirectoryName(_settingsFile)!, "backups");

    internal static string BackupTimeText(int minutes) => minutes switch
    {
        0 => T("No Backups"), 60 => T("Every hour"), 1440 => T("Every day"), < 60 => T($"Every {minutes} minutes"), _ => T($"Every {minutes / 60} hours"),
    };

    private static IReadOnlyList<(string, Color?)> BackupTimeItems => [.. Backups.Times.Select(t => (BackupTimeText(t), (Color?)null))];

    private Control BuildBackupsPage()
    {
        _backups = new Backups(BackupFolder);
        _backupKeep.Set([.. Backups.Counts.Select(c => (c == 0 ? T("All") : $"{c}", (Color?)null))], Math.Max(0, Backups.Counts.ToList().IndexOf(_settings.BackupKeep)));
        _backUpAll.Click += async (_, _) => await BackUpAsync([.. _servers.All], BackupReason.Manual);
        _backupCancel.Click += (_, _) => _backupWork?.Cancel();
        _backupOf.Chosen += _ => ShowBackups();
        _backupKeep.Chosen += i => { _settings.BackupKeep = Backups.Counts[i]; Save(); };
        _backupList.SelectedIndexChanged += (_, _) => RefreshBackups();
        _backupRestore.Click += async (_, _) => { if (ChosenBackups is [var one]) await RestoreAsync(one); };
        _backupDelete.Click += async (_, _) => await DeleteBackupsAsync();
        _backupFolder.Click += (_, _) =>
        {
            try { Directory.CreateDirectory(_backups.Folder); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("The folder could not be opened"), ex.Message); return; }
            OpenFolder(this, _backups.Folder);
        };
        _backupMove.Click += async (_, _) => await ChooseBackupFolderAsync();
        _updateTimer.Tick += async (_, _) => await BackUpWhatIsDueAsync();
        return _backupsPage = NewPage(
            new Box(T("Back up servers"), Glyphs.Save, new Stack
            {
                Gap = 16,
                Controls =
                {
                    new Note(T("A backup has the server's settings and mods, and its worlds with their players if you include them. Servers can keep running. Automatic backups are made while a server runs.")),
                    _backupRows, _backupText, new Row(_backUpAll, _backupCancel),
                },
            }),
            new Box(T("Backups"), Glyphs.Log, new Stack
            {
                Gap = 14,
                Controls =
                {
                    new Row(_backupOf, new Note(T("Automatic ones to keep for each server"), Theme.Body, Theme.Text), _backupKeep),
                    _backupList, new Row(_backupRestore, _backupDelete, _backupFolder, _backupMove), _backupPlace,
                },
            }));
    }

    private IReadOnlyList<BackupFile> ChosenBackups => [.. _backupList.SelectedItems.Cast<ListViewItem>().Select(i => (BackupFile)i.Tag!)];

    /// <summary>A line for every server: what is backed up, and how often.</summary>
    private void FillBackupRows()
    {
        foreach (Control old in _backupRows.Controls.Cast<Control>().ToList()) old.Dispose();
        _backupRow.Clear();
        foreach (var server in _servers.All)
        {
            var settings = server.Settings;
            var (name, last) = (new Note(settings.Name, Theme.Bold, ServerColours.All[settings.Colour].Colour), new Note("", Theme.Small, Theme.Muted));
            var often = new Choice(T($"Automatic backups of {settings.Name}")) { Wide = 180 };
            often.Set(BackupTimeItems, Math.Max(0, Backups.Times.ToList().IndexOf(settings.BackupMinutes)));
            often.Chosen += i => { settings.BackupMinutes = Backups.Times[i]; _backupNotBefore.Remove(server); Save(); RefreshBackups(); };
            var worlds = new Toggle(T("Include worlds")) { Checked = settings.BackupWorlds };
            worlds.CheckedChanged += (_, _) => { settings.BackupWorlds = worlds.Checked; Save(); RefreshBackups(); };
            var now = new PushButton(T("Back Up Now")) { AccessibleName = T($"Back up {settings.Name} now") };
            now.Click += async (_, _) => await BackUpAsync([server], BackupReason.Manual);
            var texts = new Stack { Gap = 1, Controls = { name, last } };
            var row = new Row(texts, often, worlds, now) { Fill = texts, Gap = 14 };
            _backupRows.Controls.Add(row);
            _backupRow.Add((server, name, last, now));
        }
        Box.Tint(_backupRows, Theme.Card);
        Stack.Show(_backupRows, _backupRow.Count > 0, layOut: false);
    }

    private async Task ReadBackupsAsync()
    {
        var backups = _backups;
        IReadOnlyList<BackupFile> files = [];
        string? wrong = null;
        try { files = await Task.Run(backups.All); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { wrong = ex.Message; }
        if (IsDisposed || backups != _backups) return;
        _backupFiles = files;
        if (wrong != null) _backupText.Set(T($"The backups could not be read: {wrong}"), Theme.Red);
        ShowBackups();
    }

    private void ShowBackups()
    {
        var chosen = _backupServers.ElementAtOrDefault(_backupOf.Selected).Id;
        string NameOf(BackupInfo info) => _servers.All.FirstOrDefault(s => s.Settings.Id == info.ServerId)?.Settings.Name ?? T($"{info.Server} (not in the list)");
        _backupServers = [(null, T("All servers")), .. _servers.All.Select(s => ((string?)s.Settings.Id, s.Settings.Name)),
            .. _backupFiles.Where(b => _servers.All.All(s => s.Settings.Id != b.Info.ServerId)).GroupBy(b => b.Info.ServerId).Select(g => ((string?)g.Key, NameOf(g.First().Info)))];
        _backupOf.Set([.. _backupServers.Select(s => (s.Name, (Color?)null))], Math.Max(0, _backupServers.ToList().FindIndex(s => s.Id == chosen)));
        chosen = _backupServers[_backupOf.Selected].Id;
        var selected = ChosenBackups.Select(b => b.Path).ToHashSet();
        _backupList.BeginUpdate();
        _backupList.Items.Clear();
        foreach (var backup in _backupFiles.Where(b => chosen == null || b.Info.ServerId == chosen))
        {
            var row = new ListViewItem([NameOf(backup.Info), $"{backup.Info.Made.ToLocalTime():g}", backup.Info.Worlds ? T("Worlds, settings, mods") : T("Settings, mods"), backup.Info.Reason switch
            {
                BackupReason.Automatic => T("Automatic"), BackupReason.BeforeRestore => T("Before a restore"), _ => T("By you"),
            }, SizeText(backup.Size)]) { Tag = backup, UseItemStyleForSubItems = false, Selected = selected.Contains(backup.Path) };
            foreach (ListViewItem.ListViewSubItem cell in row.SubItems) cell.ForeColor = Theme.Text;
            _backupList.Items.Add(row);
        }
        _backupList.EndUpdate();
        _backupList.Fit();
        _backupPlace.Set(T($"Backups: {_backupList.Items.Count}, {SizeText(_backupFiles.Where(b => chosen == null || b.Info.ServerId == chosen).Sum(b => b.Size))}, in {_backups.Folder}")
            + "\n" + T("They are not encrypted, and the settings in them include the server's password. Keep a copy on another drive in case this one fails."));
        RefreshBackups();
    }

    private void RefreshBackups()
    {
        if (!_backupsPage.Visible) return;
        if (!_backupRow.Select(r => r.Server).SequenceEqual(_servers.All)) FillBackupRows();
        var free = _backupWork == null && !_closing;
        foreach (var (server, name, last, now) in _backupRow)
        {
            name.Set(server.Settings.Name, ServerColours.All[server.Settings.Colour].Colour);
            var newest = _backupFiles.FirstOrDefault(b => b.Info.ServerId == server.Settings.Id);
            last.Set(server == _backingUp ? T("Backing up now...") : newest == null ? T("No backup yet") : T($"Last backup: {newest.Info.Made.ToLocalTime():g}") + (newest.Info.Worlds ? "" : T(", without worlds")));
            now.Enabled = free && server is { Busy: null, IsInstalling: false };
        }
        if (_backupText.Text.Length == 0 && _servers.All.Count == 0) _backupText.Set(T("Add a server first, on the Servers page."));
        Stack.Show(_backupText, _backupText.Text.Length > 0, layOut: false);
        _backUpAll.Enabled = free && _servers.All.Count > 0;
        Stack.Show(_backupCancel, _backupWork != null, layOut: false);
        (_backupRestore.Enabled, _backupDelete.Enabled, _backupMove.Enabled) = (free && _backupList.SelectedItems.Count == 1, free && _backupList.SelectedItems.Count > 0, free);
        _backupsPage.PerformLayout();
    }

    /// <summary>Makes a backup of each server, one after the other. What went wrong is told: on the page, and in the console of a server whose automatic one failed.</summary>
    private async Task BackUpAsync(IReadOnlyList<ServerInstance> servers, BackupReason reason)
    {
        if (_backupWork != null || _closing) return;
        using var work = _backupWork = new CancellationTokenSource();
        var (made, problems) = (0, new List<string>());
        try
        {
            foreach (var server in servers)
            {
                if (work.IsCancellationRequested || !_servers.All.Contains(server)) continue; // deleted meanwhile
                _backupText.Set(servers.Count > 1 ? T($"Backing up “{server.Settings.Name}” ({servers.ToList().IndexOf(server) + 1} of {servers.Count})...") : T($"Backing up “{server.Settings.Name}”..."), Theme.Second);
                if (await BackUpOneAsync(server, reason, server.Settings.BackupWorlds, work.Token) is not { } problem) { made++; continue; }
                if (problem.Length == 0) continue; // cancelled
                problems.Add($"“{server.Settings.Name}”: {problem}");
                if (reason != BackupReason.Automatic) continue;
                _backupNotBefore[server] = DateTime.UtcNow.AddMinutes(15);
                server.Note(T($"The automatic backup was not made. {problem}"));
            }
        }
        finally
        {
            var cancelled = work.IsCancellationRequested;
            _backupWork = null;
            _backupText.Set(string.Join("\n", [cancelled ? T($"Cancelled. Backups made: {made}") : T($"Backups made: {made}"), .. problems]), problems.Count > 0 ? Theme.Amber : Theme.Second);
        }
        await ReadBackupsAsync();
        RefreshAll();
    }

    /// <summary>Null if it was made, empty if it was cancelled, else why not.</summary>
    private async Task<string?> BackUpOneAsync(ServerInstance server, BackupReason reason, bool worlds, CancellationToken ct)
    {
        var layout = server.Layout;
        if (server.Busy != null || server.IsInstalling) return T("Its files are being changed. Try again when that is done.");
        var running = !server.IsStopped;
        if (running && server.Runner.State != ServerState.Running) return T("It is starting or stopping. Try again in a moment.");
        if (!running && layout.IsInUse()) return T("It runs outside of Hytale Manager. Stop it there first.");
        if (!Backups.HasAnything(layout, worlds)) return NothingYet;
        server.Busy = T("Making a backup");
        _backingUp = server;
        RefreshAll();
        string? live = null;
        try
        {
            var info = new BackupInfo(server.Settings.Id, server.Settings.Name, DateTime.UtcNow, reason, worlds, server.Settings.Universe, server.Installed?.ToString() ?? "");
            if (running && worlds) live = await server.CopyUniverseAsync(ct);
            var backups = _backups;
            var keep = _settings.BackupKeep;
            IReadOnlyList<string> skipped = [];
            var made = await Task.Run(() =>
            {
                var file = backups.Make(layout, info, live, running, out skipped, ct);
                try { if (reason == BackupReason.Automatic) backups.Prune(info.ServerId, keep); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Failed("deleting old backups", ex); }
                return file;
            }, CancellationToken.None);
            server.Note(T($"A backup was made ({(worlds ? T("worlds, settings and mods") : T("settings and mods"))}, {SizeText(made.Size)}).") + (skipped.Count > 0 ? " " + T($"The server didn't let these files of mods be read: {string.Join(", ", skipped.Take(5))}") : ""));
            return null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            AppLog.Failed($"backing up “{server.Settings.Name}”", ex);
            return ex.Message;
        }
        finally
        {
            try { if (live != null) File.Delete(live); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Failed("deleting the server's own copy", ex); }
            (server.Busy, _backingUp) = (null, null);
            RefreshAll();
        }
    }

    private static string NothingYet => T("There is nothing to back up yet: it has never been started.");

    private async Task BackUpWhatIsDueAsync()
    {
        if (_backupWork != null || _closing || _install != null) return;
        var now = DateTime.UtcNow;
        var due = _servers.All.Where(s => s is { Busy: null, IsInstalling: false, Runner.State: ServerState.Running } && _backupNotBefore.GetValueOrDefault(s) <= now
            && Backups.IsDue(s.Settings.BackupMinutes, _backupFiles.FirstOrDefault(b => b.Info.ServerId == s.Settings.Id && (b.Info.Worlds || !s.Settings.BackupWorlds))?.Info.Made, s.StartedAt, now)).ToList();
        if (due.Count > 0) await BackUpAsync(due, BackupReason.Automatic);
    }

    private async Task RestoreAsync(BackupFile backup)
    {
        var info = backup.Info;
        var own = _servers.All.FirstOrDefault(s => s.Settings.Id == info.ServerId);
        if ((own ?? Server) is not { } server) { Ask.Tell(this, T("There is no server to restore it to"), T("Make a server first with New Server. Then choose this backup again.")); return; }
        if (_backupWork != null || _closing) return;
        var name = server.Settings.Name;
        var text = new List<string>();
        if (own == null) text.Add(T($"“{info.Server}” isn't in the list any more. The backup goes to “{name}”, the server chosen at the top right."));
        text.Add(info.Worlds ? T($"The worlds, players, settings and mods of “{name}” become as they were on {info.Made.ToLocalTime():g}. Worlds made since then are replaced too.")
            : T($"The settings and mods of “{name}” become as they were on {info.Made.ToLocalTime():g}. Its worlds stay as they are now."));
        text.Add(T("What there is now is backed up first, so you can go back."));
        if (info.Version.Length > 0 && server.Installed is { } installed && installed.ToString() != info.Version) text.Add(T($"The backup is from version {info.Version} of the server, and this server has {installed}. Worlds from a newer version may not work."));
        if (!server.IsStopped) text.Add(T("The server runs. It is stopped first, which disconnects anyone playing, and started again afterwards."));
        if (!Ask.SureOfRisk(this, T("Restore this backup?"), string.Join("\n\n", text), T("Restore"), T("Cancel"))) return;
        if (_backupWork != null || _closing || server.Busy != null || server.IsInstalling || !_servers.All.Contains(server)) return;

        using var work = _backupWork = new CancellationTokenSource();
        var was = !server.IsStopped;
        string? problem = null;
        try
        {
            if (was) await StopServerAsync(server);
            if (_closing || !server.IsStopped) return;
            _backupText.Set(T($"Backing up what “{name}” has now..."), Theme.Second);
            problem = await BackUpOneAsync(server, BackupReason.BeforeRestore, info.Worlds, work.Token);
            if (problem == NothingYet) problem = null;
            if (problem == null && !work.IsCancellationRequested && server is { Busy: null, IsStopped: true })
            {
                server.Busy = T("Restoring a backup");
                _backupText.Set(T($"Restoring “{name}”..."), Theme.Second);
                RefreshAll();
                try
                {
                    await Task.Run(() => Backups.Restore(server.Layout, backup));
                    if (info.Worlds) server.Settings.Universe = info.Universe;
                    Save();
                    server.Note(T($"The backup of {info.Made.ToLocalTime():g} was restored."));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    AppLog.Failed("restoring a backup", ex);
                    problem = ex.Message;
                }
                finally { server.Busy = null; }
            }
            else problem ??= "";
        }
        finally
        {
            _backupWork = null;
            _backupText.Set(problem == null ? T($"“{name}” is as it was on {info.Made.ToLocalTime():g}.") : problem.Length == 0 ? T("Cancelled. Nothing was restored.") : T("The backup was not restored."), problem is { Length: > 0 } ? Theme.Amber : Theme.Second);
        }
        if (was) StartServer(server);
        await ReadBackupsAsync();
        RefreshAll();
        if (problem is { Length: > 0 } && !_closing) Ask.Tell(this, T("The backup was not restored"), T($"“{name}” is as it was.\n\n{problem}"));
    }

    private async Task DeleteBackupsAsync()
    {
        var chosen = ChosenBackups;
        if (chosen.Count == 0 || _backupWork != null) return;
        if (!Ask.SureOfRisk(this, chosen.Count == 1 ? T("Delete this backup?") : T($"Delete {chosen.Count} backups?"), T("They don't go to the Recycle Bin. The servers themselves stay as they are."), T("Delete"), T("Cancel"))) return;
        try { foreach (var one in chosen) File.Delete(one.Path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("Not everything could be deleted"), ex.Message); }
        await ReadBackupsAsync();
    }

    private async Task ChooseBackupFolderAsync()
    {
        using var dialog = new FolderBrowserDialog { Description = T("Choose the folder for backups, such as one on another drive"), UseDescriptionForTitle = true, ShowNewFolderButton = true };
        if (dialog.ShowDialog(this) != DialogResult.OK || _backupWork != null) return;
        var folder = dialog.SelectedPath;
        if (_servers.All.Any(s => (folder + "\\").StartsWith(s.Layout.Root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)))
        {
            Ask.Tell(this, T("That folder can't be used"), T("It belongs to a server, and would be deleted with it. Choose one elsewhere."));
            return;
        }
        var before = _backups.Folder;
        _settings.BackupFolder = folder;
        Save();
        _backups = new Backups(BackupFolder);
        if (_backupFiles.Count > 0) _backupText.Set(T($"New backups go to the other folder. Those made before are still in {before}. To see them here, move what is in that folder to the new one."), Theme.Second);
        await ReadBackupsAsync();
    }

    /// <summary>A server isn't started while its files are read: whoever restarts it waits until the backup is done.</summary>
    private async Task BackupDoneAsync(ServerInstance server)
    {
        if (_backingUp == server) server.Note(T("It is restarted when its backup is done."));
        while (_backingUp == server && !_closing) await Task.Delay(200);
    }

    private readonly HashSet<ServerInstance> _restarting = [];
}
