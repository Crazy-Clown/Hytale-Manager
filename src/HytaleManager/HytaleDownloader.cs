using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace HytaleManager;

/// <summary>What is being done, and how much of it, in percent, if that is known.</summary>
public readonly record struct InstallProgress(string Text, double? Percent = null);

/// <summary>
/// Downloads the server's files with Hytale's own downloader, which signs in with the user's Hytale account. The files are
/// kept, so another server of the same version doesn't have to download them again.
/// </summary>
public sealed partial class HytaleDownloader(HttpClient http, string toolFolder, string packageFolder)
{
    private const string ToolAddress = "https://downloader.hytale.com/hytale-downloader.zip";
    private const string ToolInZip = "hytale-downloader-windows-amd64.exe";
    private static readonly TimeSpan ToolMaxAge = TimeSpan.FromDays(14);

    private string Tool => Path.Combine(toolFolder, "hytale-downloader.exe");

    /// <summary>The downloader's sign-in. It is as good as a password, so it stays in the manager's own folder.</summary>
    private string Credentials => Path.Combine(toolFolder, "credentials.json");

    public event Action<LoginPrompt>? LoginPrompted;

    /// <summary>The sign-in went through, or the downloader has ended: a prompt that is still shown can go.</summary>
    public event Action? LoginDone;

    /// <summary>The package of the channel's newest server: from an earlier download if it is still the newest.</summary>
    public async Task<string> GetPackageAsync(string patchline, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        progress?.Report(new(T("Getting Hytale's downloader...")));
        await UpdateToolAsync(ct).ConfigureAwait(false);

        progress?.Report(new(T("Asking Hytale for the newest version...")));
        var newest = await RunSignedInAsync(["-print-version", "-patchline", patchline], null, ct).ConfigureAwait(false);
        Directory.CreateDirectory(packageFolder);
        if (newest.LastOrDefault(IsVersion)?.Trim() is { } version && PackagePath(patchline, version) is var kept && ServerPackage.IsValid(kept))
            return kept;

        var partial = Path.Combine(packageFolder, $"{patchline}.partial.zip");
        try
        {
            File.Delete(partial);
            await RunSignedInAsync(["-download-path", partial, "-patchline", patchline], line =>
            {
                if (Percentage().Match(line) is { Success: true } m)
                    progress?.Report(new(T("Downloading the server..."), double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture)));
            }, ct).ConfigureAwait(false);
            if (!ServerPackage.IsValid(partial)) throw new InvalidDataException(T("What Hytale's downloader downloaded is not a complete server."));

            var package = PackagePath(patchline, newest.LastOrDefault(IsVersion)?.Trim() ?? "unknown");
            File.Move(partial, package, overwrite: true);
            foreach (var old in Directory.GetFiles(packageFolder, $"{patchline}_*.zip"))
                if (!old.Equals(package, StringComparison.OrdinalIgnoreCase)) TryDelete(old); // over 1 GB each
            return package;
        }
        finally { TryDelete(partial); }
    }

    private string PackagePath(string patchline, string version) => Path.Combine(packageFolder, $"{patchline}_{version}.zip");

    /// <summary>Gets the downloader if it isn't there, and now and then a newer one.</summary>
    private async Task UpdateToolAsync(CancellationToken ct)
    {
        if (File.Exists(Tool) && DateTime.UtcNow - File.GetLastWriteTimeUtc(Tool) < ToolMaxAge) return;
        try
        {
            Directory.CreateDirectory(toolFolder);
            using var zip = new ZipArchive(new MemoryStream(await http.GetByteArrayAsync(ToolAddress, ct).ConfigureAwait(false)));
            var entry = zip.GetEntry(ToolInZip) ?? throw new InvalidDataException(T("Hytale's downloader for Windows was not in its download."));
            var fresh = Tool + ".new";
            entry.ExtractToFile(fresh, overwrite: true);
            File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow);
            File.Move(fresh, Tool, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException && File.Exists(Tool)) { } // the one that is there will do
    }

    /// <summary>Runs the downloader; if its saved sign-in is no longer accepted, once more with a new one.</summary>
    private async Task<IReadOnlyList<string>> RunSignedInAsync(string[] arguments, Action<string>? onLine, CancellationToken ct)
    {
        var (code, lines) = await RunAsync(arguments, onLine, ct).ConfigureAwait(false);
        if (code != 0 && File.Exists(Credentials) && lines.Any(l => SignInRefused().IsMatch(l)))
        {
            File.Delete(Credentials);
            (code, lines) = await RunAsync(arguments, onLine, ct).ConfigureAwait(false);
        }
        if (code == 0) return lines;
        // How WatchGuard firewalls word it; Hytale's own refusals say nothing about headers.
        if (lines.LastOrDefault(l => FirewallRefused().IsMatch(l)) is { } refusal)
            throw new IOException(T($"A firewall or web filter on your network blocked the download. Your Hytale sign-in is fine.\n\nAsk whoever manages the firewall to allow this PC to download the Hytale server (a large .zip file), then try again.\n\nWhat it said: {refusal.Trim()}"));
        var said = string.Join(Environment.NewLine, lines.Where(l => l.Trim().Length > 0).TakeLast(3));
        throw new IOException(T($"Hytale's downloader failed (exit code {code}). {said}"));
    }

    private async Task<(int Code, IReadOnlyList<string> Lines)> RunAsync(string[] arguments, Action<string>? onLine, CancellationToken ct)
    {
        var info = new ProcessStartInfo(Tool)
        {
            WorkingDirectory = toolFolder,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var argument in (string[])[.. arguments, "-credentials-path", Credentials, "-skip-update-check"]) info.ArgumentList.Add(argument);

        var lines = new List<string>();
        var login = new LoginPromptReader();
        using var process = new Process { StartInfo = info };
        void Read(string? line)
        {
            if (line == null) return;
            LoginPrompt? prompt;
            lock (lines)
            {
                lines.Add(line);
                prompt = login.Read(line);
            }
            if (prompt != null) LoginPrompted?.Invoke(prompt);
            else if (Percentage().IsMatch(line)) LoginDone?.Invoke();
            onLine?.Invoke(line);
        }
        process.OutputDataReceived += (_, e) => Read(e.Data);
        process.ErrorDataReceived += (_, e) => Read(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { } // just ended
            await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
        finally { LoginDone?.Invoke(); }
        return (process.ExitCode, lines);
    }

    private static bool IsVersion(string line) => VersionLine().IsMatch(line.Trim());

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%")]
    private static partial Regex Percentage();

    [GeneratedRegex(@"^\d+\.[\w.+-]+$")]
    private static partial Regex VersionLine();

    [GeneratedRegex("403 Forbidden: header '[^']+' (value )?denied", RegexOptions.IgnoreCase)]
    private static partial Regex FirewallRefused();

    [GeneratedRegex(@"invalid_grant|refresh token|\b401 Unauthorized|status:? 401", RegexOptions.IgnoreCase)]
    private static partial Regex SignInRefused();
}
