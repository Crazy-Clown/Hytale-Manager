using System.Diagnostics;
using System.Text.Json;

namespace HytaleManager;

/// <param name="Version">As Adoptium writes it, e.g. 25.0.5.1+2.</param>
/// <param name="Sha256">In lower-case hex.</param>
public sealed record JavaRelease(string Version, Uri Installer, long Size, string Sha256);

/// <summary>
/// Gets the Java that Hytale's manual recommends, Eclipse Temurin from adoptium.net, and runs its own installer. That is signed by
/// the Eclipse Foundation, and Windows shows so when it asks for permission.
/// </summary>
public static class JavaInstaller
{
    private static readonly string Latest = $"https://api.adoptium.net/v3/assets/latest/{JavaFinder.Needed}/hotspot?architecture=x64&image_type=jdk&os=windows&vendor=eclipse";

    /// <exception cref="HttpRequestException"/><exception cref="InvalidDataException"/><exception cref="OperationCanceledException"/>
    public static async Task<JavaRelease> LatestAsync(HttpClient http, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        return Parse(await http.GetStringAsync(Latest, limit.Token));
    }

    internal static JavaRelease Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var release = document.RootElement[0];
            var installer = release.GetProperty("binary").GetProperty("installer");
            var link = new Uri(installer.GetProperty("link").GetString()!);
            var (size, sum) = (installer.GetProperty("size").GetInt64(), installer.GetProperty("checksum").GetString()!.ToLowerInvariant());
            var theirs = link is { Scheme: "https", Host: "github.com", IsDefaultPort: true } && link.AbsolutePath.StartsWith($"/adoptium/temurin{JavaFinder.Needed}-binaries/releases/download/", StringComparison.Ordinal)
                && link.AbsolutePath.EndsWith(".msi", StringComparison.Ordinal);
            if (!theirs || size is <= 0 or > 1_000_000_000 || sum.Length != 64 || !sum.All(char.IsAsciiHexDigitLower)) throw new InvalidDataException(T("Adoptium's answer isn't an installer that can be checked."));
            return new JavaRelease(release.GetProperty("release_name").GetString()!.Replace("jdk-", ""), link, size, sum);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException or NullReferenceException or IndexOutOfRangeException)
        {
            throw new InvalidDataException(T("Adoptium's answer wasn't understood."), ex);
        }
    }

    /// <summary>Downloads the installer, checks it and runs it. Null if Java is installed, else what went wrong; empty if the user cancelled it.</summary>
    /// <param name="installing">The download is done: from here on it can't be cancelled here.</param>
    public static async Task<string?> InstallAsync(HttpClient http, JavaRelease release, string folder, IProgress<InstallProgress> progress, Action installing, CancellationToken ct)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "java-installer.msi");
        using (var request = new HttpRequestMessage(HttpMethod.Get, release.Installer))
            await Download.ToFileAsync(http, request, release.Size, release.Sha256, file, T($"Downloading Java {JavaFinder.Needed}..."), progress, ct);
        try
        {
            ct.ThrowIfCancellationRequested();
            using var kept = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); // nothing can change it now that it is checked
            installing();
            var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
            foreach (var argument in new[] { "/i", file, "/passive", "/norestart" }) info.ArgumentList.Add(argument); // shows how far it is, and asks nothing
            using var process = Process.Start(info)!;
            await process.WaitForExitAsync(CancellationToken.None);
            return Meaning(process.ExitCode);
        }
        finally { try { File.Delete(file); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    internal static string? Meaning(int code) => code switch
    {
        0 or 3010 or 1641 => null, // the last two: after a restart of Windows everything is in place
        1602 => "",
        1618 => T("Another program is being installed on this PC. Wait until that is done, and try again."),
        1625 => T("The rules of this PC don't allow it. Ask who manages the PC."),
        _ => T($"The installer ended with code {code}."),
    };
}
