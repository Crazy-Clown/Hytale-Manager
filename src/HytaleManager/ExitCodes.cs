namespace HytaleManager;

/// <summary>The server's exit codes, from ShutdownReason in HytaleServer.jar 0.8.3.</summary>
public static class ExitCodes
{
    public const int Normal = 0;
    public const int Update = 8;

    /// <summary>Somebody ended it on purpose, as with Ctrl+C.</summary>
    public const int Interrupted = 130;

    /// <summary>What went wrong, where starting the server again wouldn't help; null for anything else.</summary>
    public static string? Hopeless(int code) => code switch
    {
        2 => T("The server could not sign in to Hytale. Authorize it again."),
        5 => T("A plugin the server needs is missing."),
        6 => T("The server found invalid game files."),
        7 => T("The server's game files (Assets.zip) are missing or don't fit this version."),
        9 => T("A mod failed to load. The console above says which one."),
        10 => T("The server found a problem while checking its worlds."),
        11 => T("The server refuses to run inside the folder of the Hytale launcher. Move it to a folder of its own."),
        12 => T("The server could not convert its world storage to the new version."),
        _ => null,
    };
}
