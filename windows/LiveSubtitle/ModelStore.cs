using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace LiveSubtitle;

internal enum ModelError { Network, Hash, Open }

internal sealed class ModelException : Exception
{
    public ModelError Error { get; }
    public ModelException(ModelError error) : base(error.ToString()) => Error = error;
}

internal readonly record struct ModelFile(string FileName, string Url, string Sha256, long Bytes, string LabelKo, string LabelEn);

internal static class ModelCatalog
{
    // A wrong byte size or SHA-256 fails closed.
    internal static readonly ModelFile Speech = new(
        "ggml-base.en.bin",
        "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-base.en.bin",
        "a03779c86df3323075f5e796cb2ce5029f00ec8869eee3fdfb897afe36c6d002",
        147964211,
        "음성 인식",
        "speech");

    internal static readonly ModelFile Translation = new(
        "Qwen3-4B-Q4_K_M.gguf",
        "https://huggingface.co/Qwen/Qwen3-4B-GGUF/resolve/main/Qwen3-4B-Q4_K_M.gguf",
        "7485fe6f11af29433bc51cab58009521f205840f5b4ae3a32fa7f92e8534fdf5",
        2497280256,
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
        // The known-folder path ignores LOCALAPPDATA, so a first-run test can point here
        // without touching models that are already installed.
        var overrideDir = Environment.GetEnvironmentVariable("LIVESUB_MODEL_DIR");
        var dir = string.IsNullOrWhiteSpace(overrideDir)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LiveSubtitle",
                "models")
            : overrideDir;
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static async Task<string> EnsureAsync(ModelFile spec, Action<long, long>? progress, CancellationToken ct)
    {
        if (!spec.Url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ModelException(ModelError.Network);
        if (spec.Sha256.StartsWith("TO_FILL", StringComparison.Ordinal) || spec.Sha256.Length != 64 || spec.Bytes <= 0)
            throw new ModelException(ModelError.Hash);

        var finalPath = Path.Combine(DirectoryPath(), spec.FileName);
        if (File.Exists(finalPath) && Matches(finalPath, spec))
            return finalPath;

        var partial = finalPath + ".partial";
        if (File.Exists(partial))
        {
            long have = new FileInfo(partial).Length;
            if (have > spec.Bytes)
                TryDelete(partial);
            else if (have == spec.Bytes && Matches(partial, spec))
            {
                Replace(partial, finalPath);
                return finalPath;
            }
        }

        Exception? last = null;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await DownloadAsync(spec, partial, progress, ct).ConfigureAwait(false);
                long got = File.Exists(partial) ? new FileInfo(partial).Length : 0;
                if (got != spec.Bytes)
                {
                    if (got > spec.Bytes) TryDelete(partial);
                    // Shorter than the pin: keep .partial and Range-resume.
                    throw new IOException("short");
                }
                if (!HashMatches(partial, spec.Sha256))
                {
                    TryDelete(partial);
                    throw new ModelException(ModelError.Hash);
                }
                Replace(partial, finalPath);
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
                Log.Write("download_error=" + ex.GetType().Name);
            }
        }
        _ = last;
        throw new ModelException(ModelError.Network);
    }

    static async Task DownloadAsync(ModelFile spec, string partial, Action<long, long>? progress, CancellationToken ct)
    {
        long existing = File.Exists(partial) ? new FileInfo(partial).Length : 0;
        if (existing > spec.Bytes)
        {
            TryDelete(partial);
            existing = 0;
        }
        using var req = new HttpRequestMessage(HttpMethod.Get, spec.Url);
        if (existing > 0)
            req.Headers.Range = new RangeHeaderValue(existing, null);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            TryDelete(partial);
            existing = 0;
            using var retry = new HttpRequestMessage(HttpMethod.Get, spec.Url);
            using var resp2 = await Http.SendAsync(retry, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            await WriteBodyAsync(resp2, partial, 0, truncate: true, spec.Bytes, progress, ct).ConfigureAwait(false);
            return;
        }
        if (!resp.IsSuccessStatusCode)
            throw new ModelException(ModelError.Network);

        var truncate = resp.StatusCode != HttpStatusCode.PartialContent;
        if (truncate) existing = 0;
        await WriteBodyAsync(resp, partial, existing, truncate, spec.Bytes, progress, ct).ConfigureAwait(false);
    }

    static void Replace(string partial, string finalPath)
    {
        if (File.Exists(finalPath)) TryDelete(finalPath);
        File.Move(partial, finalPath);
    }

    static async Task WriteBodyAsync(HttpResponseMessage resp, string partial, long existing, bool truncate, long expectedBytes, Action<long, long>? progress, CancellationToken ct)
    {
        var total = expectedBytes;
        if (resp.Content.Headers.ContentLength is long len)
            total = Math.Max(expectedBytes, existing + len);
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

    static bool Matches(string path, ModelFile spec)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != spec.Bytes) return false;
        return HashMatches(path, spec.Sha256);
    }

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
