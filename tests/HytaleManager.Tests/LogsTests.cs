namespace HytaleManager.Tests;

public sealed class LogsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("logs-").FullName;
    private readonly AppSettings _settings = new();
    private readonly List<ServerLogs> _open = [];

    public void Dispose()
    {
        foreach (var logs in _open) logs.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private ServerLogs Open(string name = "one")
    {
        var logs = new ServerLogs(Path.Combine(_dir, name), _settings);
        _open.Add(logs);
        return logs;
    }

    private const string Id = "aaaaaaaa-0000-4000-8000-000000000001", Other = "aaaaaaaa-0000-4000-8000-000000000002";
    private static string Adds(string name, string id = Id, string time = "15:36:46") => $"[2026/12/26 {time}   INFO]                     [Universe|P] Adding player '{name} ({id})"; // Hytale leaves out the second quote
    private static string Removes(string name, string id = Id, string time = "15:40:00") => $"[2026/12/26 {time}   INFO]                     [Universe|P] Removing player '{name}' ({id})";
    private static string InWorld(string name, string world, string id = Id) => $"[2026/12/26 15:36:47   INFO]                     [World|{world}] Player '{name}' joined world '{world}' at location Vector3d(1, 2, 3) ({id})";

    [Fact]
    public void Reads_who_comes_and_goes_with_the_time_in_UTC()
    {
        Assert.Equal(new PlayerLine(true, "Robin", Id, new DateTime(2026, 12, 26, 15, 36, 46, DateTimeKind.Utc)), PlayerActivity.Parse(Adds("Robin")));
        Assert.Equal((false, "O'Brien (2)"), PlayerActivity.Parse(Removes("O'Brien (2)")) is { } p ? (p.Joins, p.Name) : default);
        Assert.Null(PlayerActivity.Parse($"[2026/12/26 15:36:46   INFO]   [Chat] Robin: [Universe|P] Adding player 'Fake ({Id})"));
        Assert.Null(PlayerActivity.Parse(InWorld("Robin", "default")));
    }

    [Fact]
    public void The_names_of_those_online_are_known()
    {
        var players = new PlayerActivity(DateTime.Now);
        players.OnLine(Adds("Zoe", Other), DateTime.Now);
        players.OnLine(Adds("Robin"), DateTime.Now);
        Assert.Equal(["Robin", "Zoe"], players.Names);
        players.OnLine(Removes("Zoe", Other), DateTime.Now);
        Assert.Equal(["Robin"], players.Names);
    }

    [Fact]
    public void A_visit_is_kept_from_join_to_leave()
    {
        var logs = Open();
        logs.OnLine(Adds("Robin"), () => "Frag");
        Assert.Null(Assert.Single(logs.Visits).Left);
        logs.OnLine(Removes("Robin"), () => "Frag");
        var visit = Assert.Single(Open().Visits); // read again from the disk
        Assert.Equal(("Robin", "Frag"), (visit.Name, visit.World));
        Assert.NotNull(visit.Left);
    }

    [Fact]
    public void Visits_end_when_the_server_stops_and_when_the_app_was_cut_off()
    {
        var logs = Open();
        logs.OnLine(Adds("Robin"), () => "Frag");
        logs.Nobody();
        logs.OnLine(Adds("Zoe", Other), () => "Frag");
        Assert.Equal(1, logs.Visits.Count(v => v.Left == null));
        Assert.Equal(2, Open().Visits.Count(v => v.Left != null)); // nobody told that Zoe left
    }

    [Fact]
    public void Nothing_is_noted_with_the_history_off()
    {
        _settings.KeepPlayerHistory = false;
        var logs = Open();
        logs.OnLine(Adds("Robin"), () => "Frag");
        Assert.Empty(logs.Visits);
    }

    private ServerLayout ServerWithLogs(params (string Name, string[] Lines)[] files)
    {
        var layout = ServerLayout.At(Path.Combine(_dir, "server"));
        Directory.CreateDirectory(Path.Combine(layout.ServerFolder, "logs"));
        foreach (var (name, lines) in files) File.WriteAllLines(Path.Combine(layout.ServerFolder, "logs", name), lines);
        return layout;
    }

    [Fact]
    public void The_history_begins_with_the_servers_own_logs_once()
    {
        var layout = ServerWithLogs(("2026-12-26_15-00-00_server.log", [Adds("Robin"), InWorld("Robin", "Frag"), Removes("Robin"), Adds("Zoe", Other, "16:00:00")]));
        var logs = Open();
        logs.ImportVisits(layout);
        Assert.Equal(2, logs.Visits.Count);
        var visit = logs.Visits.Single(v => v.Id == Id);
        Assert.Equal(("Frag", TimeSpan.FromSeconds(194)), (visit.World, visit.Length(DateTime.UtcNow)));
        Assert.NotNull(logs.Visits.Single(v => v.Id == Other).Left); // the server was cut off: until the file ends

        logs.ClearVisits();
        logs.ImportVisits(layout);
        Assert.Empty(logs.Visits);
    }

    [Fact]
    public void A_server_without_logs_is_not_looked_through_again()
    {
        var logs = Open();
        logs.ImportVisits(ServerWithLogs());
        logs.ImportVisits(ServerWithLogs(("2026-12-26_15-00-00_server.log", [Adds("Robin"), Removes("Robin")])));
        Assert.Empty(logs.Visits);
    }

    [Fact]
    public void Both_the_server_and_the_app_are_in_the_daily_file()
    {
        var logs = Open();
        logs.OnLine(Adds("Robin"), () => "Frag");
        logs.Note("Stopping.");
        var day = Assert.Single(ServerLogs.DaysIn(logs.Folder));
        Assert.Equal((DateTime.Today, true), (day.Day, day.Size > 0));
        Assert.Equal(2, ServerLogs.Read(day.Path, LogFilter.Everything, "", 100, out var all).Count);
        Assert.Equal(2, all);
        logs.DeleteDay(day);
        Assert.Empty(ServerLogs.DaysIn(logs.Folder));
        logs.Note("Begins again.");
        Assert.Single(ServerLogs.DaysIn(logs.Folder));
    }

    [Fact]
    public void Lines_are_filtered_by_kind_and_text()
    {
        string[] lines =
        [
            "[2026/12/26 15:00:00   INFO]   [HytaleServer] Starting HytaleServer", "[2026/12/26 15:00:01   WARN]   [Assets] Something is odd", "[2026/12/26 15:00:02 SEVERE]   [World] Something broke",
            Adds("Robin"), "[16:00:00] > /kick Robin", "[16:00:01] The server was not updated. No connection", "[16:00:02] > /who",
        ];
        int[] Of(LogFilter filter, string search = "") => [.. ServerLogs.Choose(lines, filter, search, 100, out _).Select(l => Array.IndexOf(lines, l.Text))];
        Assert.Equal([0, 1, 2, 3, 4, 5, 6], Of(LogFilter.Everything));
        Assert.Equal([0, 1, 2, 3], Of(LogFilter.Server));
        Assert.Equal([3, 4], Of(LogFilter.Players));
        Assert.Equal([4, 5, 6], Of(LogFilter.Manager));
        Assert.Equal([1, 2, 5], Of(LogFilter.Problems));
        Assert.Equal([3, 4], Of(LogFilter.Everything, "robin"));
        Assert.Equal(2, ServerLogs.Choose(lines, LogFilter.Everything, "", 2, out var all).Count);
        Assert.Equal(7, all);
    }

    [Fact]
    public void Old_files_and_visits_are_deleted_and_other_files_stay()
    {
        var folder = Path.Combine(_dir, "one");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "2020-01-01.log"), "old");
        File.WriteAllText(Path.Combine(folder, "notes.log"), "not ours");
        var logs = Open();
        Assert.Equal(1, logs.FilesOlderThan(30));
        Assert.Equal(0, logs.FilesOlderThan(0));
        logs.Prune();
        Assert.Equal(["notes.log"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [Fact]
    public void A_deleted_server_takes_its_logs_with_it()
    {
        var logs = Open();
        logs.Note("Hello");
        logs.Delete();
        Assert.False(Directory.Exists(logs.Folder));
    }

    [Fact]
    public void The_apps_own_log_tells_what_it_did_and_where_it_failed()
    {
        try
        {
            AppLog.Open(_dir, 30);
            AppLog.Write("Two\r\nlines");
            AppLog.Failed("saving", new IOException("The disk is full"));
            try { throw new InvalidOperationException("Oops"); } catch (InvalidOperationException ex) { AppLog.Crash("window", ex); }
            var day = Assert.Single(ServerLogs.DaysIn(AppLog.Folder!));
            var text = string.Join('\n', ServerLogs.Read(day.Path, LogFilter.Everything, "", 1000, out _).Select(l => l.Text));
            Assert.Contains($"Hytale Manager {AppUpdate.Current} started", text);
            Assert.Contains("Two lines", text);
            Assert.Contains("Failed: saving. IOException: The disk is full", text);
            Assert.Contains(nameof(The_apps_own_log_tells_what_it_did_and_where_it_failed), text); // where the mistake happened
        }
        finally { AppLog.Close(); }
        AppLog.Write("Nowhere to write to: no harm");
    }
}
