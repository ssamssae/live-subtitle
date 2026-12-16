using System.Diagnostics;
using System.Globalization;

namespace LiveSubtitle;

internal enum AudioSourceKind { Pc, Mic }

internal enum FailKind { Model, Mic, Audio, File, Generic }

internal sealed record CaptionLine(string En, string Ko);

internal sealed record SpeechJob(float[] Audio, double SpeechEnd, bool Final, float Rms);

internal sealed class SubtitleEngine : IDisposable
{
    readonly DispatcherQueue _ui;
    readonly string? _testFile;
    readonly bool _debug;
    readonly bool _test;
    CancellationTokenSource? _cts;
    Task? _worker;
    bool _disposed;

    string _status;
    bool _running;
    bool _busy;
    double _font = 30;
    AudioSourceKind _source = AudioSourceKind.Pc;
    List<CaptionLine> _lines = new();
    string _liveEn = "";
    string _liveKo = "";

    public SubtitleEngine(DispatcherQueue ui, string? testFile, bool debug)
    {
        _ui = ui;
        _testFile = testFile;
        _debug = debug;
        _test = testFile != null;
        _status = UiText.PressStart;
    }

    public event Action? Updated;
    public event Action? LineCommitted;
    public event Action? Finished;

    public bool Running => _running;
    public bool Busy => _busy;
    public string Status => _status;
    public double FontSize => _font;
    public AudioSourceKind Source => _source;
    public IReadOnlyList<CaptionLine> Lines => _lines;
    public string LiveEn => _liveEn;
    public string LiveKo => _liveKo;
    public int ExitCode { get; private set; }

    public void Toggle()
    {
        if (_busy) return;
        if (_running) Stop();
        else Start();
    }

    public void Start()
    {
        if (_busy || _running) return;
        if (_worker is { IsCompleted: false }) return;
        SetBusy(true);
        var kind = _source;
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _worker = Task.Run(() => Run(kind, token));
    }

    public void Stop()
    {
        if (!_running && !_busy) return;
        SetBusy(true);
        try { _cts?.Cancel(); } catch { /* already disposed */ }
    }

    public void SetSource(AudioSourceKind kind)
    {
        if (_running || _busy) return;
        Ui(() =>
        {
            _source = kind;
            Updated?.Invoke();
        });
    }

    public void SetFont(double size)
    {
        var next = Math.Clamp(size, 16, 72);
        Ui(() =>
        {
            _font = next;
            Updated?.Invoke();
        });
    }

    void Run(AudioSourceKind kind, CancellationToken ct)
    {
        IAudioSource? audio = null;
        WhisperSpeech? whisper = null;
        QwenTranslator? translator = null;
        var failed = false;
        var finals = 0;
        var delays = new List<double>();
        var overrun = 0;
        var skipped = 0;
        var clock = new Stopwatch();
        try
        {
            SetStatus(UiText.Preparing);
            whisper = LoadModel("speech", () => WhisperSpeech.Load(ModelStore.EnsureAsync(ModelCatalog.Speech, Progress(ModelCatalog.Speech), ct).GetAwaiter().GetResult()));
            translator = LoadModel("translation", () => QwenTranslator.Load(ModelStore.EnsureAsync(ModelCatalog.Translation, Progress(ModelCatalog.Translation), ct).GetAwaiter().GetResult()));
            if (_test || _debug) Log.Write("mem_start " + Mem());
            audio = OpenSource(kind);
            var vad = new Vad();
            var queue = new AudioQueue();
            var ended = 0;
            clock.Start();
            audio.Start(
                (samples, start) => queue.Add(samples, start, ref overrun),
                () => Interlocked.Exchange(ref ended, 1));
            Ui(() =>
            {
                _running = true;
                _busy = false;
                _lines = new List<CaptionLine>();
                _liveEn = "";
                _liveKo = "";
                _status = kind == AudioSourceKind.Mic ? UiText.ListeningMic : UiText.ListeningPc;
                Updated?.Invoke();
            });
            LiveCache? cache = null;
            var lastBeat = TimeSpan.Zero;
            var lastMem = TimeSpan.Zero;
            var lastSound = DateTime.UtcNow;
            var quietShown = false;
            var jobs = new List<SpeechJob>();
            var flushed = false;
            while (!ct.IsCancellationRequested)
            {
                var pulled = false;
                while (queue.Take(out var samples, out var start))
                {
                    pulled = true;
                    float rms = Rms(samples);
                    if (rms > 0.002f) lastSound = DateTime.UtcNow;
                    vad.Add(samples, start, jobs);
                }
                if (Volatile.Read(ref ended) == 1 && !flushed)
                {
                    vad.Flush(jobs);
                    flushed = true;
                    pulled = true;
                }

                var hasFinal = false;
                foreach (var job in jobs)
                    if (job.Final) hasFinal = true;
                if (hasFinal)
                {
                    var droppedLive = false;
                    foreach (var job in jobs)
                        if (!job.Final) droppedLive = true;
                    if (droppedLive && (_test || _debug)) Log.Write("skip_live_for_final");
                    foreach (var job in jobs)
                    {
                        if (!job.Final || ct.IsCancellationRequested) continue;
                        Handle(job, whisper, translator, cache, clock, delays, ref finals, ref skipped, ref cache, ct);
                    }
                }
                else if (jobs.Count > 0 && queue.Count == 0 && !flushed)
                {
                    var live = jobs[^1];
                    Handle(live, whisper, translator, cache, clock, delays, ref finals, ref skipped, ref cache, ct);
                }
                jobs.Clear();

                if (flushed && queue.Count == 0)
                    break;
                if (!pulled)
                {
                    if (!_test && clock.Elapsed.TotalSeconds > 2)
                    {
                        var silent = DateTime.UtcNow - lastSound > TimeSpan.FromSeconds(12);
                        if (silent && !quietShown)
                        {
                            quietShown = true;
                            SetStatus(kind == AudioSourceKind.Mic ? UiText.QuietMic : UiText.QuietPc);
                        }
                        else if (!silent && quietShown)
                        {
                            quietShown = false;
                            SetStatus(kind == AudioSourceKind.Mic ? UiText.ListeningMic : UiText.ListeningPc);
                        }
                    }
                    Thread.Sleep(15);
                }

                if (_test && clock.Elapsed - lastBeat > TimeSpan.FromSeconds(30))
                {
                    lastBeat = clock.Elapsed;
                    Log.Write(string.Create(CultureInfo.InvariantCulture, $"heartbeat t={clock.Elapsed.TotalSeconds:0.0} queue={queue.Count} overrun={overrun}"));
                }
                if (_test && clock.Elapsed - lastMem > TimeSpan.FromSeconds(60))
                {
                    lastMem = clock.Elapsed;
                    Log.Write("mem_sample " + Mem());
                }
            }
        }
        catch (OperationCanceledException)
        {
            // stop or close
        }
        catch (ModelException)
        {
            failed = true;
            SetFail(FailKind.Model);
        }
        catch (InvalidDataException)
        {
            failed = true;
            SetFail(FailKind.File);
        }
        catch (Exception ex)
        {
            failed = true;
            Log.Write("start_failed_type=" + ex.GetType().Name);
            SetFail(_testFile == null && kind == AudioSourceKind.Mic ? FailKind.Mic : _testFile != null ? FailKind.File : FailKind.Audio);
        }
        finally
        {
            try { audio?.Dispose(); } catch { /* closed */ }
            try { whisper?.Dispose(); } catch { /* closed */ }
            try { translator?.Dispose(); } catch { /* closed */ }
            if (_test || _debug)
            {
                Log.Write("mem_end " + Mem());
                Log.Write(string.Create(CultureInfo.InvariantCulture, $"audio_overrun={overrun} skipped_quiet={skipped}"));
                if (delays.Count > 0)
                {
                    var ordered = delays.ToArray();
                    Array.Sort(ordered);
                    double median = ordered.Length % 2 == 1
                        ? ordered[ordered.Length / 2]
                        : 0.5 * (ordered[ordered.Length / 2 - 1] + ordered[ordered.Length / 2]);
                    Log.Write(string.Create(CultureInfo.InvariantCulture, $"latency_count={ordered.Length} median_s={median:0.000} max_s={ordered[^1]:0.000}"));
                }
                else Log.Write("latency_count=0");
            }
            if (failed) ExitCode = 1;
            else if (_test) ExitCode = finals > 0 ? 0 : 3;
            Ui(() =>
            {
                _running = false;
                _busy = false;
                if (!failed && !_test) _status = UiText.Stopped;
                Updated?.Invoke();
                Finished?.Invoke();
            });
        }
    }

    bool Handle(SpeechJob job, WhisperSpeech whisper, QwenTranslator translator, LiveCache? incoming, Stopwatch clock, List<double> delays, ref int finals, ref int skipped, ref LiveCache? cache, CancellationToken ct)
    {
        cache = incoming;
        if (job.Final && (_test || _debug))
        {
            double audioS = job.Audio.Length / 16000.0;
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"segment end_s={job.SpeechEnd:0.000} audio_s={audioS:0.000} rms={job.Rms:0.0000}"));
        }
        var started = clock.Elapsed.TotalSeconds;
        var wait = started - job.SpeechEnd;
        Transcript transcript;
        double transcribeS = 0;
        if (job.Final && cache != null && Math.Abs(cache.SpeechEnd - job.SpeechEnd) < 0.02 && cache.En.Length > 0)
            transcript = new Transcript(cache.En, cache.NoSpeech);
        else
        {
            var sw = Stopwatch.StartNew();
            transcript = whisper.Transcribe(job.Audio, ct);
            transcribeS = sw.Elapsed.TotalSeconds;
        }

        if (Junk(transcript, job))
        {
            skipped++;
            if (_debug) Log.Write("skip_quiet");
            if (job.Final)
            {
                cache = null;
                Ui(() => { _liveEn = ""; _liveKo = ""; Updated?.Invoke(); });
            }
            return true;
        }

        if (!job.Final)
        {
            string? ko = null;
            var full = transcript.Text.Length <= 220;
            if (transcript.Text.Length >= 12)
            {
                var piece = full ? transcript.Text : transcript.Text[^220..];
                ko = SafeTranslate(translator, piece, ct);
            }
            cache = new LiveCache(job.SpeechEnd, transcript.Text, transcript.NoSpeech, ko, full && ko != null);
            var showKo = ko ?? "";
            Ui(() => { _liveEn = transcript.Text; _liveKo = showKo; Updated?.Invoke(); });
            if (_debug) Log.Write("live en=" + transcript.Text + " | ko=" + showKo);
            return true;
        }

        string? korean = null;
        double translateS = 0;
        if (cache != null && cache.En == transcript.Text && cache.KoIsFull && !string.IsNullOrWhiteSpace(cache.Ko))
            korean = cache.Ko;
        else
        {
            var sw = Stopwatch.StartNew();
            korean = SafeTranslate(translator, transcript.Text, ct);
            translateS = sw.Elapsed.TotalSeconds;
        }
        cache = null;
        if (string.IsNullOrWhiteSpace(korean))
        {
            if (_debug) Log.Write("translate_empty");
            Ui(() => { _liveEn = ""; _liveKo = ""; Updated?.Invoke(); });
            return true;
        }
        var delay = clock.Elapsed.TotalSeconds - job.SpeechEnd;
        if (_test) delays.Add(delay);
        finals++;
        var en = transcript.Text;
        var koFinal = korean;
        Ui(() =>
        {
            var next = new List<CaptionLine>(_lines) { new(en, koFinal) };
            while (next.Count > 5) next.RemoveAt(0);
            _lines = next;
            _liveEn = "";
            _liveKo = "";
            Updated?.Invoke();
            LineCommitted?.Invoke();
        });
        if (_test || _debug)
            Log.Write(string.Create(CultureInfo.InvariantCulture, $"final wait_s={wait:0.000} transcribe_s={transcribeS:0.000} translate_s={translateS:0.000} delay_s={delay:0.000} en={en} | ko={koFinal}"));
        return true;
    }

    static T LoadModel<T>(string name, Func<T> load)
    {
        try { return load(); }
        catch (ModelException) { throw; }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Write("model_open=" + name + " " + ex.GetType().Name);
            throw new ModelException(ModelError.Open);
        }
    }

    static string? SafeTranslate(QwenTranslator translator, string text, CancellationToken ct)
    {
        try { return translator.Translate(text, ct); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            Log.Write("translate_error=" + ex.GetType().Name);
            return null;
        }
    }

    static bool Junk(Transcript transcript, SpeechJob job)
    {
        var text = transcript.Text.Trim();
        if (text.Length == 0) return true;
        if (transcript.NoSpeech >= 0.6f) return true;
        if (job.Rms < 0.0025f) return true;
        if (BracketOnly(text)) return true;
        var n = text.ToLowerInvariant();
        string[] exact =
        [
            "you", "you.", "thanks for watching.", "thank you for watching.",
            "thanks for watching", "thank you for watching", "[music]", "[applause]", "music", "...",
        ];
        foreach (var item in exact)
            if (n == item) return true;
        if (n.Contains("thanks for watching", StringComparison.Ordinal)) return true;
        if (n.Contains("subtitles by", StringComparison.Ordinal)) return true;
        if (n.Contains("amara.org", StringComparison.Ordinal)) return true;
        double seconds = job.Audio.Length / 16000.0;
        if (seconds < 0.45 && n.Length < 8) return true;
        return false;
    }

    static bool BracketOnly(string text)
    {
        int i = 0;
        var saw = false;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            if (i >= text.Length) break;
            char open = text[i];
            char close = open == '[' ? ']' : open == '(' ? ')' : '\0';
            if (close == '\0') return false;
            int j = text.IndexOf(close, i + 1);
            if (j <= i + 1) return false;
            saw = true;
            i = j + 1;
        }
        return saw;
    }

    IAudioSource OpenSource(AudioSourceKind kind)
    {
        if (_testFile != null) return new FilePlayback(_testFile);
        return new WasapiSource(loopback: kind == AudioSourceKind.Pc);
    }

    Action<long, long> Progress(ModelFile spec)
    {
        long lastMb = -1;
        return (got, total) =>
        {
            var label = UiText.Download(spec.LabelKo, spec.LabelEn, ModelStore.Mb(got), total > 0 ? ModelStore.Mb(total) : "?");
            SetStatus(label);
            var mb = got / (1024 * 1024);
            if ((_test || _debug) && mb != lastMb)
            {
                lastMb = mb;
                Log.Write("download " + spec.LabelEn + " " + ModelStore.Mb(got) + "/" + ModelStore.Mb(Math.Max(total, got)));
            }
        };
    }

    void SetFail(FailKind kind)
    {
        var text = kind switch
        {
            FailKind.Model => UiText.FailModel,
            FailKind.Mic => UiText.FailMic,
            FailKind.Audio => UiText.FailAudio,
            FailKind.File => UiText.FailFile,
            _ => UiText.FailGeneric,
        };
        SetStatus(text);
        Log.Write("start_failed=" + kind);
    }

    static string Mem()
    {
        var p = Process.GetCurrentProcess();
        p.Refresh();
        return string.Create(CultureInfo.InvariantCulture, $"ws_mb={p.WorkingSet64 / 1048576d:0.0} private_mb={p.PrivateMemorySize64 / 1048576d:0.0}");
    }

    static float Rms(ReadOnlySpan<float> samples)
    {
        if (samples.Length == 0) return 0;
        double sum = 0;
        for (int i = 0; i < samples.Length; i++) sum += samples[i] * samples[i];
        return (float)Math.Sqrt(sum / samples.Length);
    }

    void SetStatus(string status) => Ui(() =>
    {
        _status = status;
        Updated?.Invoke();
    });

    void SetBusy(bool busy) => Ui(() =>
    {
        _busy = busy;
        Updated?.Invoke();
    });

    void Ui(Action action)
    {
        try { _ui.Run(action); }
        catch { /* window already closed */ }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _worker?.Wait(8000); } catch { /* ignore */ }
        _cts?.Dispose();
    }

    sealed record LiveCache(double SpeechEnd, string En, float NoSpeech, string? Ko, bool KoIsFull);

    sealed class AudioQueue
    {
        readonly object _gate = new();
        readonly List<float> _samples = new();
        double _start;
        bool _has;
        public int Count { get { lock (_gate) return _samples.Count; } }

        public void Add(float[] chunk, double start, ref int overrun)
        {
            lock (_gate)
            {
                if (!_has)
                {
                    _start = start;
                    _has = true;
                }
                _samples.AddRange(chunk);
                const int cap = 16000 * 30;
                if (_samples.Count > cap)
                {
                    int drop = 16000;
                    _samples.RemoveRange(0, drop);
                    _start += 1;
                    overrun++;
                }
            }
        }

        public bool Take(out float[] samples, out double start)
        {
            lock (_gate)
            {
                if (_samples.Count == 0)
                {
                    samples = Array.Empty<float>();
                    start = 0;
                    _has = false;
                    return false;
                }
                samples = _samples.ToArray();
                start = _start;
                _samples.Clear();
                _has = false;
                return true;
            }
        }
    }

    sealed class Vad
    {
        const int Rate = 16000;
        const int Frame = 320;
        const float Floor = 0.0018f;
        readonly List<float> _hold = new();
        double _holdTime;
        bool _holdTimed;
        readonly List<float> _seg = new();
        double _segStart;
        bool _open;
        int _voicedRun;
        int _unvoicedRun;
        int _frames;
        double _lastVoicedEnd;
        double _lastLiveEmit = -999;
        float _noise = 0.0008f;
        readonly Queue<float> _recent = new();
        SpeechJob? _pendingLive;
        readonly Queue<SpeechJob> _finals = new();

        public void Add(float[] samples, double start, List<SpeechJob> sink)
        {
            if (!_holdTimed)
            {
                _holdTime = start;
                _holdTimed = true;
            }
            _hold.AddRange(samples);
            Consume(false);
            Drain(sink);
        }

        public void Flush(List<SpeechJob> sink)
        {
            if (_open) Close();
            _hold.Clear();
            _holdTimed = false;
            Drain(sink);
        }

        void Consume(bool flushAll)
        {
            int offset = 0;
            while (_hold.Count - offset >= Frame)
            {
                FrameIn(offset, _holdTime + offset / (double)Rate);
                offset += Frame;
            }
            if (offset > 0)
            {
                _hold.RemoveRange(0, offset);
                _holdTime += offset / (double)Rate;
            }
            if (flushAll && _open) Close();
        }

        void FrameIn(int offset, double frameStart)
        {
            float rms = RmsAt(offset);
            float thresh = Math.Max(Floor, _noise * 3.2f);
            bool voice = rms >= thresh;
            // Learn the floor from quiet frames only. Speech frames while closed were raising the gate.
            if (!_open && !voice) _noise = _noise * 0.96f + rms * 0.04f;
            Append(offset, frameStart);
            if (!_open)
            {
                _recent.Clear();
                TrimPreroll();
                if (voice) _voicedRun++; else _voicedRun = 0;
                if (_voicedRun >= 4)
                {
                    _open = true;
                    _unvoicedRun = 0;
                    _frames = Math.Max(1, _seg.Count / Frame);
                    _lastVoicedEnd = frameStart + Frame / (double)Rate;
                    _lastLiveEmit = _lastVoicedEnd;
                }
                return;
            }
            _frames++;
            _recent.Enqueue(rms);
            if (_recent.Count > 50) _recent.Dequeue();
            if (voice)
            {
                _unvoicedRun = 0;
                _lastVoicedEnd = frameStart + Frame / (double)Rate;
            }
            else _unvoicedRun++;
            if (SteadyNoise())
            {
                float sum = 0;
                foreach (var value in _recent) sum += value;
                _noise = _recent.Count == 0 ? rms : sum / _recent.Count;
                DiscardOpen();
                return;
            }
            if (_unvoicedRun >= 30 || _frames >= 18 * 50) Close();
            else MaybeLive();
        }

        bool SteadyNoise()
        {
            if (_recent.Count < 50) return false;
            float min = float.MaxValue;
            float max = 0;
            foreach (var value in _recent)
            {
                if (value < min) min = value;
                if (value > max) max = value;
            }
            if (min < 1e-8f) min = 1e-8f;
            return max / min < 1.6f;
        }

        void DiscardOpen()
        {
            _open = false;
            _voicedRun = 0;
            _unvoicedRun = 0;
            _frames = 0;
            _pendingLive = null;
            _seg.Clear();
            _recent.Clear();
        }

        void Append(int offset, double frameStart)
        {
            if (_seg.Count == 0) _segStart = frameStart;
            for (int i = 0; i < Frame; i++) _seg.Add(_hold[offset + i]);
        }

        void TrimPreroll()
        {
            int max = 10 * Frame;
            if (_seg.Count <= max) return;
            int drop = _seg.Count - max;
            _seg.RemoveRange(0, drop);
            _segStart += drop / (double)Rate;
        }

        void MaybeLive()
        {
            if (_lastVoicedEnd - _segStart < 0.8) return;
            if (_lastVoicedEnd - _lastLiveEmit < 0.8) return;
            int keep = (int)Math.Round((_lastVoicedEnd - _segStart) * Rate) + 4 * Frame;
            if (keep > _seg.Count) keep = _seg.Count;
            if (keep < Rate / 2) return;
            var audio = _seg.GetRange(0, keep).ToArray();
            _pendingLive = new SpeechJob(audio, _lastVoicedEnd, false, Rms(audio));
            _lastLiveEmit = _lastVoicedEnd;
        }

        void Close()
        {
            _open = false;
            _voicedRun = 0;
            _unvoicedRun = 0;
            _frames = 0;
            _recent.Clear();
            double voiced = _lastVoicedEnd - _segStart;
            if (voiced >= 0.45 && _seg.Count > Frame)
            {
                int keep = (int)Math.Round((_lastVoicedEnd - _segStart) * Rate) + 8 * Frame;
                if (keep > _seg.Count) keep = _seg.Count;
                if (keep > Frame)
                {
                    var audio = _seg.GetRange(0, keep).ToArray();
                    _pendingLive = null;
                    _finals.Enqueue(new SpeechJob(audio, _lastVoicedEnd, true, Rms(audio)));
                }
            }
            _seg.Clear();
        }

        void Drain(List<SpeechJob> sink)
        {
            if (_finals.Count > 0)
            {
                _pendingLive = null;
                while (_finals.Count > 0) sink.Add(_finals.Dequeue());
                return;
            }
            if (_pendingLive != null)
            {
                sink.Add(_pendingLive);
                _pendingLive = null;
            }
        }

        float RmsAt(int offset)
        {
            double sum = 0;
            for (int i = 0; i < Frame; i++)
            {
                float s = _hold[offset + i];
                sum += s * s;
            }
            return (float)Math.Sqrt(sum / Frame);
        }

        static float Rms(float[] samples)
        {
            double sum = 0;
            for (int i = 0; i < samples.Length; i++) sum += samples[i] * samples[i];
            return samples.Length == 0 ? 0 : (float)Math.Sqrt(sum / samples.Length);
        }
    }
}

internal sealed class DispatcherQueue
{
    readonly System.Windows.Threading.Dispatcher _dispatcher;
    public DispatcherQueue(System.Windows.Threading.Dispatcher dispatcher) => _dispatcher = dispatcher;

    public void Run(Action action)
    {
        if (_dispatcher.HasShutdownStarted) return;
        if (_dispatcher.CheckAccess()) action();
        else _dispatcher.InvokeAsync(action);
    }
}
