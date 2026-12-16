using System.Diagnostics;
using System.Globalization;
using System.Text;
using LLama;
using LLama.Common;
using LLama.Sampling;

namespace LiveSubtitle;

internal sealed class QwenTranslator : IDisposable
{
    readonly LLamaWeights _weights;
    readonly StatelessExecutor _executor;
    readonly InferenceParams _infer;
    readonly object _gate = new();
    bool _disposed;

    QwenTranslator(LLamaWeights weights, ModelParams parameters)
    {
        _weights = weights;
        // InteractiveExecutor always prepends BOS. This file's BOS token is also an end token,
        // so that prefix ends the turn before any Korean is written.
        _executor = new StatelessExecutor(weights, parameters);
        _infer = new InferenceParams
        {
            MaxTokens = 64,
            AntiPrompts = new List<string> { "<|im_end|>" },
            DecodeSpecialTokens = true,
            SamplingPipeline = new DefaultSamplingPipeline
            {
                Temperature = 0,
                TopK = 1,
                Seed = 1,
                RepeatPenalty = 1.15f,
                PenaltyCount = 64,
            },
        };
    }

    public static QwenTranslator Load(string path)
    {
        var parameters = new ModelParams(path)
        {
            ContextSize = 1024,
            GpuLayerCount = 0,
            Threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8),
        };
        var weights = LLamaWeights.LoadFromFile(parameters);
        return new QwenTranslator(weights, parameters);
    }

    public string? Translate(string english, CancellationToken ct)
    {
        var sentence = english.Trim();
        if (sentence.Length == 0) return null;
        if (sentence.Length > 600) sentence = sentence[^600..];
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            var cleaned = Generate(sentence, stricter: false, ct);
            if (cleaned != null && HasBlockedScript(cleaned))
            {
                Log.Write("translate_retry_script");
                cleaned = Generate(sentence, stricter: true, ct) ?? cleaned;
            }
            if (cleaned != null && HasBlockedScript(cleaned))
                cleaned = StripBlocked(cleaned);
            return cleaned == null ? null : Accept(cleaned);
        }
    }

    string? Generate(string sentence, bool stricter, CancellationToken ct)
    {
        var acc = new StringBuilder();
        var enumerator = _executor.InferAsync(Prompt(sentence, stricter), _infer, ct).GetAsyncEnumerator(ct);
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                ct.ThrowIfCancellationRequested();
                acc.Append(enumerator.Current);
                if (acc.Length > 800) break;
            }
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        var raw = acc.ToString();
        var cleaned = Clean(raw);
        if (Accept(cleaned) == null)
            Log.Write("translate_drop " + DropSummary(raw));
        return cleaned.Length == 0 ? null : cleaned;
    }

    static string DropSummary(string raw)
    {
        var hangul = 0;
        var hanja = 0;
        var cyr = 0;
        foreach (var c in raw)
        {
            if (c is >= '\uAC00' and <= '\uD7A3') hangul++;
            else if (c is >= '\u0400' and <= '\u04FF') cyr++;
            else if (IsBlocked(c)) hanja++;
        }
        var preview = raw.Replace('\r', ' ').Replace('\n', ' ');
        if (preview.Length > 80) preview = preview[..80];
        return string.Create(CultureInfo.InvariantCulture, $"len={raw.Length} h={hangul} z={hanja} cyr={cyr} preview={preview}");
    }

    public static int Bench(string modelPath)
    {
        var clock = Stopwatch.StartNew();
        using var translator = Load(modelPath);
        var loadS = clock.Elapsed.TotalSeconds;
        Log.Write("bench_model=" + Path.GetFileName(modelPath));
        Log.Write(string.Create(CultureInfo.InvariantCulture, $"load_s={loadS:0.000}"));
        Log.Write("bench_mem " + MemoryText());
        var times = new List<double>();
        var empty = 0;
        for (int i = 0; i < Sentences.Length; i++)
        {
            var sentence = Sentences[i];
            var one = Stopwatch.StartNew();
            string? ko;
            try { ko = translator.Translate(sentence, CancellationToken.None); }
            catch (Exception ex)
            {
                ko = null;
                Log.Write("bench_error=" + ex.GetType().Name);
            }
            one.Stop();
            if (string.IsNullOrWhiteSpace(ko)) empty++;
            times.Add(one.Elapsed.TotalSeconds);
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"{i + 1}\t{one.Elapsed.TotalSeconds:0.000}\t{sentence}\t{ko}"));
        }
        times.Sort();
        double median = times.Count == 0 ? 0 : times.Count % 2 == 1
            ? times[times.Count / 2]
            : 0.5 * (times[times.Count / 2 - 1] + times[times.Count / 2]);
        double max = times.Count == 0 ? 0 : times[^1];
        Log.Write(string.Create(CultureInfo.InvariantCulture, $"median_s={median:0.000} max_s={max:0.000} empty={empty}"));
        Log.Write("bench_mem_end " + MemoryText());
        return empty == Sentences.Length ? 1 : 0;
    }

    static string MemoryText()
    {
        var p = Process.GetCurrentProcess();
        p.Refresh();
        return string.Create(CultureInfo.InvariantCulture, $"ws_mb={p.WorkingSet64 / 1048576d:0.0} private_mb={p.PrivateMemorySize64 / 1048576d:0.0}");
    }

    static string Prompt(string sentence, bool stricter)
    {
        var rule = stricter
            ? "You translate English into Korean. Reply with one Korean sentence only. Use Hangul only. Do not use Hanja, Chinese characters, or Cyrillic. Do not repeat words."
            : "You translate English into Korean. Reply with one Korean sentence only. Use Hangul only. Do not repeat words.";
        return "<|im_start|>system\n" +
            rule + "\n" +
            "<|im_end|>\n" +
            "<|im_start|>user\n" +
            "Good morning.\n" +
            "<|im_end|>\n" +
            "<|im_start|>assistant\n" +
            "<think>\n\n</think>\n\n" +
            "좋은 아침이에요.\n" +
            "<|im_end|>\n" +
            "<|im_start|>user\n" +
            sentence + "\n" +
            "<|im_end|>\n" +
            "<|im_start|>assistant\n" +
            "<think>\n\n</think>\n\n";
    }

    static string Clean(string raw)
    {
        var text = StripThink(raw).Replace("<|im_end|>", "", StringComparison.Ordinal).Trim();
        foreach (var line in text.Split('\r', '\n'))
        {
            var t = line.Trim().Trim('"', '“', '”');
            if (t.StartsWith("Korean:", StringComparison.OrdinalIgnoreCase))
                t = t["Korean:".Length..].Trim();
            if (t.StartsWith("번역:", StringComparison.Ordinal))
                t = t["번역:".Length..].Trim();
            if (t.Length > 0) return Collapse(t);
        }
        return "";
    }

    static string StripThink(string text)
    {
        while (true)
        {
            int start = text.IndexOf("<think>", StringComparison.OrdinalIgnoreCase);
            if (start < 0) return text;
            int end = text.IndexOf("</think>", start, StringComparison.OrdinalIgnoreCase);
            if (end < 0) return text[..start];
            text = text[..start] + text[(end + "</think>".Length)..];
        }
    }

    static bool HasBlockedScript(string line)
    {
        foreach (var c in line)
            if (IsBlocked(c)) return true;
        return false;
    }

    static bool IsBlocked(char c) =>
        c is >= '\u3400' and <= '\u4DBF'
        || c is >= '\u4E00' and <= '\u9FFF'
        || c is >= '\u0400' and <= '\u04FF';

    static string StripBlocked(string line)
    {
        var kept = new StringBuilder(line.Length);
        foreach (var c in line)
            if (!IsBlocked(c)) kept.Append(c);
        return Collapse(kept.ToString());
    }

    static string? Accept(string line)
    {
        if (line.Length == 0) return null;
        var hangul = 0;
        foreach (var c in line)
            if (c is >= '\uAC00' and <= '\uD7A3') hangul++;
        return hangul >= 2 ? line : null;
    }

    static string Collapse(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var kept = new List<string>(parts.Length);
        string? prev = null;
        var run = 0;
        foreach (var part in parts)
        {
            if (part == prev)
            {
                run++;
                if (run >= 2) continue;
            }
            else
            {
                prev = part;
                run = 0;
            }
            kept.Add(part);
        }
        return string.Join(' ', kept);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _weights.Dispose();
    }

    internal static readonly string[] Sentences =
    [
        "Ask not what your country can do for you.",
        "The meeting starts at nine.",
        "Please turn on the subtitles.",
        "I will be there in five minutes.",
        "Can you hear me now?",
        "This lecture is about the history of science.",
        "Let us take a short break.",
        "The weather is cold today.",
        "She sent the report yesterday.",
        "We need to finish this before Friday.",
        "Please open the window.",
        "I do not understand the question.",
        "The train leaves at seven thirty.",
        "Thank you for your help.",
        "He is reading a book about space.",
        "Please speak a little more slowly.",
        "The price is twenty dollars.",
        "We agreed on the plan.",
        "Children are playing in the park.",
        "See you tomorrow morning.",
    ];
}
