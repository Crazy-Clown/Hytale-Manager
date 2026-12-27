using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace HytaleManager;

/// <summary>What is being done, and how much of it: in percent if that is known, else perhaps in words.</summary>
public readonly record struct InstallProgress(string Text, double? Percent = null, string Detail = "");

/// <summary>
/// Downloads the server's files with Hytale's own downloader, which signs in with the user's Hytale account. The files are
/// kept, so another server of the same version doesn't have to download them again.
/// </summary>
public sealed partial class HytaleDownloader(HttpClient http, string toolFolder, string packageFolder)
{
    private const string ToolAddress = "https://downloader.hytale.com/hytale-downloader.zip";
    private const string ToolInZip = "hytale-downloader-windows-amd64.exe";
    private static readonly TimeSpan ToolMaxAge = TimeSpan.FromDays(14);

    /// <summary>How long Hytale may take to answer, how long a download may stand still, and how long a sign-in may take, before it is given up.</summary>
    public TimeSpan AnswerLimit { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan StallLimit { get; init; } = TimeSpan.FromMinutes(5);
    public TimeSpan SignInLimit { get; init; } = TimeSpan.FromMinutes(20);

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
        await Task.Run(EndLeftOver, ct).ConfigureAwait(false);
        await UpdateToolAsync(ct).ConfigureAwait(false);

        progress?.Report(new(T("Asking Hytale for the newest version...")));
        var newest = await RunSignedInAsync(["-print-version", "-patchline", patchline], null, null, ct).ConfigureAwait(false);
        Directory.CreateDirectory(packageFolder);
        if (newest.LastOrDefault(IsVersion)?.Trim() is { } version && PackagePath(patchline, version) is var kept && ServerPackage.IsValid(kept))
            return kept;

        var partial = Path.Combine(packageFolder, $"{patchline}.partial.zip");
        try
        {
            File.Delete(partial);
            progress?.Report(new(T("Downloading the server...")));
            await RunSignedInAsync(["-download-path", partial, "-patchline", patchline], now => progress?.Report(new(T("Downloading the server..."), now.Percent, now.Detail)), partial, ct).ConfigureAwait(false);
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

    /// <summary>
    /// If Hytale Manager was ended while it downloaded, the downloader goes on by itself, with its file open. Only one Hytale Manager runs
    /// at a time, so one that is started from its folder is from before.
    /// </summary>
    private void EndLeftOver()
    {
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Tool)))
            using (process)
                try
                {
                    if (!string.Equals(process.MainModule?.FileName, Path.GetFullPath(Tool), StringComparison.OrdinalIgnoreCase)) continue;
                    AppLog.Write("Ending a downloader that was left from before.");
                    process.Kill(entireProcessTree: true);
                    process.WaitForExit(5000);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // just ended, or somebody else's
    }

    /// <summary>Gets the downloader if it isn't there, and now and then a newer one.</summary>
    private async Task UpdateToolAsync(CancellationToken ct)
    {
        if (File.Exists(Tool) && DateTime.UtcNow - File.GetLastWriteTimeUtc(Tool) < ToolMaxAge) return;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(AnswerLimit);
        try
        {
            Directory.CreateDirectory(toolFolder);
            using var zip = new ZipArchive(new MemoryStream(await http.GetByteArrayAsync(ToolAddress, limit.Token).ConfigureAwait(false)));
            var entry = zip.GetEntry(ToolInZip) ?? throw new InvalidDataException(T("Hytale's downloader for Windows was not in its download."));
            var fresh = Tool + ".new";
            entry.ExtractToFile(fresh, overwrite: true);
            File.SetLastWriteTimeUtc(fresh, DateTime.UtcNow);
            File.Move(fresh, Tool, overwrite: true);
        }
        catch (Exception ex) when (ex is HttpRequestException or InvalidDataException or IOException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            AppLog.Failed("getting Hytale's downloader", ex);
            if (File.Exists(Tool)) return; // the one that is there will do
            if (ex is OperationCanceledException) throw new IOException(T($"Hytale's downloader could not be downloaded within {TimeText(AnswerLimit)}. {CheckNetwork}"), ex);
            throw;
        }
    }

    /// <summary>Runs the downloader; if its saved sign-in is no longer accepted, once more with a new one.</summary>
    private async Task<IReadOnlyList<string>> RunSignedInAsync(string[] arguments, Action<(double? Percent, string Detail)>? onProgress, string? file, CancellationToken ct)
    {
        var (code, lines) = await RunAsync(arguments, onProgress, file, ct).ConfigureAwait(false);
        if (code != 0 && File.Exists(Credentials) && lines.Any(l => SignInRefused().IsMatch(l)))
        {
            File.Delete(Credentials);
            (code, lines) = await RunAsync(arguments, onProgress, file, ct).ConfigureAwait(false);
        }
        if (code == 0) return lines;
        // How WatchGuard firewalls word it; Hytale's own refusals say nothing about headers.
        if (lines.LastOrDefault(l => FirewallRefused().IsMatch(l)) is { } refusal)
            throw new IOException(T($"A firewall or web filter on your network blocked the download. Your Hytale sign-in is fine.\n\nAsk whoever manages the firewall to allow this PC to download the Hytale server (a large .zip file), then try again.\n\nWhat it said: {refusal.Trim()}"));
        var said = string.Join(Environment.NewLine, lines.Where(l => l.Trim().Length > 0).TakeLast(3));
        throw new IOException(T($"Hytale's downloader failed (exit code {code}). {said}"));
    }

    /// <param name="file">What it downloads to. Null if it is only asked something.</param>
    private async Task<(int Code, IReadOnlyList<string> Lines)> RunAsync(string[] arguments, Action<(double? Percent, string Detail)>? onProgress, string? file, CancellationToken ct)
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
        var (told, waiting, last, moved) = (-1, false, "", Environment.TickCount64); // the percentage; for a sign-in; what it said and when that was new
        void Read(string? line)
        {
            if (line == null) return;
            LoginPrompt? prompt = null;
            var (done, percent) = (false, (int?)null);
            lock (lines)
            {
                if (line != last) (last, moved) = (line, Environment.TickCount64);
                // It tells how far it is for every little piece, thousands of times a second. The window only has to hear of whole percents.
                if (Percentage().Match(line) is { Success: true } m)
                {
                    (done, waiting) = (waiting, false);
                    var now = (int)Math.Min(100, double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture));
                    if (now != told) percent = told = now;
                }
                else
                {
                    lines.Add(line);
                    prompt = login.Read(line);
                    waiting |= prompt != null;
                }
            }
            if (prompt != null) LoginPrompted?.Invoke(prompt);
            if (done) LoginDone?.Invoke();
            if (percent is { } p) onProgress?.Invoke((p, ""));
        }
        process.OutputDataReceived += (_, e) => Read(e.Data);
        process.ErrorDataReceived += (_, e) => Read(e.Data);
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var ended = process.WaitForExitAsync(CancellationToken.None);
        try
        {
            var size = 0L;
            while (await Task.WhenAny(ended, Task.Delay(500, ct)).ConfigureAwait(false) != ended)
            {
                ct.ThrowIfCancellationRequested();
                var grown = file != null && SizeOf(file) is var now && now != size ? size = now : (long?)null;
                TimeSpan still, most;
                bool unknown;
                lock (lines)
                {
                    if (grown != null) moved = Environment.TickCount64;
                    (still, most, unknown) = (TimeSpan.FromMilliseconds(Environment.TickCount64 - moved), waiting ? SignInLimit : file != null ? StallLimit : AnswerLimit, told < 0);
                }
                if (unknown && grown is > 0 and var bytes) onProgress?.Invoke((null, T($"{bytes / 1048576.0:0} MB")));
                if (still < most) continue;
                AppLog.Write($"Hytale's downloader did nothing for {still.TotalSeconds:0} s, so it was ended.");
                throw new IOException(waiting ? T("Nobody approved the sign-in in time. Try again, and approve the code on Hytale's page.")
                    : file != null ? T($"The download stood still for {TimeText(most)}, so it was stopped. {CheckNetwork}")
                    : T($"Hytale didn't answer within {TimeText(most)}. {CheckNetwork}"));
            }
            await ended.ConfigureAwait(false);
        }
        catch
        {
            try { process.Kill(entireProcessTree: true); } catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { } // just ended
            await Task.WhenAny(ended, Task.Delay(TimeSpan.FromSeconds(10), CancellationToken.None)).ConfigureAwait(false);
            throw;
        }
        finally { LoginDone?.Invoke(); }
        lock (lines) return (process.ExitCode, [.. lines]);
    }

    private static string CheckNetwork => T("Check the internet connection, and whether a firewall, proxy or virus scanner blocks hytale.com. Then try again.");

    private static string TimeText(TimeSpan time) => time.TotalMinutes >= 1 ? T($"{time.TotalMinutes:0} minutes") : T($"{time.TotalSeconds:0} seconds");

    /// <summary>What Windows tells of a folder is behind for a file that is still written, so the file itself is asked.</summary>
    private static long SizeOf(string file)
    {
        try
        {
            using var open = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return open.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    private static bool IsVersion(string line) => VersionLine().IsMatch(line.Trim());

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    [GeneratedRegex(@"(\d+(?:\.\d+)?)%\s*\(")] // not the %2F of an address in an error
    private static partial Regex Percentage();

    [GeneratedRegex(@"^\d+\.[\w.+-]+$")]
    private static partial Regex VersionLine();

    [GeneratedRegex("403 Forbidden: header '[^']+' (value )?denied", RegexOptions.IgnoreCase)]
    private static partial Regex FirewallRefused();

    [GeneratedRegex(@"invalid_grant|refresh token|\b401 Unauthorized|status:? 401", RegexOptions.IgnoreCase)]
    private static partial Regex SignInRefused();
}
