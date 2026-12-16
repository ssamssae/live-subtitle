using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace LiveSubtitle;

internal interface IAudioSource : IDisposable
{
    void Start(Action<float[], double> onSamples, Action? onEnded);
}

internal sealed class LinearResampler
{
    readonly double _step;
    double _pos;
    float[] _buf = new float[8192];
    int _count;

    public LinearResampler(int inRate, int outRate)
    {
        if (inRate <= 0 || outRate <= 0) throw new ArgumentOutOfRangeException(nameof(inRate));
        _step = (double)inRate / outRate;
    }

    public void Process(ReadOnlySpan<float> input, List<float> output)
    {
        if (input.Length == 0) return;
        Ensure(_count + input.Length);
        input.CopyTo(_buf.AsSpan(_count));
        _count += input.Length;
        while (_pos + 1.0 < _count)
        {
            int i = (int)_pos;
            double f = _pos - i;
            output.Add((float)(_buf[i] * (1.0 - f) + _buf[i + 1] * f));
            _pos += _step;
        }
        int drop = (int)_pos;
        if (drop > 0)
        {
            int remain = _count - drop;
            if (remain > 0) Array.Copy(_buf, drop, _buf, 0, remain);
            _count = remain;
            _pos -= drop;
        }
    }

    void Ensure(int need)
    {
        if (_buf.Length >= need) return;
        int n = _buf.Length;
        while (n < need) n *= 2;
        var next = new float[n];
        Array.Copy(_buf, next, _count);
        _buf = next;
    }
}

internal static class PcmConvert
{
    public static float[] WavToMono16k(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < 44) throw new InvalidDataException("short");
        if (info.Length > 200L * 1024 * 1024) throw new InvalidDataException("big");
        using var reader = new WaveFileReader(path);
        var fmt = reader.WaveFormat;
        int channels = fmt.Channels;
        int rate = fmt.SampleRate;
        if (channels < 1 || channels > 8 || rate < 8000 || rate > 192000)
            throw new InvalidDataException("format");
        var bytes = new byte[reader.Length];
        int read = 0;
        while (read < bytes.Length)
        {
            int n = reader.Read(bytes, read, bytes.Length - read);
            if (n <= 0) break;
            read += n;
        }
        if (read < fmt.BlockAlign) throw new InvalidDataException("empty");
        var mono = ToMono(bytes.AsSpan(0, read), fmt);
        if (rate == 16000) return mono;
        var res = new LinearResampler(rate, 16000);
        long need = (long)mono.Length * 16000L / rate + 8;
        if (need < 8 || need > int.MaxValue) throw new InvalidDataException("big");
        var output = new List<float>((int)need);
        res.Process(mono, output);
        return output.ToArray();
    }

    public static void ToMono(ReadOnlySpan<byte> bytes, WaveFormat fmt, List<float> mono)
    {
        int channels = fmt.Channels;
        int block = fmt.BlockAlign;
        if (block <= 0 || channels <= 0) return;
        int frames = bytes.Length / block;
        int bps = fmt.BitsPerSample / 8;
        if (bps <= 0) return;
        for (int frame = 0; frame < frames; frame++)
        {
            int baseOff = frame * block;
            double sum = 0;
            int used = 0;
            for (int ch = 0; ch < channels; ch++)
            {
                int off = baseOff + ch * bps;
                if (off + bps > bytes.Length) break;
                sum += Sample(bytes, off, fmt);
                used++;
            }
            if (used > 0) mono.Add((float)(sum / used));
        }
    }

    static float[] ToMono(ReadOnlySpan<byte> bytes, WaveFormat fmt)
    {
        var list = new List<float>(bytes.Length / Math.Max(1, fmt.BlockAlign));
        ToMono(bytes, fmt, list);
        return list.ToArray();
    }

    static float Sample(ReadOnlySpan<byte> bytes, int offset, WaveFormat fmt)
    {
        if (fmt.Encoding == WaveFormatEncoding.IeeeFloat && fmt.BitsPerSample == 32)
            return BitConverter.ToSingle(bytes.Slice(offset, 4));
        if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 16)
            return BitConverter.ToInt16(bytes.Slice(offset, 2)) / 32768f;
        if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 32)
            return BitConverter.ToInt32(bytes.Slice(offset, 4)) / 2147483648f;
        if (fmt.Encoding == WaveFormatEncoding.Pcm && fmt.BitsPerSample == 24 && offset + 3 <= bytes.Length)
        {
            int v = bytes[offset] | (bytes[offset + 1] << 8) | (bytes[offset + 2] << 16);
            if ((v & 0x800000) != 0) v |= ~0xFFFFFF;
            return v / 8388608f;
        }
        return 0;
    }
}

internal sealed class WasapiSource : IAudioSource
{
    readonly bool _loopback;
    readonly object _clockGate = new();
    WasapiCapture? _capture;
    LinearResampler? _resample;
    readonly List<float> _mono = new();
    long _emitted;
    bool _stop;
    Action<float[], double>? _onSamples;
    Stopwatch? _clock;
    Thread? _pad;
    MMDevice? _device;
    double _gainAt = -1;
    float _gain = 1f;

    public WasapiSource(bool loopback) => _loopback = loopback;

    public void Start(Action<float[], double> onSamples, Action? onEnded)
    {
        _onSamples = onSamples;
        if (_loopback)
        {
            _device = WasapiLoopbackCapture.GetDefaultLoopbackCaptureDevice();
            _capture = new WasapiLoopbackCapture(_device);
        }
        else _capture = new WasapiCapture();
        var fmt = _capture.WaveFormat;
        if (fmt.SampleRate < 8000 || fmt.Channels < 1)
            throw new InvalidOperationException("format");
        _resample = new LinearResampler(fmt.SampleRate, 16000);
        _clock = Stopwatch.StartNew();
        _capture.DataAvailable += (_, e) => OnData(fmt, e.Buffer, e.BytesRecorded);
        _capture.StartRecording();
        // Loopback raises DataAvailable only while something is playing.
        if (_loopback)
        {
            _pad = new Thread(PadSilence)
            {
                IsBackground = true,
                Name = "livesubtitle-pad",
            };
            _pad.Start();
        }
    }

    void OnData(WaveFormat fmt, byte[] buffer, int count)
    {
        if (_stop || count <= 0 || _resample == null || _onSamples == null) return;
        _mono.Clear();
        PcmConvert.ToMono(buffer.AsSpan(0, count), fmt, _mono);
        if (_mono.Count == 0) return;
        var output = new List<float>(_mono.Count / 2 + 4);
        _resample.Process(CollectionsMarshalSpan(_mono), output);
        if (output.Count == 0) return;
        var samples = output.ToArray();
        if (_loopback) UndoVolume(samples);
        double wall = _clock?.Elapsed.TotalSeconds ?? samples.Length / 16000.0;
        EmitWall(samples, wall);
    }

    // Without a hardware volume control, loopback arrives already scaled by the Windows volume,
    // so a low volume would drop speech under the gate. Undo that scale.
    void UndoVolume(float[] samples)
    {
        double now = _clock?.Elapsed.TotalSeconds ?? 0;
        if (_gainAt < 0 || now - _gainAt > 0.25)
        {
            _gainAt = now;
            _gain = VolumeGain();
        }
        if (_gain <= 1.001f) return;
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Math.Clamp(samples[i] * _gain, -1f, 1f);
    }

    float VolumeGain()
    {
        try
        {
            var volume = _device?.AudioEndpointVolume;
            if (volume == null || volume.HardwareSupport.HasFlag(EEndpointHardwareSupport.Volume)) return 1f;
            double db = Math.Clamp(volume.MasterVolumeLevel, -60f, 0f);
            return (float)Math.Pow(10, -db / 20);
        }
        catch { return 1f; /* the device went away */ }
    }

    // Keep sample time on the capture clock. Silence covers gaps where loopback sends nothing.
    void EmitWall(float[] samples, double wallNow)
    {
        float[]? gap = null;
        double gapStart = 0;
        double start;
        Action<float[], double>? cb;
        lock (_clockGate)
        {
            if (_stop || _onSamples == null || samples.Length == 0) return;
            cb = _onSamples;
            double emittedEnd = _emitted / 16000.0;
            double chunkStart = wallNow - samples.Length / 16000.0;
            if (chunkStart > emittedEnd + 0.02)
            {
                int n = (int)Math.Min((chunkStart - emittedEnd) * 16000.0, 16000);
                if (n > 0)
                {
                    gap = new float[n];
                    gapStart = emittedEnd;
                    _emitted += n;
                }
            }
            start = _emitted / 16000.0;
            _emitted += samples.Length;
        }
        if (gap != null) cb(gap, gapStart);
        cb(samples, start);
    }

    void PadSilence()
    {
        while (!_stop)
        {
            Thread.Sleep(30);
            float[]? gap = null;
            double start = 0;
            Action<float[], double>? cb = null;
            lock (_clockGate)
            {
                if (_stop || _clock == null || _onSamples == null) return;
                long due = (long)(_clock.Elapsed.TotalSeconds * 16000.0) - 480;
                long missing = due - _emitted;
                if (missing >= 800)
                {
                    int n = (int)Math.Min(missing, 1600);
                    gap = new float[n];
                    start = _emitted / 16000.0;
                    _emitted += n;
                    cb = _onSamples;
                }
            }
            if (gap != null && cb != null) cb(gap, start);
        }
    }

    static ReadOnlySpan<float> CollectionsMarshalSpan(List<float> list) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list);

    public void Stop() => _stop = true;

    public void Dispose()
    {
        _stop = true;
        try { _pad?.Join(800); } catch { /* already stopped */ }
        _pad = null;
        var capture = _capture;
        _capture = null;
        lock (_clockGate) { _onSamples = null; }
        if (capture == null) return;
        try { capture.StopRecording(); } catch { /* already stopped */ }
        try { capture.Dispose(); } catch { /* ignore */ }
        try { _device?.Dispose(); } catch { /* ignore */ }
        _device = null;
    }
}

internal sealed class FilePlayback : IAudioSource
{
    readonly float[] _samples;
    Thread? _thread;
    volatile bool _stop;

    public FilePlayback(string path)
    {
        _samples = PcmConvert.WavToMono16k(path);
    }

    public void Start(Action<float[], double> onSamples, Action? onEnded)
    {
        _thread = new Thread(() => Pump(onSamples, onEnded))
        {
            IsBackground = true,
            Name = "livesubtitle-file",
        };
        _thread.Start();
    }

    void Pump(Action<float[], double> onSamples, Action? onEnded)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        int emitted = 0;
        while (!_stop && emitted < _samples.Length)
        {
            int due = (int)(clock.Elapsed.TotalSeconds * 16000);
            if (due > _samples.Length) due = _samples.Length;
            if (due > emitted)
            {
                int n = due - emitted;
                var chunk = new float[n];
                Array.Copy(_samples, emitted, chunk, 0, n);
                double start = emitted / 16000.0;
                emitted = due;
                onSamples(chunk, start);
            }
            else Thread.Sleep(15);
        }
        if (!_stop) onEnded?.Invoke();
    }

    public void Dispose()
    {
        _stop = true;
        _thread?.Join(1000);
    }
}
