using System.ComponentModel;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace HytaleManager;

public sealed record JavaInstall(string Exe, int Major);

/// <summary>Finds a Java that can run the Hytale server, which needs version 25.</summary>
public static partial class JavaFinder
{
    public const int Needed = 25;
    public const string DownloadPage = "https://adoptium.net/temurin/releases/?version=25";

    private static readonly string[] Vendors = ["Eclipse Adoptium", "Java", "Microsoft", "Zulu", "Amazon Corretto", "BellSoft"];

    /// <summary>The best Java on this PC, or null if there is none that is new enough. May take a moment.</summary>
    public static JavaInstall? Find() => Best(Candidates().Select(Read).OfType<JavaInstall>());

    /// <summary>Exactly the version Hytale names if there is one, or else the newest.</summary>
    internal static JavaInstall? Best(IEnumerable<JavaInstall> found) => found
        .Where(j => j.Major >= Needed)
        .OrderByDescending(j => j.Major == Needed).ThenByDescending(j => j.Major)
        .FirstOrDefault();

    private static IEnumerable<string> Candidates()
    {
        var folders = new List<string>();
        if (Environment.GetEnvironmentVariable("JAVA_HOME") is { Length: > 0 } home) folders.Add(Path.Combine(home.Trim('"'), "bin"));
        folders.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(p => p.Trim().Trim('"')));
        foreach (var programs in new[]
                 {
                     Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                     Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"),
                 })
            foreach (var vendor in Vendors)
            {
                try { folders.AddRange(Directory.GetDirectories(Path.Combine(programs, vendor)).Select(d => Path.Combine(d, "bin"))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        return folders.Where(f => f.Length > 0).Select(f => Path.Combine(f, "java.exe")).Where(File.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>This java.exe and its version, or null if it isn't a Java that works.</summary>
    public static JavaInstall? Read(string exe)
    {
        if (!File.Exists(exe)) return null;
        // A Java folder has a file that says its version; only without it does Java have to be started to ask.
        try
        {
            var release = Path.Combine(Path.GetDirectoryName(exe)!, "..", "release");
            if (File.Exists(release) && Major(File.ReadAllText(release)) is { } major) return new JavaInstall(exe, major);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return Ask(exe) is { } asked ? new JavaInstall(exe, asked) : null;
    }

    private static int? Ask(string exe)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(exe, "-version")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true,
            })!;
            var text = process.StandardError.ReadToEndAsync();
            if (process.WaitForExit(10_000)) return Major(text.Result);
            process.Kill(entireProcessTree: true);
            return null;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or AggregateException) { return null; }
    }

    /// <summary>25 from JAVA_VERSION="25.0.1" or openjdk version "25.0.1"; 8 from "1.8.0_402".</summary>
    internal static int? Major(string text) =>
        VersionText().Match(text) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var major) ? major : null;

    [GeneratedRegex("""(?:JAVA_VERSION=|version )"(?:1\.)?(\d+)""")]
    private static partial Regex VersionText();
}
