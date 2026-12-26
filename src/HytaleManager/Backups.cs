using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HytaleManager;

public enum BackupReason { Manual, Automatic, BeforeRestore }

/// <summary>What a backup is of. It is in the backup itself, so that one can be moved to another PC.</summary>
/// <param name="Made">In UTC.</param>
/// <param name="Worlds">Whether the worlds are in it, with their players; else only the settings and mods.</param>
/// <param name="Universe">The universe that was loaded.</param>
/// <param name="Version">That of the Hytale server, or empty.</param>
public sealed record BackupInfo(string ServerId, string Server, DateTime Made, BackupReason Reason, bool Worlds, string Universe, string Version);

public sealed record BackupFile(string Path, long Size, BackupInfo Info);

/// <summary>
/// The backups of all servers: a folder for each, by its id, with a .zip for each backup. In it are the server's settings and mods, and its
/// worlds if the user wants that. Not the server's program, which can be downloaded, and not its sign-in, which is a secret.
/// </summary>
public sealed class Backups(string folder)
{
    private const string About = "hytale-manager-backup.json", Mods = "mods";

    /// <summary>The minutes between automatic backups that can be chosen; 0 is never.</summary>
    public static readonly IReadOnlyList<int> Times = [0, 15, 30, 60, 360, 1440];
    public static readonly IReadOnlyList<int> Counts = [5, 10, 20, 50, 0]; // how many to keep; 0 is all

    private readonly Dictionary<string, (DateTime Written, BackupFile File)> _known = new(StringComparer.OrdinalIgnoreCase);

    public string Folder { get; } = folder;

    /// <summary>All there are, the newest first.</summary>
    public IReadOnlyList<BackupFile> All()
    {
        if (!Directory.Exists(Folder)) return [];
        var found = new List<BackupFile>();
        lock (_known)
            foreach (var file in new DirectoryInfo(Folder).EnumerateDirectories().SelectMany(d => d.EnumerateFiles("*.zip")))
            {
                if (!_known.TryGetValue(file.FullName, out var known) || known.Written != file.LastWriteTimeUtc || known.File.Size != file.Length)
                {
                    if (Read(file.FullName) is not { } info) continue;
                    _known[file.FullName] = known = (file.LastWriteTimeUtc, new BackupFile(file.FullName, file.Length, info));
                }
                found.Add(known.File);
            }
        return [.. found.OrderByDescending(f => f.Info.Made)];
    }

    /// <summary>What a backup is of; null if it isn't one.</summary>
    public static BackupInfo? Read(string file)
    {
        try
        {
            using var zip = ZipFile.OpenRead(file);
            if (zip.GetEntry(About) is not { Length: < 100_000 } entry) return null;
            using var stream = entry.Open();
            return JsonSerializer.Deserialize<BackupInfo>(stream) is { Server: not null, ServerId: not null } info ? info with { Universe = Worlds.IsUniverse(info.Universe) ? info.Universe : Worlds.Original, Version = info.Version ?? "" } : null;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether it is time for an automatic one. They are only made while the server runs: nothing changes otherwise.</summary>
    /// <param name="last">The newest one there is of what should be in it.</param>
    public static bool IsDue(int minutes, DateTime? last, DateTime? started, DateTime now) =>
        minutes > 0 && started is { } from && now - from >= TimeSpan.FromMinutes(2) && (last is not { } then || now - then >= TimeSpan.FromMinutes(minutes) || then > now);

    /// <summary>Whether there is anything of this server to back up.</summary>
    public static bool HasAnything(ServerLayout layout, bool worlds) => Settings(layout.ServerFolder).Any() || worlds && Worlds.All(layout).Count > 0;

    private static IEnumerable<FileInfo> Settings(string server) =>
        Directory.Exists(server) ? new DirectoryInfo(server).EnumerateFiles("*.json").Where(f => f.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase)) : [];

    /// <summary>Makes a backup. Nothing is left behind if it fails or is cancelled.</summary>
    /// <param name="live">The server runs: this is the .zip it made itself of the universe it has loaded, whose files change all the time.</param>
    /// <param name="skipped">Files of mods that a running server didn't let anybody read.</param>
    /// <exception cref="IOException"/><exception cref="UnauthorizedAccessException"/><exception cref="OperationCanceledException"/>
    public BackupFile Make(ServerLayout layout, BackupInfo info, string? live, bool running, out IReadOnlyList<string> skipped, CancellationToken ct)
    {
        if (info.Worlds && running && live == null) throw new InvalidOperationException("A running server makes the copy of its world itself.");
        var place = Directory.CreateDirectory(Path.Combine(Folder, info.ServerId)).FullName;
        var file = Path.Combine(place, $"{info.Made.ToLocalTime():yyyy-MM-dd HH-mm-ss}.zip");
        for (var i = 2; File.Exists(file); i++) file = Path.Combine(place, $"{info.Made.ToLocalTime():yyyy-MM-dd HH-mm-ss} ({i}).zip");
        var temporary = file + ".tmp";
        var left = new List<string>();
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                using (var about = zip.CreateEntry(About).Open()) JsonSerializer.Serialize(about, info);
                foreach (var one in Settings(layout.ServerFolder)) AddFile(one, "Server/" + one.Name, mayFail: false);
                AddFolder(new DirectoryInfo(Path.Combine(layout.ServerFolder, Mods)), "Server/mods/", mayFail: running);
                if (info.Worlds)
                {
                    if (live != null) AddZip(live, $"Server/{info.Universe.Replace('\\', '/')}/");
                    foreach (var universe in Worlds.All(layout).Select(w => w.Universe).Distinct().Where(u => live == null || u != info.Universe))
                        AddFolder(new DirectoryInfo(Worlds.UniverseFolder(layout, universe)), $"Server/{universe.Replace('\\', '/')}/", mayFail: false);
                }

                void AddFolder(DirectoryInfo from, string at, bool mayFail)
                {
                    if (!from.Exists) return;
                    foreach (var one in from.EnumerateFiles()) AddFile(one, at + one.Name, mayFail);
                    foreach (var inside in from.EnumerateDirectories())
                        if (inside.LinkTarget == null && !Worlds.LeftOut(inside.Name)) AddFolder(inside, $"{at}{inside.Name}/", mayFail);
                }

                void AddFile(FileInfo from, string at, bool mayFail)
                {
                    ct.ThrowIfCancellationRequested();
                    FileStream source;
                    try { source = new FileStream(from.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
                    catch (IOException) when (mayFail) { left.Add(from.Name); return; }
                    using (source) Write(source, at, from.LastWriteTime);
                }

                void AddZip(string from, string at)
                {
                    using var source = ZipFile.OpenRead(from);
                    foreach (var entry in source.Entries.Where(e => e.Name.Length > 0))
                    {
                        using var stream = entry.Open();
                        Write(stream, at + entry.FullName.Replace('\\', '/'), entry.LastWriteTime);
                    }
                }

                void Write(Stream source, string at, DateTimeOffset written)
                {
                    var entry = zip.CreateEntry(at, CompressionLevel.Fastest);
                    if (written.Year is >= 1980 and < 2100) entry.LastWriteTime = written;
                    using var target = entry.Open();
                    var buffer = new byte[1 << 17];
                    int n;
                    while ((n = source.Read(buffer)) > 0)
                    {
                        ct.ThrowIfCancellationRequested();
                        target.Write(buffer, 0, n);
                    }
                }
            }
            File.Move(temporary, file);
        }
        finally { File.Delete(temporary); }
        skipped = left;
        return new BackupFile(file, new FileInfo(file).Length, info);
    }

    /// <summary>
    /// Puts back what is in a backup, in place of what the stopped server has now. If it can't be done, everything is as it was.
    /// A backup without worlds leaves the worlds alone, and the one that is loaded.
    /// </summary>
    /// <exception cref="InvalidDataException">There is nothing of a server in it.</exception>
    public static void Restore(ServerLayout layout, BackupFile backup)
    {
        if (layout.IsInUse()) throw new IOException(T("The server is running. Stop it first."));
        var server = Directory.CreateDirectory(layout.ServerFolder).FullName;
        var (unpacked, replaced) = (Path.Combine(server, $".restoring-{Guid.NewGuid():N}"), Path.Combine(server, $".replaced-{Guid.NewGuid():N}"));
        try
        {
            ZipFile.ExtractToDirectory(backup.Path, unpacked); // refuses files that would go elsewhere
            var from = Path.Combine(unpacked, "Server");
            string[] folders = backup.Info.Worlds ? [Mods, .. Worlds.Folders] : [Mods];
            var coming = Belonging(from, folders).ToList();
            if (coming.Count == 0) throw new InvalidDataException(T("There is nothing of a server in it."));
            if (!backup.Info.Worlds) KeepLoadedWorld(Path.Combine(server, "config.json"), Path.Combine(from, "config.json"));

            Directory.CreateDirectory(replaced);
            var moved = new List<(string From, string To)>();
            void Move(string one, string to)
            {
                if (Directory.Exists(one)) Directory.Move(one, to); else File.Move(one, to);
                moved.Add((one, to));
            }
            try
            {
                foreach (var name in Belonging(server, folders).ToList()) Move(Path.Combine(server, name), Path.Combine(replaced, name));
                foreach (var name in coming) Move(Path.Combine(from, name), Path.Combine(server, name));
            }
            catch
            {
                foreach (var (was, at) in Enumerable.Reverse(moved)) if (Directory.Exists(at)) Directory.Move(at, was); else File.Move(at, was);
                throw;
            }
        }
        finally
        {
            foreach (var temporary in new[] { unpacked, replaced })
                try { if (Directory.Exists(temporary)) ServerDeletion.DeleteTree(new DirectoryInfo(temporary)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Failed("tidying up after restoring a backup", ex); }
        }
    }

    private static IEnumerable<string> Belonging(string server, string[] folders) =>
        [.. Settings(server).Select(f => f.Name), .. folders.Where(f => Directory.Exists(Path.Combine(server, f)))];

    /// <summary>The server makes a new world if its settings name one that isn't there.</summary>
    private static void KeepLoadedWorld(string now, string coming)
    {
        if (!File.Exists(now) || !File.Exists(coming)) return;
        try
        {
            if (ConfigFile.ValueAt(ConfigFile.Read(now), ["Defaults", "World"]) is not JsonValue world) return;
            var edits = new ConfigEdits();
            edits.Set(["Defaults", "World"], world.DeepClone());
            ConfigFile.Write(coming, edits);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException) { throw new InvalidDataException(ex.Message, ex); }
    }

    /// <summary>Deletes the oldest automatic backups of a server. Those the user made stay.</summary>
    /// <param name="keep">How many stay; 0 is all.</param>
    public void Prune(string serverId, int keep)
    {
        if (keep <= 0) return;
        foreach (var old in All().Where(b => b.Info.ServerId == serverId && b.Info.Reason == BackupReason.Automatic).Skip(keep)) File.Delete(old.Path);
    }
}
