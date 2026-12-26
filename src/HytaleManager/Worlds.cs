using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HytaleManager;

/// <summary>
/// A world of a server. The server runs one universe at a time: a folder with worlds, and the players and progress they share.
/// Hytale Manager gives every world a universe of its own, so that worlds can be switched and each keeps its own players.
/// </summary>
/// <param name="Universe">Its universe, from the Server folder: universe, or one in universes.</param>
/// <param name="Name">The name of its folder, which commands call it by.</param>
public sealed record GameWorld(string Universe, string Name);

/// <param name="LastPlayed">Null if the server hasn't made its land yet.</param>
public sealed record WorldFacts(string Title, string? Seed, DateTime? LastPlayed);

/// <summary>The worlds in a server's folder. What changes them expects that no server runs them.</summary>
public static class Worlds
{
    /// <summary>The universe a server uses by itself.</summary>
    public const string Original = "universe";
    private const string Own = "universes";

    /// <summary>What a universe has besides worlds that a copy doesn't need.</summary>
    private static readonly string[] NotCopied = ["worlds", "worlds-deleted", "recovery-tmp"];

    /// <summary>The folders in the Server folder with all worlds.</summary>
    internal static readonly string[] Folders = [Original, Own];

    /// <summary>What a backup doesn't need.</summary>
    internal static bool LeftOut(string folder) => folder is "worlds-deleted" or "recovery-tmp";

    /// <summary>Whether this names a universe in the Server folder, and nothing outside it.</summary>
    public static bool IsUniverse(string? name) => name == Original || name?.Split('\\') is [Own, { Length: > 0 } own] && own[0] != '.' && own.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    public static string UniverseFolder(ServerLayout layout, string universe) => Path.Combine(layout.ServerFolder, universe);
    public static string FolderOf(ServerLayout layout, GameWorld world) => Path.Combine(UniverseFolder(layout, world.Universe), "worlds", world.Name);
    public static string ConfigOf(ServerLayout layout, GameWorld world) => Path.Combine(FolderOf(layout, world), "config.json");

    public static IReadOnlyList<GameWorld> All(ServerLayout layout)
    {
        var own = Path.Combine(layout.ServerFolder, Own);
        var universes = (Directory.Exists(own) ? Directory.GetDirectories(own) : []).Select(d => Path.Combine(Own, Path.GetFileName(d))).Where(IsUniverse).Order(StringComparer.OrdinalIgnoreCase);
        return [.. universes.Prepend(Original).SelectMany(u => In(layout, u))];
    }

    /// <summary>The worlds that run together in one universe.</summary>
    public static IReadOnlyList<GameWorld> In(ServerLayout layout, string universe) =>
        [.. WorldFolders(UniverseFolder(layout, universe)).Select(d => new GameWorld(universe, Path.GetFileName(d))).OrderBy(w => w.Name, StringComparer.OrdinalIgnoreCase)];

    private static IEnumerable<string> WorldFolders(string universe)
    {
        var worlds = Path.Combine(universe, "worlds");
        return Directory.Exists(worlds) ? Directory.GetDirectories(worlds).Where(IsWorld) : [];
    }

    /// <summary>Not the short-lived worlds the game makes for places such as dungeons.</summary>
    private static bool IsWorld(string folder)
    {
        var file = Path.Combine(folder, "config.json");
        if (!File.Exists(file)) return false;
        try { return ConfigFile.Read(file) is var config && !True(config["DeleteOnRemove"]) && !True(config["DeleteOnUniverseStart"]); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return true; }

        static bool True(JsonNode? value) => value is JsonValue v && v.TryGetValue(out bool yes) && yes;
    }

    public static WorldFacts Facts(ServerLayout layout, GameWorld world)
    {
        JsonObject config;
        try { config = ConfigFile.Read(ConfigOf(layout, world)); }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { config = []; }
        var title = TitleIn(config) ?? (world.Universe != Original && world.Name == "default" ? Path.GetFileName(world.Universe) : world.Name);
        return new WorldFacts(title, config["Seed"]?.ToJsonString(), Directory.Exists(Path.Combine(FolderOf(layout, world), "db")) ? File.GetLastWriteTime(ConfigOf(layout, world)) : null);
    }

    private static string? TitleIn(JsonObject config) => config["DisplayName"] is JsonValue v && v.TryGetValue(out string? name) && !string.IsNullOrWhiteSpace(name) ? name : null;

    /// <summary>Makes a world with a universe of its own. Its land is made when the server starts with it, and the server fills in everything else.</summary>
    public static GameWorld Create(ServerLayout layout, WorldPlan plan)
    {
        var plain = Plain(plan.Name);
        var world = new GameWorld(FreeUniverse(layout, plain), plain);
        ConfigFile.Write(ConfigOf(layout, world), plan.ToConfig());
        return world;
    }

    /// <summary>
    /// Names the first world of a server that has never run after the server: Hytale would call it "default". Does nothing for a
    /// server that has settings or worlds, as another name there would mean another, empty world.
    /// </summary>
    public static bool NameFirst(ServerLayout layout, string name) =>
        CreateFirst(layout, new WorldPlan(name), world => new JsonObject { ["Defaults"] = new JsonObject { ["World"] = world } });

    /// <summary>Makes the first world and the settings of a server that has never run. False, and nothing, if it has any already.</summary>
    /// <param name="settingsFor">The server's settings, for the folder name of the world. The server adds the rest.</param>
    public static bool CreateFirst(ServerLayout layout, WorldPlan plan, Func<string, JsonObject> settingsFor)
    {
        var settings = Path.Combine(layout.ServerFolder, "config.json");
        if (File.Exists(settings) || File.Exists(settings + ".bak") || All(layout).Count > 0) return false;
        var world = new GameWorld(Original, Plain(plan.Name));
        ConfigFile.Write(ConfigOf(layout, world), plan.ToConfig());
        ConfigFile.Write(settings, settingsFor(world.Name));
        return true;
    }

    /// <summary>A name that is safe for a folder, and in commands.</summary>
    private static string Plain(string name)
    {
        var plain = string.Join("_", string.Concat(name.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : ' ')).Split(' ', StringSplitOptions.RemoveEmptyEntries));
        // Windows gives names like con and com1 to devices.
        if (plain.Length == 0 || Path.GetFullPath(Path.Combine(@"C:\", plain)) != Path.Combine(@"C:\", plain) || plain is "con" or "prn" or "aux" or "nul") plain = "world";
        return plain.Length > 40 ? plain[..40] : plain;
    }

    private static string FreeUniverse(ServerLayout layout, string plain)
    {
        var universe = Path.Combine(Own, plain);
        for (var i = 2; Path.Exists(UniverseFolder(layout, universe)); i++) universe = Path.Combine(Own, $"{plain}_{i}");
        return universe;
    }

    /// <summary>
    /// Gives a world that shares its universe one of its own, so it can run alone. Players and progress are copied to it, so
    /// nobody loses anything in either.
    /// </summary>
    public static GameWorld Separate(ServerLayout layout, GameWorld world)
    {
        if (In(layout, world.Universe).Count <= 1) return world;
        // The world itself is moved last, and at once: until then nothing has changed.
        Build(layout, Plain(world.Name), temporary =>
        {
            CopyShared(UniverseFolder(layout, world.Universe), temporary);
            Directory.CreateDirectory(Path.Combine(temporary, "worlds"));
        }, out var universe);
        var separate = new GameWorld(universe, world.Name);
        try { Directory.Move(FolderOf(layout, world), FolderOf(layout, separate)); }
        catch
        {
            ServerDeletion.DeleteTree(new DirectoryInfo(UniverseFolder(layout, universe)));
            throw;
        }
        return separate;
    }

    /// <summary>Copies a world with its players and progress.</summary>
    public static GameWorld Copy(ServerLayout layout, GameWorld world, string name) => Build(layout, Plain(name), temporary =>
    {
        CopyShared(UniverseFolder(layout, world.Universe), temporary);
        var target = Path.Combine(temporary, "worlds", world.Name); // the same name inside: what is saved of players calls it by that
        CopyTree(new DirectoryInfo(FolderOf(layout, world)), target);
        SetName(target, name);
    }, out _)[0];

    private static void SetName(string folder, string name)
    {
        var edits = new ConfigEdits();
        edits.Set(["DisplayName"], name);
        ConfigFile.Write(Path.Combine(folder, "config.json"), edits);
    }

    /// <summary>Makes a universe aside, and puts it on the list when it is complete.</summary>
    private static IReadOnlyList<GameWorld> Build(ServerLayout layout, string plain, Action<string> fill, out string universe)
    {
        var temporary = UniverseFolder(layout, Path.Combine(Own, $".{Guid.NewGuid():N}"));
        Directory.CreateDirectory(temporary);
        try
        {
            fill(temporary);
            universe = FreeUniverse(layout, plain);
            Directory.Move(temporary, UniverseFolder(layout, universe));
            return In(layout, universe);
        }
        catch
        {
            try { if (Directory.Exists(temporary)) ServerDeletion.DeleteTree(new DirectoryInfo(temporary)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    private static void CopyShared(string universe, string target)
    {
        if (!Directory.Exists(universe)) return;
        foreach (var entry in new DirectoryInfo(universe).EnumerateFileSystemInfos())
        {
            if (NotCopied.Contains(entry.Name, StringComparer.OrdinalIgnoreCase)) continue;
            if (entry is DirectoryInfo folder) CopyTree(folder, Path.Combine(target, folder.Name));
            else ((FileInfo)entry).CopyTo(Path.Combine(target, entry.Name));
        }
    }

    private static void CopyTree(DirectoryInfo from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles()) file.CopyTo(Path.Combine(to, file.Name));
        foreach (var folder in from.EnumerateDirectories())
            if (folder.LinkTarget == null) CopyTree(folder, Path.Combine(to, folder.Name));
    }

    /// <summary>Puts a world with its players and progress in a .zip, laid out as a universe.</summary>
    public static void Export(ServerLayout layout, GameWorld world, string file)
    {
        var temporary = file + ".tmp";
        try
        {
            using (var zip = ZipFile.Open(temporary, ZipArchiveMode.Create))
            {
                var universe = new DirectoryInfo(UniverseFolder(layout, world.Universe));
                foreach (var entry in universe.EnumerateFileSystemInfos().Where(e => !NotCopied.Contains(e.Name, StringComparer.OrdinalIgnoreCase)))
                    if (entry is DirectoryInfo folder) Add(folder, folder.Name + "/"); else zip.CreateEntryFromFile(entry.FullName, entry.Name);
                Add(new DirectoryInfo(FolderOf(layout, world)), $"worlds/{world.Name}/");

                void Add(DirectoryInfo from, string at)
                {
                    foreach (var one in from.EnumerateFiles()) zip.CreateEntryFromFile(one.FullName, at + one.Name);
                    foreach (var folder in from.EnumerateDirectories()) if (folder.LinkTarget == null) Add(folder, $"{at}{folder.Name}/");
                }
            }
            File.Move(temporary, file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    /// <summary>Takes in the worlds of a .zip or a folder: a universe with its players, or only the folder of a world. What it came from stays as it is.</summary>
    /// <exception cref="InvalidDataException">There is no Hytale world in it.</exception>
    public static IReadOnlyList<GameWorld> Import(ServerLayout layout, string from)
    {
        var name = File.Exists(from) ? Path.GetFileNameWithoutExtension(from) : Path.GetFileName(Path.TrimEndingDirectorySeparator(from));
        var unpacked = Path.Combine(layout.ServerFolder, Own, $".unpacked-{Guid.NewGuid():N}");
        try
        {
            if (File.Exists(from)) ZipFile.ExtractToDirectory(from, unpacked); // refuses files that would go elsewhere
            var source = new DirectoryInfo(File.Exists(from) ? unpacked : from);
            var (place, alone) = Find(source, 6);
            var found = place ?? throw new InvalidDataException(T("There is no Hytale world in it."));
            return Build(layout, Plain(name), temporary =>
            {
                if (alone) CopyTree(found, Path.Combine(temporary, "worlds", found.FullName == source.FullName ? Plain(name) : found.Name));
                else
                {
                    CopyShared(found.FullName, temporary);
                    foreach (var world in WorldFolders(found.FullName)) CopyTree(new DirectoryInfo(world), Path.Combine(temporary, "worlds", Path.GetFileName(world)));
                }
                var worlds = WorldFolders(temporary).ToList();
                var taken = All(layout).Select(w => Facts(layout, w).Title).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var world in worlds)
                {
                    var had = TitleIn(ConfigFile.Read(Path.Combine(world, "config.json")));
                    var wanted = had ?? (worlds.Count == 1 ? name : Path.GetFileName(world));
                    var title = wanted;
                    for (var i = 2; !taken.Add(title); i++) title = $"{wanted} ({i})"; // or nobody could tell them apart
                    if (title != had) SetName(world, title);
                }
            }, out _);
        }
        finally { if (Directory.Exists(unpacked)) ServerDeletion.DeleteTree(new DirectoryInfo(unpacked)); }
    }

    /// <summary>The universe in this folder, or else a world by itself.</summary>
    private static (DirectoryInfo? Folder, bool Alone) Find(DirectoryInfo folder, int deep)
    {
        if (WorldFolders(folder.FullName).Any()) return (folder, false);
        if (File.Exists(Path.Combine(folder.FullName, "config.json")) && Directory.Exists(Path.Combine(folder.FullName, "db"))) return (folder, true);
        if (deep > 0)
            foreach (var inside in folder.EnumerateDirectories())
                if (inside.LinkTarget == null && Find(inside, deep - 1) is { Folder: not null } found) return found;
        return (null, false);
    }

    /// <summary>Deletes a world for good, with its players unless other worlds share them. If a program uses its files, nothing is deleted.</summary>
    public static void Delete(ServerLayout layout, GameWorld world)
    {
        var folder = In(layout, world.Universe).Count > 1 ? FolderOf(layout, world) : UniverseFolder(layout, world.Universe);
        var leaving = Path.Combine(Directory.CreateDirectory(Path.Combine(layout.ServerFolder, Own)).FullName, $".deleting-{Guid.NewGuid():N}");
        Directory.Move(folder, leaving); // doesn't work while a file in it is in use
        try { ServerDeletion.DeleteTree(new DirectoryInfo(leaving)); }
        catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }
    }
}
