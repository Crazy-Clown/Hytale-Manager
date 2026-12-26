namespace HytaleManager;

/// <summary>
/// The server downloads its own updates to updater\staging and then exits with code 8. Whoever started it has to put the
/// files in place: start.bat does it for people who use that, and this does the same. Settings, worlds and mods stay.
/// </summary>
public static class StagedUpdate
{
    /// <summary>The server's exit code for "put the update in place and start me again".</summary>
    public const int ExitCode = ExitCodes.Update;

    private static string StagedJar(ServerLayout layout) => Path.Combine(layout.Staging, "Server", ServerLayout.JarName);

    public static bool IsReady(ServerLayout layout) => File.Exists(StagedJar(layout));

    /// <summary>
    /// Puts the update in place. The files are moved, not copied (Assets.zip is over 3 GB), and the .jar goes last: it is
    /// what marks an update as ready, so one that was interrupted is finished at the next start.
    /// </summary>
    public static void Apply(ServerLayout layout)
    {
        Directory.CreateDirectory(layout.ServerFolder);

        var licenses = Path.Combine(layout.Staging, "Server", "Licenses");
        if (Directory.Exists(licenses))
        {
            var target = Path.Combine(layout.ServerFolder, "Licenses");
            if (Directory.Exists(target)) Retry(() => Directory.Delete(target, recursive: true));
            Retry(() => Directory.Move(licenses, target));
        }
        foreach (var name in new[] { "Assets.zip", "start.bat", "start.sh" })
            Move(Path.Combine(layout.Staging, name), Path.Combine(layout.Root, name));
        // start.bat leaves this one out, but a cache made for the old .jar is of no use to the new one.
        Move(Path.Combine(layout.Staging, "Server", ServerLayout.AotName), layout.Aot);
        Move(StagedJar(layout), layout.Jar);

        // All is in place; what is left over does no harm.
        try { Directory.Delete(layout.Staging, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private static void Move(string from, string to)
    {
        if (File.Exists(from)) Retry(() => File.Move(from, to, overwrite: true));
    }

    /// <summary>A virus scanner may hold a file for a moment just after the server closed.</summary>
    private static void Retry(Action action)
    {
        for (var attempt = 1; ; attempt++)
        {
            try { action(); return; }
            catch (Exception ex) when (attempt < 6 && ex is (IOException or UnauthorizedAccessException)) { Thread.Sleep(500); }
        }
    }
}
