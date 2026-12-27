using System.IO.Compression;

namespace HytaleManager;

/// <summary>Puts a downloaded server in place: a new one, or a newer version over one that is there.</summary>
public static class ServerPackage
{
    /// <summary>What an update never replaces, and may still change for good once the new version has run.</summary>
    private static readonly string[] Settings = ["config.json", "permissions.json", "bans.json", "whitelist.json"];

    public static bool IsValid(string package)
    {
        try
        {
            using var zip = ZipFile.OpenRead(package);
            return zip.GetEntry($"Server/{ServerLayout.JarName}") != null && zip.GetEntry("Assets.zip") != null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The version of the server in a package. The name of the package has another number.</summary>
    public static ServerVersion? VersionOf(string package)
    {
        try
        {
            using var zip = ZipFile.OpenRead(package);
            if (zip.GetEntry($"Server/{ServerLayout.JarName}") is not { } jar) return null;
            using var copy = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose); // a .zip in a .zip can't be read from the end
            using (var packed = jar.Open()) packed.CopyTo(copy);
            copy.Position = 0;
            return ServerVersion.OfJar(copy);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Installs the package. An update first copies worlds and settings to updater\backup and moves the old version there.
    /// Everything is unpacked before the first file is replaced, and an update that is interrupted after that is finished
    /// when the server is started.
    /// </summary>
    public static Task InstallAsync(string package, ServerLayout layout, IProgress<InstallProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Install(package, layout, progress, ct), CancellationToken.None); // all of it aside: also looking for space and old files takes a while on a slow drive

    private static void Install(string package, ServerLayout layout, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        if (layout.IsInUse()) throw new IOException(T("The server is running. Stop it first."));
        var updater = Path.Combine(layout.Root, "updater");
        Directory.CreateDirectory(updater);
        CheckSpace(package, layout);

        var unpacked = Path.Combine(updater, "unpacking");
        try
        {
            progress?.Report(new(T("Unpacking the server...")));
            Delete(unpacked);
            Unpack(package, unpacked, progress, ct);

            if (File.Exists(layout.Jar))
            {
                progress?.Report(new(T("Backing up the worlds and the old version...")));
                BackUp(layout, ct);
            }
            progress?.Report(new(T("Putting the files in place...")));
            Delete(layout.Staging);
            Directory.Move(unpacked, layout.Staging);
        }
        catch
        {
            try
            {
                Delete(unpacked);
                // A new server that didn't work out leaves no folders, so that its name can be used again.
                foreach (var folder in new[] { updater, layout.Root }) if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
        KeepOldVersion(layout);
        StagedUpdate.Apply(layout);
    }

    private static void Unpack(string package, string folder, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        using var zip = ZipFile.OpenRead(package);
        var root = Path.GetFullPath(folder) + Path.DirectorySeparatorChar;
        var (total, done, told, buffer) = (Math.Max(1, zip.Entries.Sum(e => e.Length)), 0L, 0, new byte[1 << 18]);
        foreach (var entry in zip.Entries)
        {
            var file = Path.GetFullPath(Path.Combine(root, entry.FullName));
            if (!file.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException(T("The package has files that would go elsewhere."));
            if (entry.Name.Length == 0) { Directory.CreateDirectory(file); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            using (var source = entry.Open())
            using (var target = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                int n;
                while ((n = source.Read(buffer)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    target.Write(buffer, 0, n);
                    done += n;
                    if ((int)(100 * done / total) is var percent && percent != told) progress?.Report(new(T("Unpacking the server..."), told = percent));
                }
            }
            File.SetLastWriteTime(file, entry.LastWriteTime.DateTime);
        }
    }

    private static IEnumerable<DirectoryInfo> WorldFolders(ServerLayout layout) =>
        new[] { "universe", "universes" }.Select(name => new DirectoryInfo(Path.Combine(layout.ServerFolder, name))).Where(folder => folder.Exists);

    /// <summary>Copies worlds and settings; the earlier backup goes only when the new one is complete.</summary>
    private static void BackUp(ServerLayout layout, CancellationToken ct)
    {
        var fresh = layout.UpdateBackup + ".new";
        Delete(fresh);
        var server = Path.Combine(fresh, "Server");
        Directory.CreateDirectory(server);
        foreach (var name in Settings)
            if (File.Exists(Path.Combine(layout.ServerFolder, name))) File.Copy(Path.Combine(layout.ServerFolder, name), Path.Combine(server, name));
        foreach (var worlds in WorldFolders(layout)) Copy(worlds, Path.Combine(server, worlds.Name), ct);
        Delete(layout.UpdateBackup);
        Directory.Move(fresh, layout.UpdateBackup);
    }

    /// <summary>Moves the old version to the backup: at once and without more space, as it is on the same drive.</summary>
    private static void KeepOldVersion(ServerLayout layout)
    {
        if (!File.Exists(layout.Jar)) return;
        var server = Path.Combine(layout.UpdateBackup, "Server");
        Directory.CreateDirectory(server);
        if (File.Exists(layout.Assets)) File.Move(layout.Assets, Path.Combine(layout.UpdateBackup, "Assets.zip"), overwrite: true);
        if (File.Exists(layout.Aot)) File.Move(layout.Aot, Path.Combine(server, ServerLayout.AotName), overwrite: true);
        File.Move(layout.Jar, Path.Combine(server, ServerLayout.JarName), overwrite: true);
    }

    private static void Copy(DirectoryInfo from, string to, CancellationToken ct)
    {
        Directory.CreateDirectory(to);
        foreach (var file in from.EnumerateFiles())
        {
            ct.ThrowIfCancellationRequested();
            file.CopyTo(Path.Combine(to, file.Name));
        }
        foreach (var folder in from.EnumerateDirectories())
            if (folder.LinkTarget == null) Copy(folder, Path.Combine(to, folder.Name), ct);
    }

    private static void CheckSpace(string package, ServerLayout layout)
    {
        long needed = 500_000_000; // so the worlds can still grow
        using (var zip = ZipFile.OpenRead(package)) needed += zip.Entries.Sum(e => e.Length);
        foreach (var worlds in WorldFolders(layout)) needed += worlds.EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        if (Path.GetPathRoot(layout.Root) is not { Length: > 0 } root || root.StartsWith(@"\\")) return; // a network folder doesn't say
        var free = new DriveInfo(root).AvailableFreeSpace;
        if (free < needed) throw new IOException(T($"There is not enough space on drive {root}: {needed / 1e9:0.0} GB is needed and {free / 1e9:0.0} GB is free."));
    }

    private static void Delete(string folder)
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }
}
