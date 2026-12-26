using System.Security.Cryptography;

namespace HytaleManager;

/// <summary>Downloads a file of which the size and checksum are known beforehand.</summary>
public static class Download
{
    /// <summary>Nothing is left behind if it fails, is cancelled, or isn't the file it should be.</summary>
    /// <param name="sha256">In lower-case hex.</param>
    /// <exception cref="InvalidDataException">It isn't the file it should be.</exception>
    public static async Task<string> ToFileAsync(HttpClient http, HttpRequestMessage request, long size, string sha256, string target, string text, IProgress<InstallProgress>? progress, CancellationToken ct)
    {
        try
        {
            string hash;
            long read = 0;
            await using (var file = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
            {
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct);
                using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[1 << 16];
                var told = -1;
                int n;
                while ((n = await source.ReadAsync(buffer, ct)) > 0)
                {
                    read += n;
                    if (read > size) break; // not the file that was announced
                    sha.AppendData(buffer, 0, n);
                    await file.WriteAsync(buffer.AsMemory(0, n), ct);
                    var percent = (int)(100 * read / size);
                    if (percent == told) continue;
                    told = percent;
                    progress?.Report(new InstallProgress(text, percent));
                }
                hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            if (read != size || hash != sha256) throw new InvalidDataException(T("The downloaded file is incomplete or damaged (it doesn't match its checksum)."));
            return target;
        }
        catch
        {
            try { File.Delete(target); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
