using System.Net;
using System.Security.Cryptography;

namespace HytaleManager.Tests;

public sealed class JavaInstallerTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("hm-java-").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    private const string Link = "https://github.com/adoptium/temurin25-binaries/releases/download/jdk-25.0.5.1%2B2/OpenJDK25U-jdk_x64_windows_hotspot_25.0.5.1_2.msi";
    private static readonly string Sum = new('a', 64);

    private static string Answer(string link, string size = "100", string? sum = null) =>
        """[{"release_name":"jdk-25.0.5.1+2","binary":{"installer":{"name":"x.msi","link":"LINK","size":SIZE,"checksum":"SUM"}}}]""".Replace("LINK", link).Replace("SIZE", size).Replace("SUM", sum ?? Sum);

    private sealed class Fake(byte[] content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) });
    }

    [Fact]
    public void ReadsWhatAdoptiumOffers()
    {
        var release = JavaInstaller.Parse(Answer(Link, "116097024"));
        Assert.Equal(("25.0.5.1+2", 116097024L, Sum), (release.Version, release.Size, release.Sha256));
        Assert.Equal("github.com", release.Installer.Host);
    }

    [Theory]
    [InlineData("http://github.com/adoptium/temurin25-binaries/releases/download/a/b.msi")]
    [InlineData("https://example.com/adoptium/temurin25-binaries/releases/download/a/b.msi")]
    [InlineData("https://github.com/someone/temurin25-binaries/releases/download/a/b.msi")]
    [InlineData("https://github.com/adoptium/temurin25-binaries/releases/download/../../../../someone/x/b.msi")]
    [InlineData("https://github.com:444/adoptium/temurin25-binaries/releases/download/a/b.msi")]
    [InlineData("https://github.com/adoptium/temurin25-binaries/releases/download/a/b.exe")]
    public void RefusesAnInstallerFromElsewhere(string link) => Assert.Throws<InvalidDataException>(() => JavaInstaller.Parse(Answer(link)));

    [Theory]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("<html>Blocked by the proxy</html>")]
    [InlineData("""[{"release_name":"jdk-25","binary":{}}]""")]
    [InlineData("""[{"release_name":"jdk-25","binary":{"installer":{"link":null,"size":1,"checksum":null}}}]""")]
    public void RefusesAnAnswerItDoesNotUnderstand(string json) => Assert.Throws<InvalidDataException>(() => JavaInstaller.Parse(json));

    [Theory]
    [InlineData("0", null)]
    [InlineData("100", "abc")]
    [InlineData("100", "")]
    public void RefusesAnInstallerThatCannotBeChecked(string size, string? sum) => Assert.Throws<InvalidDataException>(() => JavaInstaller.Parse(Answer(Link, size, sum)));

    [Theory]
    [InlineData(5, 5, false)]  // right
    [InlineData(5, 4, true)]   // more than announced
    [InlineData(5, 6, true)]   // less
    [InlineData(5, 5, true)]   // something else
    public async Task KeepsOnlyTheRightFile(int length, int announced, bool wrong)
    {
        var content = Enumerable.Range(1, length).Select(i => (byte)i).ToArray();
        var sum = wrong && length == announced ? Sum : Convert.ToHexStringLower(SHA256.HashData(content));
        using var http = new HttpClient(new Fake(content));
        using var request = new HttpRequestMessage(HttpMethod.Get, Link);
        var target = Path.Combine(_folder, "java.msi");
        var task = Download.ToFileAsync(http, request, announced, sum, target, "", null, CancellationToken.None);
        if (wrong) await Assert.ThrowsAsync<InvalidDataException>(() => task); else await task;
        Assert.Equal(!wrong, File.Exists(target));
    }

    [Fact]
    public async Task NeverRunsAnInstallerThatIsNotTheRightOne()
    {
        using var http = new HttpClient(new Fake([1, 2, 3]));
        var ran = false;
        await Assert.ThrowsAsync<InvalidDataException>(() => JavaInstaller.InstallAsync(http, new JavaRelease("25", new Uri(Link), 3, Sum), _folder, new Progress<InstallProgress>(), () => ran = true, CancellationToken.None));
        Assert.False(ran);
        Assert.Empty(Directory.GetFiles(_folder));
    }

    [Fact]
    public void KnowsHowTheInstallerEnded()
    {
        Assert.Null(JavaInstaller.Meaning(0));
        Assert.Null(JavaInstaller.Meaning(3010));
        Assert.Equal("", JavaInstaller.Meaning(1602));
        Assert.Contains("1603", JavaInstaller.Meaning(1603));
    }
}
