using System.Net;
using System.Security.Cryptography;

namespace HytaleManager.Tests;

public sealed class GitHubKeyTests : IDisposable
{
    private const string Key = "github_pat_11ABCDEFG0abcdefghij_1234567890";
    private readonly string _dir = Directory.CreateTempSubdirectory("github-key-").FullName;
    private string KeyFile => Path.Combine(_dir, "github.dat");

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private sealed class Listener(byte[] content) : HttpMessageHandler
    {
        public readonly List<(string Url, string? Key, string Accept)> Asked = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked.Add((request.RequestUri!.AbsoluteUri, request.Headers.Authorization?.ToString(), request.Headers.Accept.ToString()));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
        }
    }

    private static string Json(byte[] content, string asset) =>
        $$"""{"tag_name":"v2.4","html_url":"https://github.com/Crazy-Clown/Hytale-Manager/releases/tag/v2.4","assets":[{"name":"Hytale-Manager.exe","url":"{{asset}}","size":{{content.Length}},"digest":"sha256:{{Convert.ToHexString(SHA256.HashData(content))}}","browser_download_url":"https://github.com/Crazy-Clown/Hytale-Manager/releases/download/v2.4/Hytale-Manager.exe"}]}""";

    [Fact]
    public async Task The_key_goes_to_GitHubs_API_and_nowhere_else()
    {
        var web = new Listener([1]);
        using var key = new GitHubKey(KeyFile, web);
        using var http = new HttpClient(key);
        await http.GetAsync("https://api.github.com/x");
        key.Set(Key);
        foreach (var url in new[] { "https://api.github.com/x", "http://api.github.com/x", "https://github.com/x", "https://api.github.com.example.com/x", "https://api.github.com:444/x" }) await http.GetAsync(url);
        Assert.Equal([null, "Bearer " + Key, null, null, null, null], web.Asked.Select(a => a.Key));
    }

    [Fact]
    public void The_key_is_kept_encrypted_and_can_be_removed()
    {
        using (var key = new GitHubKey(KeyFile)) key.Set(Key);
        Assert.DoesNotContain("github_pat_", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(KeyFile)));
        using var again = new GitHubKey(KeyFile);
        Assert.True(again.IsSet);
        again.Set(null);
        Assert.False(again.IsSet || File.Exists(KeyFile));
    }

    [Theory]
    [InlineData(Key, true)]
    [InlineData("", false)]
    [InlineData("short", false)]
    [InlineData("github_pat_11ABCDEFG0abcdefghij\r\nX-Other: 1", false)]
    public void Only_what_can_be_a_key_is_taken(string text, bool right) => Assert.Equal(right, GitHubKey.LooksRight(text));

    [Fact]
    public async Task A_private_download_comes_through_the_API()
    {
        const string asset = "https://api.github.com/repos/Crazy-Clown/Hytale-Manager/releases/assets/7";
        byte[] content = [1, 2, 3];
        var web = new Listener(content);
        using var key = new GitHubKey(KeyFile, web);
        key.Set(Key);
        using var http = new HttpClient(key);
        await AppUpdate.DownloadAsync(http, AppUpdate.Parse(Json(content, asset)), Path.Combine(_dir, "Hytale-Manager.exe"));
        Assert.Equal((asset, "Bearer " + Key, "application/octet-stream"), Assert.Single(web.Asked));
    }

    [Theory]
    [InlineData("https://example.com/repos/Crazy-Clown/Hytale-Manager/releases/assets/7")]
    [InlineData("https://api.github.com/repos/Someone/Else/releases/assets/7")]
    public void Another_address_is_not_used(string asset) => Assert.Null(AppUpdate.Parse(Json([1], asset)).Asset);
}
