using System.Runtime.InteropServices;

namespace HytaleManager;

/// <summary>
/// What Hytale Manager itself does and what goes wrong in it, for troubleshooting: a file for each day in Data\logs\Hytale-Manager.
/// Does nothing until it is opened, so that tests write nothing. Never put sign-ins, codes or keys in it.
/// </summary>
public static class AppLog
{
    public const string FolderName = "Hytale-Manager";

    private static ActivityLog? _log;

    public static string? Folder => _log?.Directory;

    public static void Open(string logs, int daysToKeep)
    {
        _log?.Dispose();
        _log = new ActivityLog(Path.Combine(logs, FolderName)) { DaysToKeep = daysToKeep };
        Write($"──────── Hytale Manager {AppUpdate.Current} started ────────");
        Write($"{Environment.ProcessPath}, process {Environment.ProcessId}, {RuntimeInformation.OSDescription}, {RuntimeInformation.FrameworkDescription}");
    }

    public static void Write(string text) => _log?.Write($"[{DateTime.Now:HH:mm:ss}] {text.ReplaceLineEndings(" ")}");

    /// <summary>Something that didn't work, for a reason that is known: the message says enough.</summary>
    public static void Failed(string what, Exception ex) => Write($"Failed: {what}. {ex.GetType().Name}: {ex.Message}{(ex.InnerException is { } inner ? $" ({inner.GetType().Name}: {inner.Message})" : "")}");

    /// <summary>A mistake in the app: with where it happened.</summary>
    public static void Crash(string where, Exception ex)
    {
        Write($"Error, not expected ({where}):");
        _log?.Write(ex.ToString());
    }

    public static void Keep(int days)
    {
        if (_log is not { } log) return;
        log.DaysToKeep = days;
        log.Prune();
    }

    public static int FilesOlderThan(int days) => _log?.OlderThan(days).Count ?? 0;
    public static void DeleteDay(LogDay day) => _log?.WhileClosed(() => File.Delete(day.Path));

    internal static void Close()
    {
        _log?.Dispose();
        _log = null;
    }
}
