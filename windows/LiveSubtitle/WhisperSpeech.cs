using Whisper.net;

namespace LiveSubtitle;

internal readonly record struct Transcript(string Text, float NoSpeech);

internal sealed class WhisperSpeech : IDisposable
{
    readonly WhisperFactory _factory;
    readonly int _threads;
    bool _disposed;

    WhisperSpeech(WhisperFactory factory, int threads)
    {
        _factory = factory;
        _threads = threads;
    }

    public static WhisperSpeech Load(string path)
    {
        var threads = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
        return new WhisperSpeech(WhisperFactory.FromPath(path), threads);
    }

    public Transcript Transcribe(float[] audio, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var processor = _factory.CreateBuilder()
            .WithLanguage("en")
            .WithThreads(_threads)
            .WithTemperature(0f)
            .WithNoContext()
            .WithSingleSegment()
            .WithProbabilities()
            .WithNoSpeechThreshold(0.6f)
            .WithSuppressRegex(@"\[.*?\]")
            .Build();

        var parts = new List<string>();
        float lowestNoSpeech = 1f;
        bool any = false;
        foreach (var segment in processor.ProcessAsync(audio, ct).ToBlockingEnumerable(ct))
        {
            ct.ThrowIfCancellationRequested();
            any = true;
            if (segment.NoSpeechProbability < lowestNoSpeech)
                lowestNoSpeech = segment.NoSpeechProbability;
            var text = (segment.Text ?? "").Trim();
            if (text.Length > 0) parts.Add(text);
        }
        if (!any) return new Transcript("", 1f);
        var joined = string.Join(" ", parts);
        joined = string.Join(" ", joined.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return new Transcript(joined, lowestNoSpeech);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _factory.Dispose();
    }
}
