using System.Globalization;
using System.Text.RegularExpressions;

namespace HytaleManager;

/// <summary>One of the daily log files.</summary>
public sealed record LogDay(DateTime Day, string Path, long Size);

/// <summary>Which lines of a log file are shown, in the order of the list to choose from.</summary>
public enum LogFilter { Everything, Server, Players, Manager, Problems }

/// <summary>
/// What is kept of a server on the disk: a file for each day with its console and what Hytale Manager did, and who was on
/// it and when. The server's lines come on other threads.
/// </summary>
public sealed partial class ServerLogs : IDisposable
{
    private readonly Lock _lock = new();
    private readonly AppSettings _settings;
    private readonly ActivityLog _log;
    private readonly PlayerHistory _history;

    public string Folder { get; }

    /// <summary>Somebody came or went. Comes on any thread.</summary>
    public event Action? VisitsChanged;

    public ServerLogs(string folder, AppSettings settings)
    {
        (Folder, _settings) = (folder, settings);
        _log = new ActivityLog(folder) { DaysToKeep = settings.LogDays };
        _history = new PlayerHistory(folder, DateTime.UtcNow, settings.PlayerHistoryDays);
    }

    public void OnLine(string line, Func<string> world)
    {
        _log.Write(line);
        if (PlayerActivity.Parse(line) is not { } player) return;
        lock (_lock)
        {
            if (!player.Joins) _history.Left(player.Id, DateTime.UtcNow);
            else if (_settings.KeepPlayerHistory) _history.Joined(player.Id, player.Name, world(), DateTime.UtcNow);
        }
        VisitsChanged?.Invoke();
    }

    /// <summary>A line of Hytale Manager itself, or a command.</summary>
    public void Note(string text) => _log.Write($"[{DateTime.Now:HH:mm:ss}] {text}");

    /// <summary>The server isn't running.</summary>
    public void Nobody()
    {
        lock (_lock) _history.EveryoneLeft(DateTime.UtcNow);
        VisitsChanged?.Invoke();
    }

    /// <summary>Every minute, so that little is lost if the app is cut off.</summary>
    public void StillOnline() { lock (_lock) _history.StillOnline(DateTime.UtcNow); }

    public IReadOnlyList<Visit> Visits { get { lock (_lock) return _history.Visits; } }
    public string? Problem { get { lock (_lock) return _history.Problem; } }
    public int VisitsOlderThan(int days) { lock (_lock) return _history.OlderThan(DateTime.UtcNow, days); }
    public void ClearVisits() { lock (_lock) _history.Clear(); }

    public int FilesOlderThan(int days) => _log.OlderThan(days).Count;

    /// <summary>Deletes what is older than the settings say.</summary>
    public void Prune()
    {
        lock (_lock) _history.Prune(DateTime.UtcNow, _settings.PlayerHistoryDays);
        _log.DaysToKeep = _settings.LogDays;
        _log.Prune();
    }

    /// <summary>Deletes the file of a day. Today's is open for writing, and starts again with the next line.</summary>
    public void DeleteDay(LogDay day) => _log.WhileClosed(() => File.Delete(day.Path));

    public void Delete()
    {
        _log.Dispose();
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    public void Dispose() => _log.Dispose();

    // ───────────────────────────── Visits from before ─────────────────────────────

    /// <summary>Once: begins the history with who was on the server according to its own log files.</summary>
    public void ImportVisits(ServerLayout layout)
    {
        lock (_lock) if (_history.Exists || !_settings.KeepPlayerHistory) return;
        try
        {
            var folder = Path.Combine(layout.ServerFolder, "logs");
            if (!Directory.Exists(folder)) return;
            var titles = Worlds.All(layout).GroupBy(w => w.Name).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => Worlds.Facts(layout, g.First()).Title);
            var visits = new List<Visit>();
            // Not those of a server that runs now: that one's visits aren't over.
            foreach (var file in new DirectoryInfo(folder).GetFiles("*.log").Where(f => _settings.PlayerHistoryDays == 0 || f.LastWriteTimeUtc > DateTime.UtcNow.AddDays(-_settings.PlayerHistoryDays)).OrderBy(f => f.Name))
                visits.AddRange(VisitsIn(Lines(file.FullName), file.LastWriteTimeUtc));
            lock (_lock) _history.Import(visits.Select(v => v with { World = titles.GetValueOrDefault(v.World, v.World) }));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return; }
        VisitsChanged?.Invoke();
    }

    /// <summary>The visits in one log file of the server. Those that have no end in it end with the file.</summary>
    internal static IReadOnlyList<Visit> VisitsIn(IEnumerable<string> lines, DateTime end)
    {
        var visits = new List<Visit>();
        var online = new Dictionary<string, Visit>();
        foreach (var line in lines)
        {
            if (PlayerActivity.Parse(line) is { } player)
            {
                if (player.Joins) online.TryAdd(player.Id, new Visit(player.Id, player.Name, "", player.Time, null));
                else if (online.Remove(player.Id, out var visit)) visits.Add(visit with { Left = player.Time });
            }
            else if (InWorld().Match(line) is { Success: true } m && online.TryGetValue(m.Groups[2].Value, out var visit) && visit.World.Length == 0)
                online[visit.Id] = visit with { World = m.Groups[1].Value };
        }
        visits.AddRange(online.Values.Select(v => v with { Left = end > v.Joined ? end : v.Joined }));
        return visits;
    }

    // ───────────────────────────── The daily files ─────────────────────────────

    /// <summary>The daily files, the newest first.</summary>
    public static IReadOnlyList<LogDay> DaysIn(string folder)
    {
        if (!Directory.Exists(folder)) return [];
        var days = new List<LogDay>();
        foreach (var path in Directory.GetFiles(folder, "*.log"))
        {
            if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) continue;
            using var file = Open(path); // the folder has an old size for the one being written
            days.Add(new LogDay(day, path, file.Length));
        }
        return [.. days.OrderByDescending(d => d.Day)];
    }

    private static FileStream Open(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

    private static IEnumerable<string> Lines(string path)
    {
        using var reader = new StreamReader(Open(path));
        while (reader.ReadLine() is { } line) yield return line;
    }

    /// <summary>The last lines of a file that are of this kind and have this text in them.</summary>
    /// <param name="all">How many there are in the file.</param>
    public static IReadOnlyList<ConsoleLine> Read(string path, LogFilter filter, string search, int most, out int all) => Choose(Lines(path), filter, search, most, out all);

    internal static IReadOnlyList<ConsoleLine> Choose(IEnumerable<string> lines, LogFilter filter, string search, int most, out int all)
    {
        var one = new ConsoleLog(1); // tells how serious a line is
        var chosen = new Queue<ConsoleLine>();
        all = 0;
        long next = 0;
        foreach (var text in lines)
        {
            var own = OwnLine().Match(text);
            if (own.Success) one.Add(text, text.AsSpan(own.Length).StartsWith("> ") ? LineLevel.Command : LineLevel.Manager); else one.AddOutput(text);
            var line = one.Read(ref next)[0];
            var shown = filter switch
            {
                LogFilter.Server => !own.Success,
                LogFilter.Manager => own.Success,
                LogFilter.Players => PlayerActivity.Parse(text) != null || own.Success && Moderation().IsMatch(text, own.Length),
                LogFilter.Problems => own.Success ? Problems().IsMatch(text) : line.Level >= LineLevel.Warning,
                _ => true,
            };
            if (!shown || search.Length > 0 && !text.Contains(search, StringComparison.CurrentCultureIgnoreCase)) continue;
            all++;
            chosen.Enqueue(line);
            if (chosen.Count > most) chosen.Dequeue();
        }
        return [.. chosen];
    }

    [GeneratedRegex(@"^\[\d\d:\d\d:\d\d\] ")]
    private static partial Regex OwnLine();

    [GeneratedRegex(@"\G> /(?:kick|ban|unban|whitelist|op)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Moderation();

    [GeneratedRegex(@"\b(?:fail(?:ed|s|ure)?|errors?|could not|couldn't|didn't|was not|unexpectedly|without being authorized)\b", RegexOptions.IgnoreCase)]
    private static partial Regex Problems();

    [GeneratedRegex(@"^\[[^\]]*\]\s+\[World\|[^\]]*\]\s+Player '.*' joined world '(.*)' at location .*\(([0-9a-fA-F-]{36})\)\s*$")]
    private static partial Regex InWorld();
}
