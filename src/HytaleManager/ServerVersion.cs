using System.IO.Compression;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace HytaleManager;

/// <summary>A version of the server, such as 0.8.3 or 0.9.0-pre.2.</summary>
public sealed partial record ServerVersion(string Text) : IComparable<ServerVersion>
{
    public const string Release = "release";
    public const string PreRelease = "pre-release";

    /// <summary>The version the .jar says it is, or null if it doesn't. The server updates itself too, so it isn't remembered anywhere else.</summary>
    public static ServerVersion? OfJar(string jar)
    {
        try
        {
            using var turn = ServerLayout.JarTurn.EnterScope();
            using var file = new FileStream(jar, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return OfJar(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    internal static ServerVersion? OfJar(Stream jar)
    {
        try
        {
            using var zip = new ZipArchive(jar, ZipArchiveMode.Read);
            if (zip.GetEntry("META-INF/MANIFEST.MF") is not { } entry) return null;
            using var reader = new StreamReader(entry.Open());
            return ManifestVersion().Match(reader.ReadToEnd()) is { Success: true } m ? new ServerVersion(m.Groups[1].Value) : null;
        }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>The newest version of this channel. Hytale publishes the list for people who make mods, so it needs no sign-in.</summary>
    public static async Task<ServerVersion?> LatestAsync(HttpClient http, string patchline, CancellationToken ct = default) =>
        ReadLatest(await http.GetStringAsync($"https://maven.hytale.com/{patchline}/com/hypixel/hytale/Server/maven-metadata.xml", ct).ConfigureAwait(false));

    internal static ServerVersion? ReadLatest(string xml) =>
        XDocument.Parse(xml).Root?.Element("versioning")?.Element("release")?.Value.Trim() is { Length: > 0 } version ? new ServerVersion(version) : null;

    /// <summary>As people count: 0.10 is newer than 0.9, and 0.9.0 is newer than its own pre-release 0.9.0-pre.2.</summary>
    public int CompareTo(ServerVersion? other)
    {
        if (other == null) return 1;
        var (mine, theirs) = (Split(Text), Split(other.Text));
        var main = Compare(mine.Main, theirs.Main);
        if (main != 0) return main;
        if (mine.Pre == null || theirs.Pre == null) return (mine.Pre == null).CompareTo(theirs.Pre == null);
        return Compare(mine.Pre, theirs.Pre);
    }

    private static (string Main, string? Pre) Split(string text) => text.Split('-', 2) is [var main, var pre] ? (main, pre) : (text, null);

    private static int Compare(string a, string b)
    {
        var (x, y) = (a.Split('.', '-'), b.Split('.', '-'));
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var (p, q) = (i < x.Length ? x[i] : "0", i < y.Length ? y[i] : "0");
            var result = int.TryParse(p, out var m) && int.TryParse(q, out var n) ? m.CompareTo(n) : string.CompareOrdinal(p, q);
            if (result != 0) return result;
        }
        return 0;
    }

    public override string ToString() => Text;

    [GeneratedRegex(@"^Implementation-Version:\s*(\S+)", RegexOptions.Multiline)]
    private static partial Regex ManifestVersion();
}
