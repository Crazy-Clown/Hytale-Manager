namespace HytaleManager;

/// <summary>How a server is started.</summary>
public sealed record LaunchOptions(ServerLayout Layout, string JavaExe)
{
    public const int DefaultPort = 5520;

    /// <summary>The UDP port players connect to.</summary>
    public int Port { get; init; } = DefaultPort;

    /// <summary>The most memory Java may use for the server, in GB; 0 leaves it to jvm.options, or to Java.</summary>
    public int MemoryGb { get; init; }

    /// <summary>The universe it runs, from the Server folder.</summary>
    public string Universe { get; init; } = Worlds.Original;

    /// <summary>Where the server puts a backup it is asked for, until that is in one of Hytale Manager's.</summary>
    internal const string BackupDrop = "manager-backup";

    /// <summary>Where the server's own periodic backups went before Hytale Manager made them.</summary>
    internal const string Backups = "backups", WorldBackups = "world-backups";

    public bool RestartAfterCrash { get; init; } = true;

    /// <summary>The arguments for java.exe, started in the Server folder.</summary>
    public IReadOnlyList<string> Arguments()
    {
        var args = new List<string>();
        if (File.Exists(Layout.JvmOptions)) args.Add(@"@..\jvm.options");
        if (MemoryGb > 0) args.Add($"-Xmx{MemoryGb}G"); // after jvm.options: the last one counts
        // Without a console of its own, Java would use the code page of Windows, and lose most accents and symbols.
        args.AddRange(["-Dstdin.encoding=UTF-8", "-Dstdout.encoding=UTF-8", "-Dstderr.encoding=UTF-8"]);
        if (File.Exists(Layout.Aot)) args.Add($"-XX:AOTCache={ServerLayout.AotName}"); // starts faster
        args.AddRange(["-jar", ServerLayout.JarName, "--assets", @"..\Assets.zip", "--bind", Port.ToString()]);
        if (Universe != Worlds.Original) args.AddRange(["--universe", Universe]);
        args.AddRange(["--backup-dir", BackupDrop]); // without --backup it makes one only when it is told to
        return args;
    }
}
