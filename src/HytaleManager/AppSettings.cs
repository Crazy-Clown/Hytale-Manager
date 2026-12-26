using System.Text.Json;
using System.Text.Json.Nodes;

namespace HytaleManager;

/// <summary>What to do with a new version of the server.</summary>
public enum UpdateMode { Tell, WhenQuiet, AfterWarning }

/// <summary>What Hytale Manager remembers of one server.</summary>
public sealed class ServerSettings
{
    /// <summary>Stays the same when the server gets another name; its firewall rule is found by it.</summary>
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = "";

    /// <summary>One of <see cref="ServerColours"/>.</summary>
    public int Colour { get; set; }

    public string Folder { get; set; } = "";

    /// <summary>The UDP port players connect to.</summary>
    public int Port { get; set; } = LaunchOptions.DefaultPort;

    public int MemoryGb { get; set; } = 4;
    public bool RestartAfterCrash { get; set; } = true;

    /// <summary>Start it when Hytale Manager opens.</summary>
    public bool StartWithManager { get; set; }

    /// <summary>The universe with the world that is loaded, from the Server folder.</summary>
    public string Universe { get; set; } = Worlds.Original;

    /// <summary>It is authorized with the sign-in that Hytale Manager keeps, even if it has one of its own.</summary>
    public bool UseAccount { get; set; }

    /// <summary>The minutes between automatic backups; 0 is never. A server that is set up here starts without; one that was here before had the server's own, every 30 minutes.</summary>
    public int BackupMinutes { get; set; } = 30;

    /// <summary>Whether backups have its worlds too, and not only its settings and mods.</summary>
    public bool BackupWorlds { get; set; } = true;

    /// <summary>The user said no when Windows asked to open this port, so it isn't asked again until the port changes.</summary>
    public int FirewallRefusedPort { get; set; }

    /// <summary>Look for new versions, every so many minutes.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public int CheckMinutes { get; set; } = 1440;

    public UpdateMode UpdateMode { get; set; }

    /// <summary>How long nobody must have played before an update installs itself.</summary>
    public int QuietMinutes { get; set; } = 90;

    /// <summary>How long before an update the players are warned.</summary>
    public int WarnMinutes { get; set; } = 30;

    /// <summary>The channel its versions come from: release or pre-release.</summary>
    public string Patchline { get; set; } = ServerVersion.Release;
}

/// <summary>What Hytale Manager remembers, in Data\settings.json next to the exe.</summary>
public sealed class AppSettings
{
    public List<ServerSettings> Servers { get; set; } = [];

    /// <summary>The id of the server that is shown.</summary>
    public string Selected { get; set; } = "";

    /// <summary>The java.exe the user chose, or empty to look for one.</summary>
    public string JavaExe { get; set; } = "";

    /// <summary>Keep a rule in Windows Firewall for the port of every server.</summary>
    public bool ManageFirewall { get; set; } = true;

    /// <summary>Look for new versions of Hytale Manager itself.</summary>
    public bool CheckForAppUpdates { get; set; } = true;

    /// <summary>Install them once nobody has played on any server for so many minutes.</summary>
    public bool AutoInstallAppUpdates { get; set; }
    public int AppQuietMinutes { get; set; } = 120;

    /// <summary>The version that was installed by itself last: if it is still offered, that didn't work, and isn't tried again.</summary>
    public string? AppUpdateTried { get; set; }

    /// <summary>The ids of the servers that were stopped for an update of Hytale Manager, which the new version starts again.</summary>
    public List<string> StartAfterUpdate { get; set; } = [];

    /// <summary>Note who was on a server and when, for so many days; 0 is without a limit.</summary>
    public bool KeepPlayerHistory { get; set; } = true;
    public int PlayerHistoryDays { get; set; } = 365;

    /// <summary>How many days log files are kept; 0 is without a limit.</summary>
    public int LogDays { get; set; } = 30;
    public bool LogNewestFirst { get; set; }

    /// <summary>Where backups go, or empty for the usual folder in Data.</summary>
    public string BackupFolder { get; set; } = "";

    /// <summary>How many automatic backups are kept of each server; 0 is all.</summary>
    public int BackupKeep { get; set; } = 10;

    /// <summary>Commands the user put a star on.</summary>
    public List<string> FavouriteCommands { get; set; } = [];

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(AppContext.BaseDirectory, "Data", "settings.json");

    public static AppSettings Load(string file)
    {
        try
        {
            var root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject ?? throw new JsonException();
            var settings = root.Deserialize<AppSettings>() ?? new AppSettings();
            if (!root.ContainsKey(nameof(Servers)))
            {
                // Version 0.1 knew one server, whose settings were the only ones.
                File.Copy(file, file + ".v0.1", overwrite: true);
                if ((string?)root["ServerFolder"] is { Length: > 0 } folder)
                {
                    var only = root.Deserialize<ServerSettings>()!;
                    (only.Name, only.Folder) = ("Hytale Server", folder);
                    settings.Servers = [only];
                }
            }
            settings.Repair();
            return settings;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new AppSettings(); }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or FormatException)
        {
            File.Copy(file, file + ".bad", overwrite: true); // kept, so nothing is lost when new settings are saved
            return new AppSettings();
        }
    }

    /// <summary>Makes sense of a file that was changed by hand.</summary>
    private void Repair()
    {
        Servers = [.. (Servers ?? []).Where(s => s is { Folder.Length: > 0 })];
        FavouriteCommands ??= [];
        StartAfterUpdate ??= [];
        (PlayerHistoryDays, LogDays) = (Math.Max(0, PlayerHistoryDays), Math.Max(0, LogDays));
        AppQuietMinutes = Math.Clamp(AppQuietMinutes, 1, DurationField.Most);
        JavaExe ??= "";
        BackupFolder ??= "";
        if (!Path.IsPathFullyQualified(BackupFolder)) BackupFolder = "";
        if (!Backups.Counts.Contains(BackupKeep)) BackupKeep = 10;
        var ids = new HashSet<string>();
        foreach (var server in Servers)
        {
            // The id becomes part of a script for the firewall, so it is only ever letters and digits.
            if (server.Id is not { Length: 32 } || !server.Id.All(char.IsAsciiHexDigit) || !ids.Add(server.Id)) ids.Add(server.Id = Guid.NewGuid().ToString("N"));
            if (string.IsNullOrWhiteSpace(server.Name)) server.Name = "Hytale Server";
            if (server.Patchline != ServerVersion.PreRelease) server.Patchline = ServerVersion.Release;
            if (!Worlds.IsUniverse(server.Universe)) server.Universe = Worlds.Original;
            server.BackupMinutes = Backups.Times.MinBy(t => Math.Abs((long)t - server.BackupMinutes));
            server.CheckMinutes = Math.Clamp(server.CheckMinutes, 5, DurationField.Most);
            server.QuietMinutes = Math.Clamp(server.QuietMinutes, 1, DurationField.Most);
            server.WarnMinutes = Math.Clamp(server.WarnMinutes, 1, DurationField.Most);
            if (!Enum.IsDefined(server.UpdateMode)) server.UpdateMode = UpdateMode.Tell;
            server.Port = Math.Clamp(server.Port, 1, 65535);
            server.MemoryGb = Math.Clamp(server.MemoryGb, 0, 1024);
            server.Colour = Math.Clamp(server.Colour, 0, ServerColours.All.Count - 1);
        }
        if (Servers.All(s => s.Id != Selected)) Selected = Servers.FirstOrDefault()?.Id ?? "";
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(this, Json));
        File.Move(temporary, file, overwrite: true);
    }
}

/// <summary>The colours that tell servers apart.</summary>
public static class ServerColours
{
    public static IReadOnlyList<(string Name, Color Colour)> All { get; } =
    [
        (T("Gold"), Color.FromArgb(0xE0, 0xBC, 0x6A)), (T("Purple"), Color.FromArgb(0xA8, 0x6B, 0xF5)), (T("Teal"), Color.FromArgb(0x22, 0xD3, 0xD3)),
        (T("Green"), Color.FromArgb(0x5F, 0xCB, 0x86)), (T("Blue"), Color.FromArgb(0x5B, 0x9D, 0xF9)), (T("Orange"), Color.FromArgb(0xF5, 0x8B, 0x4B)),
        (T("Pink"), Color.FromArgb(0xF0, 0x7C, 0xB4)), (T("Red"), Color.FromArgb(0xE5, 0x5B, 0x5B)),
    ];

    /// <summary>The first colour that the fewest servers have.</summary>
    public static int Next(IEnumerable<ServerSettings> servers)
    {
        var used = servers.Select(s => s.Colour).ToList();
        return Enumerable.Range(0, All.Count).MinBy(c => used.Count(u => u == c));
    }
}
