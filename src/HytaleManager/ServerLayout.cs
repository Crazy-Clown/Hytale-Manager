namespace HytaleManager;

/// <summary>
/// Where a server's files are. Hytale's own updater needs exactly this layout:
/// Assets.zip, jvm.options and updater\ in the main folder, and the server itself in Server\, which it is started from.
/// </summary>
public sealed record ServerLayout(string Root)
{
    public const string JarName = "HytaleServer.jar";
    public const string AotName = "HytaleServer.aot";

    public string ServerFolder => Path.Combine(Root, "Server");
    public string Jar => Path.Combine(ServerFolder, JarName);
    public string Aot => Path.Combine(ServerFolder, AotName);
    public string Assets => Path.Combine(Root, "Assets.zip");
    public string JvmOptions => Path.Combine(Root, "jvm.options");
    public string Staging => Path.Combine(Root, "updater", "staging");
    public string UpdateBackup => Path.Combine(Root, "updater", "backup");

    /// <summary>The server in this folder; its Server folder may be chosen as well.</summary>
    public static ServerLayout At(string folder)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        var isServerFolder = Path.GetFileName(folder).Equals("Server", StringComparison.OrdinalIgnoreCase)
            && !File.Exists(Path.Combine(folder, "Server", JarName));
        return new ServerLayout(isServerFolder && Path.GetDirectoryName(folder) is { } parent ? parent : folder);
    }

    /// <summary>Why the server can't be started from here, or null if it can.</summary>
    public string? Problem()
    {
        // An update that was interrupted may have left a file in its staging folder: starting finishes it.
        var staged = StagedUpdate.IsReady(this);
        if (!File.Exists(Jar) && !staged) return T($"There is no Server\\{JarName} in this folder: {Root}");
        if (!File.Exists(Assets) && !(staged && File.Exists(Path.Combine(Staging, "Assets.zip"))))
            return T($"Assets.zip is missing. It belongs here: {Root}");
        return null;
    }

    /// <summary>Held while Hytale Manager itself has a server's .jar open, so that doesn't look like a server that runs.</summary>
    internal static readonly Lock JarTurn = new();

    /// <summary>
    /// Whether a server is running from this folder, whoever started it. Every server is a java.exe, so the process name
    /// says nothing; but Java keeps the server's .jar open, and then nobody else can open it alone.
    /// </summary>
    public bool IsInUse()
    {
        if (!File.Exists(Jar)) return false;
        try
        {
            using var turn = JarTurn.EnterScope();
            using var file = new FileStream(Jar, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 32 or 33) { return true; } // sharing or lock violation
    }
}
