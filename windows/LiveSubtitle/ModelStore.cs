using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace LiveSubtitle;

internal enum ModelError { Network, Hash }

internal sealed class ModelException : Exception
{
    public ModelError Error { get; }
    public ModelException(ModelError error) : base(error.ToString()) => Error = error;
}

internal readonly record struct ModelFile(string FileName, string Url, string Sha256, string LabelKo, string LabelEn);

internal static class ModelCatalog
{
    // Hashes are filled after the files are downloaded and checked. A wrong pin fails closed.
    internal static readonly ModelFile Speech = new(
        "ggml-base.en.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin",
        "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002",
        "음성 인식",
        "speech");

    internal static readonly ModelFile Translation = new(
        "qwen2.5-0.5b-instruct-q4_k_m.gguf",
        "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/main/qwen2.5-0.5b-instruct-q4_k_m.gguf",
        "74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db",
        "번역",
        "translation");
}

internal static class ModelStore
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = true })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LiveSubtitle/1.0");
        return http;
    }

    public static string DirectoryPath()
    {
        var dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LiveSubtitle",
            "models");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static async Task<string> EnsureAsync(ModelFile spec, Action<long, long>? progress, CancellationToken ct)
    {
        if (!spec.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ModelException(ModelError.Network);
        if (spec.Sha256.StartsWith("TO_FILL", StringComparison.Ordinal) || spec.Sha256.Length != 64)
            throw new ModelException(ModelError.Hash);

        var finalPath = Path.Combine(DirectoryPath(), spec.FileName);
        if (File.Exists(finalPath) && HashMatches(finalPath, spec.Sha256))
            return finalPath;

        var partial = finalPath + ".partial";
        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadAsync(spec.Url, partial, progress, ct).ConfigureAwait(false);
                if (!HashMatches(partial, spec.Sha256))
                {
                    TryDelete(partial);
                    throw new ModelException(ModelError.Hash);
                }
                if (File.Exists(finalPath)) TryDelete(finalPath);
                File.Move(partial, finalPath);
                return finalPath;
            }
            catch (ModelException)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                last = ex;
                TryDelete(partial);
            }
        }
        _ = last;
        throw new ModelException(ModelError.Network);
    }

    static async Task DownloadAsync(string url, string partial, Action<long, long>? progress, CancellationToken ct)
    {
        long existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0)
            req.Headers.Range = new RangeHeaderValue(existing, null);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            TryDelete(partial);
            existing = 0;
            using var retry = new HttpRequestMessage(HttpMethod.Get, url);
            using var resp2 = await Http.SendAsync(retry, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            await WriteBodyAsync(resp2, partial, 0, truncate: true, progress, ct).ConfigureAwait(false);
            return;
        }
        if (!resp.IsSuccessStatusCode)
            throw new ModelException(ModelError.Network);

        var truncate = resp.StatusCode != HttpStatusCode.PartialContent;
        if (truncate) existing = 0;
        await WriteBodyAsync(resp, partial, existing, truncate, progress, ct).ConfigureAwait(false);
    }

    static async Task WriteBodyAsync(HttpResponseMessage resp, string partial, long existing, bool truncate, Action<long, long>? progress, CancellationToken ct)
    {
        var total = existing;
        if (resp.Content.Headers.ContentLength is long len)
            total = existing + len;
        await using var net = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var file = new FileStream(partial, FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
        if (truncate) file.SetLength(0);
        else file.Seek(0, SeekOrigin.End);
        var buffer = new byte[1024 * 128];
        long got = existing;
        var lastUi = DateTime.UtcNow;
        progress?.Invoke(got, total);
        while (true)
        {
            int n = await net.ReadAsync(buffer, ct).ConfigureAwait(false);
            if (n == 0) break;
            await file.WriteAsync(buffer.AsMemory(0, n), ct).ConfigureAwait(false);
            got += n;
            var now = DateTime.UtcNow;
            if (now - lastUi > TimeSpan.FromMilliseconds(200))
            {
                lastUi = now;
                progress?.Invoke(got, Math.Max(total, got));
            }
        }
        progress?.Invoke(got, Math.Max(total, got));
    }

    public static string Mb(long n) => (n / 1048576d).ToString("0.0", CultureInfo.InvariantCulture) + "MB";

    static bool HashMatches(string path, string expect)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        var hash = Convert.ToHexString(sha.ComputeHash(fs));
        return hash.Equals(expect, StringComparison.OrdinalIgnoreCase);
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* retry later */ }
    }
}
