namespace HytaleManager;

/// <summary>
/// Deletes the files of a server for good. Only what belongs to a Hytale server goes; anything else in the folder stays,
/// for a server that was on the PC already can be in a folder with other things.
/// </summary>
public static class ServerDeletion
{
    private static readonly string[] Folders = ["Server", "updater"];
    private static readonly string[] Files = ["Assets.zip", "jvm.options", "start.bat", "start.sh"];
    private const string Leaving = ".deleting";

    /// <summary>Why its files can't be deleted from here, or null.</summary>
    public static string? Problem(ServerLayout layout)
    {
        if (!File.Exists(layout.Jar) && !File.Exists(layout.Assets)) return T("There are no server files in its folder.");
        var own = WithEnd(AppContext.BaseDirectory);
        return Folders.Any(f => own.StartsWith(WithEnd(Path.Combine(layout.Root, f)), StringComparison.OrdinalIgnoreCase))
            ? T("Hytale Manager itself is inside the server's folder.") : null;
    }

    /// <summary>How many files the server's own backups are, which go too.</summary>
    public static int Backups(ServerLayout layout)
    {
        try
        {
            return new[] { LaunchOptions.Backups, LaunchOptions.WorldBackups, LaunchOptions.BackupDrop }.Select(name => new DirectoryInfo(Path.Combine(layout.ServerFolder, name)))
                .Where(folder => folder.Exists).Sum(folder => folder.EnumerateFiles("*", Inside).Count());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>Deletes the files. If a program has one of the server's folders in use, nothing is deleted.</summary>
    /// <returns>What stays in the folder, because it isn't the server's. Empty if the folder is gone too.</returns>
    /// <exception cref="IOException">It didn't work, or not completely.</exception>
    public static IReadOnlyList<string> Delete(ServerLayout layout)
    {
        if (Problem(layout) is { } problem) throw new IOException(problem);
        if (layout.IsInUse()) throw new IOException(T("The server is running. Stop it first."));

        // A folder with a file in use can't be renamed: so that is found out before anything is gone.
        var renamed = new List<(string From, string To)>();
        try
        {
            foreach (var name in Folders)
            {
                var from = Path.Combine(layout.Root, name);
                if (!Directory.Exists(from)) continue;
                var to = from + Leaving;
                for (var i = 2; Path.Exists(to); i++) to = $"{from}{Leaving}{i}";
                Directory.Move(from, to);
                renamed.Add((from, to));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var (from, to) in renamed) Directory.Move(to, from);
            throw new IOException(T($"Another program is using its files, so nothing was deleted. {ex.Message}"), ex);
        }

        try
        {
            foreach (var (_, folder) in renamed) DeleteTree(new DirectoryInfo(folder));
            foreach (var name in Files) File.Delete(Path.Combine(layout.Root, name));
        }
        catch (UnauthorizedAccessException ex) { throw new IOException(ex.Message, ex); }

        var left = Directory.EnumerateFileSystemEntries(layout.Root).Select(p => Path.GetFileName(p)).ToList();
        if (left.Count > 0) return left;
        try { Directory.Delete(layout.Root); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // open somewhere: an empty folder does no harm
        return [];
    }

    /// <summary>A link to a folder elsewhere is removed, and not what it points to.</summary>
    internal static void DeleteTree(DirectoryInfo folder)
    {
        if (!folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            foreach (var file in folder.EnumerateFiles())
            {
                if (file.IsReadOnly) file.IsReadOnly = false; // or Windows refuses
                file.Delete();
            }
            foreach (var inside in folder.EnumerateDirectories()) DeleteTree(inside);
        }
        folder.Delete();
    }

    private static readonly EnumerationOptions Inside = new() { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

    private static string WithEnd(string folder) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + Path.DirectorySeparatorChar;
}
