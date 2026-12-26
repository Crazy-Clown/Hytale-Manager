using System.Globalization;
using System.Text;

namespace HytaleManager;

// The Logs page: who was on the selected server and when, its daily log files, and those of Hytale Manager itself.
internal sealed partial class MainForm
{
    private const int MostVisits = 1000, MostLogLines = 20_000;
    private static readonly int[] KeepDays = [30, 90, 365, 0]; // in the order of the lists; 0 is without a limit

    private Control _logsPage = null!;
    private readonly Choice _logsWhat = new(T("Logs")) { Wide = 210 }, _visitPlayer = new(T("Player")) { Wide = 180 }, _visitWorld = new(T("World")) { Wide = 180 },
        _logDay = new(T("Day")) { Wide = 210 }, _logKind = new(T("Lines to show")) { Wide = 200 }, _visitDays = new(T("How long visits are kept")) { Wide = 130 }, _logDays = new(T("How long log files are kept")) { Wide = 130 };
    private readonly Field _logSearch = new(T("Search"), Glyphs.Search);
    private readonly VisitList _visits = new(T("Player"), T("World"), T("Joined"), T("Left"), T("Time online"));
    private readonly ConsoleView _logView = new() { AccessibleName = T("Log file") };
    private readonly Note _logsText = new();
    private readonly PushButton _visitExport = new(T("Export...")), _visitClear = new(T("Clear History..."), Glyphs.Remove), _logFolder = new(T("Open Folder"), Glyphs.Folder), _logDelete = new(T("Delete This Log..."), Glyphs.Remove);
    private readonly Toggle _visitKeep = new(T("Keep a history of players for")), _logNewest = new(T("Newest on top"));
    private readonly Note _logKeep = new(T("Keep log files for"), Theme.Body, Theme.Text);
    private readonly System.Windows.Forms.Timer _logSearchTimer = new() { Interval = 300 };
    private IReadOnlyList<(string? Id, string Name)> _visitPlayers = [];
    private IReadOnlyList<string?> _visitWorlds = [];
    private IReadOnlyList<LogDay> _days = [];
    private IReadOnlyList<Visit> _chosenVisits = [];
    private ServerInstance? _logsOf;
    private int _logReading; // the newest request to read a file: an older one that is done later doesn't count

    /// <summary>What to show at the top, the list or the text over all that is left, and what to do with it at the bottom.</summary>
    private sealed class LogsPage : Panel
    {
        private readonly Control _top, _bottom;
        private readonly Control[] _middle;
        private Rectangle _frame;

        public LogsPage(Control top, Control[] middle, Control bottom)
        {
            (_top, _middle, _bottom, BackColor, DoubleBuffered) = (top, middle, bottom, Theme.Base, true);
            Controls.AddRange([top, .. middle, bottom]);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            var (left, width) = (Theme.U(28), Math.Max(1, Width - Theme.U(56)));
            var (high, low) = (_top.GetPreferredSize(new Size(width, 0)).Height, _bottom.GetPreferredSize(new Size(width, 0)).Height);
            _top.SetBounds(left, Theme.U(24), width, high);
            _bottom.SetBounds(left, Height - Theme.U(24) - low, width, low);
            var frame = Rectangle.FromLTRB(left, _top.Bottom + Theme.U(16), left + width, Math.Max(_top.Bottom + Theme.U(17), _bottom.Top - Theme.U(14)));
            if (frame != _frame) { _frame = frame; Invalidate(); }
            foreach (var control in _middle) control.Bounds = Rectangle.Inflate(frame, -Theme.U(12), -Theme.U(10));
        }

        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); PerformLayout(); }
        protected override void OnPaint(PaintEventArgs e) => Theme.Box(e.Graphics, _frame, Theme.CardDark, Theme.Border, 12);
    }

    private bool ShowsVisits => _logsWhat.Selected == 0;
    private bool ShowsOwnLog => _logsWhat.Selected == 2;
    private string? LogFolder => ShowsOwnLog ? AppLog.Folder : Server?.Logs?.Folder;
    private bool _wasOwnLog;

    private Control BuildLogsPage()
    {
        static (string, Color?)[] Items(params string[] texts) => [.. texts.Select(t => (t, (Color?)null))];
        _logsWhat.Set(Items(T("Player history"), T("Server log"), T("Hytale Manager's log")), 0);
        _logKind.Set(Items(T("Everything"), T("Server only"), T("Player events"), T("Hytale Manager only"), T("Warnings and errors")), 0); // as LogFilter
        var keep = Items(T("30 days"), T("90 days"), T("1 year"), T("No limit"));
        void ShowKept()
        {
            _filling = true;
            _visitDays.Set(keep, Math.Max(0, Array.IndexOf(KeepDays, _settings.PlayerHistoryDays)));
            _logDays.Set(keep, Math.Max(0, Array.IndexOf(KeepDays, _settings.LogDays)));
            (_visitKeep.Checked, _logNewest.Checked, _visitDays.Enabled) = (_settings.KeepPlayerHistory, _settings.LogNewestFirst, _settings.KeepPlayerHistory);
            _filling = false;
        }
        ShowKept();

        _logsWhat.Chosen += _ => FillLogs();
        _visitPlayer.Chosen += _ => ShowVisits();
        _visitWorld.Chosen += _ => ShowVisits();
        _logDay.Chosen += async _ => await ShowLogAsync();
        _logKind.Chosen += async _ => await ShowLogAsync();
        _logSearch.Input.TextChanged += (_, _) => { _logSearchTimer.Stop(); _logSearchTimer.Start(); };
        _logSearchTimer.Tick += async (_, _) => { _logSearchTimer.Stop(); await ShowLogAsync(); };
        _logNewest.CheckedChanged += async (_, _) => { if (_filling) return; _settings.LogNewestFirst = _logNewest.Checked; Save(); await ShowLogAsync(); };
        _visitKeep.CheckedChanged += (_, _) =>
        {
            if (_filling) return;
            _settings.KeepPlayerHistory = _visitDays.Enabled = _visitKeep.Checked;
            Save();
            ShowVisits();
        };
        _visitDays.Chosen += i => Keep(i, s => s.VisitsOlderThan(KeepDays[i]), n => T($"{n} visits are older than that, on all servers together. They are deleted for good."), () => _settings.PlayerHistoryDays = KeepDays[i]);
        _logDays.Chosen += i => Keep(i, s => s.FilesOlderThan(KeepDays[i]), n => T($"{n} log files are older than that, those of all servers and of Hytale Manager together. They are deleted for good."), () => _settings.LogDays = KeepDays[i], AppLog.FilesOlderThan(KeepDays[i]));
        void Keep(int index, Func<ServerLogs, int> older, Func<int, string> says, Action set, int own = 0)
        {
            var logs = _servers.All.Select(s => s.Logs).OfType<ServerLogs>().ToList();
            var count = logs.Sum(older) + own;
            if (count == 0 || Ask.SureOfRisk(this, T("Delete what is older?"), says(count), T("Delete"), T("Cancel")))
            {
                set();
                Save();
                foreach (var one in logs) one.Prune();
                AppLog.Keep(_settings.LogDays);
            }
            ShowKept();
            FillLogs();
        }
        _visitExport.Click += (_, _) => ExportVisits();
        _visitClear.Click += (_, _) =>
        {
            if (Server is not { Logs: { } logs } server || !Ask.SureOfRisk(this, T("Clear the player history?"), T($"Every visit to “{server.Settings.Name}” is deleted, of all players and worlds. This can't be undone."), T("Clear History"), T("Cancel"))) return;
            logs.ClearVisits();
            FillLogs();
        };
        _logFolder.Click += (_, _) => { if (LogFolder is { } folder) { Directory.CreateDirectory(folder); OpenFolder(this, folder); } };
        _logDelete.Click += (_, _) =>
        {
            if (ChosenDay is not { } day || !Ask.SureOfRisk(this, T($"Delete the log of {day.Day:d}?"), T("Everything logged on that day is deleted for good. Other days and the player history stay."), T("Delete"), T("Cancel"))) return;
            try { if (ShowsOwnLog) AppLog.DeleteDay(day); else Server?.Logs?.DeleteDay(day); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("The log could not be deleted"), ex.Message); }
            FillLogs();
        };
        Disposed += (_, _) => _logSearchTimer.Dispose();
        _updateTimer.Tick += (_, _) =>
        {
            foreach (var server in _servers.All) server.Logs?.StillOnline();
            if (_logsPage.Visible && ShowsVisits && _visits.SelectedItems.Count == 0) FillLogs(); // the time of those online
        };
        return _logsPage = new LogsPage(new Row(_logsWhat, _visitPlayer, _visitWorld, _logDay, _logKind, _logSearch) { Fill = _logSearch, BackColor = Theme.Base }, [_visits, _logView], new Stack
        {
            Gap = 12, BackColor = Theme.Base,
            Controls = { _logsText, new Row(_visitKeep, _visitDays, _visitExport, _visitClear, _logNewest, _logKeep, _logDays, _logFolder, _logDelete) { BackColor = Theme.Base } },
        });
    }

    /// <summary>Shows what there is now.</summary>
    private void FillLogs()
    {
        var visits = ShowsVisits;
        foreach (var control in new Control[] { _visitPlayer, _visitWorld, _visitKeep, _visitDays, _visitExport, _visitClear }) Stack.Show(control, visits, layOut: false);
        foreach (var control in new Control[] { _logDay, _logKind, _logSearch, _logNewest, _logKeep, _logDays, _logFolder, _logDelete }) Stack.Show(control, !visits, layOut: false);
        Stack.Show(_logKind, !visits && !ShowsOwnLog, layOut: false); // it is all of one kind
        (_visits.Visible, _logView.Visible) = (visits, !visits);
        var same = _logsOf == Server;
        _logsOf = Server;
        if (visits)
        {
            var all = Server?.Logs?.Visits ?? [];
            var (player, world) = same ? (_visitPlayers.ElementAtOrDefault(_visitPlayer.Selected).Id, _visitWorlds.ElementAtOrDefault(_visitWorld.Selected)) : (null, null);
            _visitPlayers = [(null, T("All players")), .. all.GroupBy(v => v.Id).Select(g => ((string?)g.Key, g.First().Name)).OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)]; // by their newest name
            _visitWorlds = [null, .. all.Select(v => v.World).Where(w => w.Length > 0).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)];
            _visitPlayer.Set([.. _visitPlayers.Select(p => (p.Name, (Color?)null))], Math.Max(0, _visitPlayers.ToList().FindIndex(p => p.Id == player)));
            _visitWorld.Set([.. _visitWorlds.Select(w => (w ?? T("All worlds"), (Color?)null))], Math.Max(0, _visitWorlds.ToList().IndexOf(world)));
            ShowVisits();
            return;
        }
        var chosen = same && _wasOwnLog == ShowsOwnLog ? ChosenDay?.Day : null;
        _wasOwnLog = ShowsOwnLog;
        try { _days = LogFolder is { } folder ? ServerLogs.DaysIn(folder) : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _days = []; }
        _logDay.Set([.. _days.Select(d => ($"{d.Day:yyyy-MM-dd}  ({SizeText(d.Size)})", (Color?)null))], _days.Count == 0 ? -1 : Math.Max(0, _days.ToList().FindIndex(d => d.Day == chosen)));
        _ = ShowLogAsync();
    }

    private static string SizeText(long bytes) => bytes >= 1048576 ? T($"{bytes / 1048576.0:0.0} MB") : T($"{Math.Max(1, bytes / 1024)} KB");

    private LogDay? ChosenDay => _days.ElementAtOrDefault(_logDay.Selected);

    private void ShowVisits()
    {
        var now = DateTime.UtcNow;
        var (player, world) = (_visitPlayers.ElementAtOrDefault(_visitPlayer.Selected).Id, _visitWorlds.ElementAtOrDefault(_visitWorld.Selected));
        var visits = _chosenVisits = [.. (Server?.Logs?.Visits ?? []).Where(v => (player == null || v.Id == player) && (world == null || v.World == world))];
        _visits.BeginUpdate();
        _visits.Items.Clear();
        foreach (var visit in visits.Take(MostVisits))
        {
            var row = new ListViewItem([visit.Name, visit.World.Length > 0 ? visit.World : "–", $"{visit.Joined.ToLocalTime():g}", visit.Left is { } left ? $"{left.ToLocalTime():g}" : T("Online now"), TimeText(visit.Length(now))]) { UseItemStyleForSubItems = false };
            foreach (ListViewItem.ListViewSubItem cell in row.SubItems) cell.ForeColor = Theme.Text;
            if (visit.Left == null) row.SubItems[3].ForeColor = Theme.Green;
            _visits.Items.Add(row);
        }
        _visits.EndUpdate();
        _visits.Fit();
        var total = visits.Aggregate(TimeSpan.Zero, (sum, v) => sum + v.Length(now));
        _logsText.Set(Server?.Logs is not { } logs ? T("Add a server first, on the Servers page.") : logs.Problem is { } problem ? T($"The player history could not be read or saved completely: {problem}")
            : visits.Count > 0 ? T($"Visits: {visits.Count}   ·   Players: {visits.Select(v => v.Id).Distinct().Count()}   ·   {TimeText(total)} in all") + (visits.Count > MostVisits ? "   ·   " + T($"the newest {MostVisits} are shown") : "")
            : _settings.KeepPlayerHistory ? T("Nobody has been on this server yet. Players appear here as soon as they join.") : T("The history is turned off."));
        _visitExport.Enabled = visits.Count > 0;
        _visitClear.Enabled = Server?.Logs?.Visits.Any(v => v.Left != null) == true;
        _logsPage.PerformLayout();
    }

    private static string TimeText(TimeSpan time) => time.TotalDays >= 1 ? T($"{(int)time.TotalDays} d {time.Hours} h") : time.TotalHours >= 1 ? T($"{time.Hours} h {time.Minutes} min")
        : time.TotalMinutes >= 1 ? T($"{time.Minutes} min") : T($"{time.Seconds} s");

    private async Task ShowLogAsync()
    {
        var reading = ++_logReading;
        var (day, kind, search) = (ChosenDay, ShowsOwnLog ? LogFilter.Everything : (LogFilter)_logKind.Selected, _logSearch.Input.Text.Trim());
        _logDelete.Enabled = day != null;
        IReadOnlyList<ConsoleLine> lines = [];
        var all = 0;
        string? failed = null;
        if (day != null)
            try { lines = await Task.Run(() => ServerLogs.Read(day.Path, kind, search, MostLogLines, out all)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = ex.Message; }
        if (reading != _logReading || IsDisposed) return;
        var newest = _settings.LogNewestFirst;
        _logView.Clear();
        _logView.AddLines(newest ? lines.Reverse() : lines, follow: !newest);
        if (newest) { _logView.Select(0, 0); _logView.ScrollToCaret(); }
        _logsText.Set(failed != null ? T($"The log could not be read: {failed}") : day == null ? T("No log files yet. They begin when the server starts.")
            : T($"Lines: {all}") + (all > lines.Count ? "   ·   " + T($"the last {lines.Count} are shown") : "") + (ShowsOwnLog ? "" : "   ·   " + T("The server writes its times in UTC, Hytale Manager in the time of this PC.")));
        _logsPage.PerformLayout();
    }

    private void ExportVisits()
    {
        using var dialog = new SaveFileDialog { Filter = T("Spreadsheet") + "|*.csv", FileName = $"Hytale player history {DateTime.Now:yyyy-MM-dd}.csv", Title = T("Export the player history") };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            var separator = CultureInfo.CurrentCulture.TextInfo.ListSeparator is [var one] ? one : ','; // the one Excel expects here
            File.WriteAllText(dialog.FileName, PlayerHistory.Csv(_chosenVisits, DateTime.UtcNow, separator), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            _logsText.Set(T($"Visits: {_chosenVisits.Count}, exported to {dialog.FileName}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Ask.Tell(this, T("The history could not be exported"), ex.Message); }
    }
}
