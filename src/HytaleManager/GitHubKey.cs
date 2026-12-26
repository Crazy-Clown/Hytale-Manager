using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

namespace HytaleManager;

/// <summary>
/// An access key for Hytale Manager's own GitHub repository, from when that was private. Its releases are public now and need none.
/// Kept encrypted for the Windows user. It is sent to GitHub's API and nowhere else: not to the server a download is passed on to.
/// </summary>
public sealed class GitHubKey : DelegatingHandler
{
    /// <summary>GitHub's page to make a key, filled in as far as it can be: reading only.</summary>
    public const string NewKeyPage = "https://github.com/settings/personal-access-tokens/new?name=Hytale-Manager+updates&description=Lets+Hytale+Manager+download+its+updates&contents=read";

    private readonly string _file;
    private volatile string? _key;

    public GitHubKey(string file, HttpMessageHandler? inner = null) : base(inner ?? new HttpClientHandler())
    {
        _file = file;
        try { _key = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(file), null, DataProtectionScope.CurrentUser)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) { } // none, or another PC's
    }

    public bool IsSet => _key != null;

    /// <summary>Whether this can be a key at all. It goes into a header, so nothing else may be in it.</summary>
    public static bool LooksRight(string key) => key.Length is >= 20 and <= 255 && key.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');

    /// <summary>Keeps this key, or forgets the one there is.</summary>
    /// <exception cref="IOException"/><exception cref="UnauthorizedAccessException"/>
    public void Set(string? key)
    {
        if (key == null) File.Delete(_file);
        else
        {
            if (!LooksRight(key)) throw new ArgumentException("Not a key.", nameof(key));
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            File.WriteAllBytes(_file, ProtectedData.Protect(Encoding.UTF8.GetBytes(key), null, DataProtectionScope.CurrentUser));
        }
        _key = key;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        // The handler below follows redirects, and leaves this header out then.
        if (_key is { } key && request.RequestUri is { Scheme: "https", Host: "api.github.com", IsDefaultPort: true }) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return base.SendAsync(request, cancel);
    }
}
