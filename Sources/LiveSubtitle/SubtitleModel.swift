import AVFoundation
import Foundation
import Speech
import Translation

/// 소리 → 기기 안 영어 받아쓰기(SpeechTranscriber) → 기기 안 번역(Translation) → 자막 상태.
/// 클라우드·유료 API 를 부르지 않는다. 소리·자막은 메모리에만 있고 파일로 남기지 않는다.
@MainActor
final class SubtitleModel: ObservableObject {
    enum Source: String, CaseIterable, Identifiable {
        case system = "맥 소리"
        case mic = "마이크"
        var id: String { rawValue }
    }

    @Published var source: Source = .system
    @Published private(set) var running = false
    @Published private(set) var busy = false
    /// 확정된 문장 한 개 = 영어 원문 + 한국어 번역. 최근 것이 맨 끝.
    struct Line: Identifiable {
        let id = UUID()
        let en: String
        var ko: String
    }
    /// 화면에 쌓아 두는 확정 문장 수(영어 한 줄 + 한국어 한 줄씩 5문장).
    static let maxLines = 5
    @Published private(set) var lines: [Line] = []
    @Published private(set) var koLive = ""              // 말하는 중인 문장의 임시 번역
    @Published private(set) var enText = ""              // 말하는 중인 문장의 영어
    @Published private(set) var status = "▶ 를 누르면 시작합니다"
    @Published var fontSize: Double = UserDefaults.standard.object(forKey: "fontSize") as? Double ?? 30 {
        didSet { UserDefaults.standard.set(fontSize, forKey: "fontSize") }
    }

    private let english = Locale(identifier: "en-US")
    private var capture: CaptureSource?
    private var analyzer: SpeechAnalyzer?
    private var continuation: AsyncStream<AnalyzerInput>.Continuation?
    private var resultsTask: Task<Void, Never>?
    private var translation: TranslationSession?
    private var liveTask: Task<Void, Never>?
    private var liveRequestedAt = Date.distantPast
    private var pendingLive: (String, Double)?
    private var liveTimer: Task<Void, Never>?
    private let liveInterval: TimeInterval = 0.8
    private var liveInFlight = false
    private var generation = 0
    private var startedAt = Date()
    private var lastSound = Date()
    private var silenceTimer: Timer?
    private let debug = ProcessInfo.processInfo.arguments.contains("--debug")
    var testFile: URL? = {
        let args = ProcessInfo.processInfo.arguments
        guard let i = args.firstIndex(of: "--test-file"), i + 1 < args.count else { return nil }
        return URL(fileURLWithPath: args[i + 1])
    }()

    func toggle() {
        guard !busy else { return }
        running ? stop() : start()
    }

    func start() {
        busy = true
        Task { await startAsync() }
    }

    func stop() {
        busy = true
        Task { await stopAsync() }
    }

    private func startAsync() async {
        defer { busy = false }
        status = "준비 중…"
        do {
            let transcriber = SpeechTranscriber(locale: english, transcriptionOptions: [],
                                                reportingOptions: [.volatileResults, .fastResults], attributeOptions: [])
            if let request = try await AssetInventory.assetInstallationRequest(supporting: [transcriber]) {
                status = "영어 인식 모델 내려받는 중… (처음 한 번)"
                try await request.downloadAndInstall()
            }
            guard let session = await installedTranslationSession() else {
                status = "번역 언어팩(영어→한국어)이 없습니다 — 시스템 설정 > 일반 > 언어 및 지역 > 번역 언어에서 내려받으세요"
                return
            }
            guard let format = await SpeechAnalyzer.bestAvailableAudioFormat(compatibleWith: [transcriber]) else {
                status = "인식 소리 형식을 못 찾았습니다"
                return
            }
            if source == .mic, testFile == nil {
                let granted = await AVCaptureDevice.requestAccess(for: .audio)
                guard granted else {
                    status = "마이크 권한이 없습니다 — 시스템 설정 > 개인정보 보호 및 보안 > 마이크에서 켜 주세요"
                    return
                }
            }
            translation = session
            let (stream, continuation) = AsyncStream<AnalyzerInput>.makeStream()
            self.continuation = continuation
            let analyzer = SpeechAnalyzer(modules: [transcriber])
            self.analyzer = analyzer
            generation += 1
            lines = []
            koLive = ""
            enText = ""
            resultsTask = Task { [weak self] in
                do {
                    for try await result in transcriber.results {
                        await self?.handle(result)
                    }
                } catch {
                    await self?.report("받아쓰기 오류: \(error.localizedDescription)")
                }
            }
            try await analyzer.start(inputSequence: stream)

            let source: CaptureSource
            if let file = testFile {
                source = FilePlayback(url: file)
            } else {
                source = self.source == .system ? SystemAudioTap() : MicCapture()
            }
            startedAt = Date()
            lastSound = Date()
            try source.start(targetFormat: format) { [weak self] buffer, level in
                continuation.yield(AnalyzerInput(buffer: buffer))
                if level > 0.0005 {
                    Task { @MainActor in self?.lastSound = Date() }
                }
            }
            capture = source
            running = true
            status = self.source == .system ? "듣는 중 — 맥 소리" : "듣는 중 — 마이크"
            log("start source=\(testFile != nil ? "file" : self.source.rawValue)")
            silenceTimer = Timer.scheduledTimer(withTimeInterval: 2, repeats: true) { [weak self] _ in
                Task { @MainActor in self?.checkSilence() }
            }
        } catch {
            status = "시작 못 함: \(error.localizedDescription)"
            await teardown()
        }
    }

    /// 깔린 영어→한국어 번역 언어팩으로 세션을 연다. 앱으로 띄우면 「en」이 명령줄과 다르게 풀려 notInstalled 가 난 적이
    /// 있다(11/22 실측) — 후보 조합을 차례로 실제 번역해 보고 되는 첫 조합을 쓴다. 네트워크 내려받기는 하지 않는다.
    private func installedTranslationSession() async -> TranslationSession? {
        for source in ["en-US", "en", "en-GB"] {
            for target in ["ko-KR", "ko"] {
                let from = Locale.Language(identifier: source), to = Locale.Language(identifier: target)
                let availability = await LanguageAvailability().status(from: from, to: to)
                let session = TranslationSession(installedSource: from, target: to)
                do {
                    _ = try await session.translate("Hello.")
                    log("translation pair \(source)->\(target) availability=\(availability) ok")
                    return session
                } catch {
                    log("translation pair \(source)->\(target) availability=\(availability) error=\(error)")
                }
            }
        }
        return nil
    }

    private func stopAsync() async {
        defer { busy = false }
        await teardown()
        status = "멈춤 — ▶ 를 누르면 다시 시작합니다"
    }

    private func teardown() async {
        silenceTimer?.invalidate()
        silenceTimer = nil
        capture?.stop()
        capture = nil
        continuation?.finish()
        continuation = nil
        if let analyzer {
            try? await analyzer.finalizeAndFinishThroughEndOfInput()
        }
        analyzer = nil
        resultsTask?.cancel()
        resultsTask = nil
        liveTask?.cancel()
        liveTask = nil
        liveTimer?.cancel()
        liveTimer = nil
        pendingLive = nil
        translation = nil
        running = false
    }

    private func checkSilence() {
        guard running, testFile == nil else { return }
        let quiet = Date().timeIntervalSince(lastSound)
        if quiet > 12 {
            status = source == .system
                ? "소리가 안 들어옵니다 — 영상이 재생 중인지, 시스템 설정 > 개인정보 보호 및 보안 > 화면 및 시스템 오디오 녹음에서 「실시간 자막」이 켜져 있는지 확인하세요"
                : "마이크에 소리가 안 들어옵니다"
        } else if status.hasPrefix("소리가 안") || status.hasPrefix("마이크에 소리") {
            status = source == .system ? "듣는 중 — 맥 소리" : "듣는 중 — 마이크"
        }
    }

    private func handle(_ result: SpeechTranscriber.Result) async {
        let text = String(result.text.characters).trimmingCharacters(in: .whitespacesAndNewlines)
        let audioEnd = result.range.end.seconds
        if result.isFinal {
            generation += 1
            liveTask?.cancel()
            liveTimer?.cancel()
            liveTimer = nil
            pendingLive = nil
            guard !text.isEmpty, let translation else { return }
            do {
                let korean = try await translation.translate(text).targetText
                // 확정 문장은 쌓인 목록으로 옮기고, 말하는 중 칸은 비운다.
                koLive = ""
                enText = ""
                let line = Line(en: text, ko: korean)
                lines.append(line)
                if lines.count > Self.maxLines { lines.removeFirst(lines.count - Self.maxLines) }
                log("final \(lagText(audioEnd))en=\(text) | ko=\(korean)")
            } catch {
                log("translate error \(error)")
            }
        } else {
            enText = text
            scheduleLiveTranslation(text, audioEnd: audioEnd)
        }
    }

    /// 말이 길게 이어지면 문장이 끝나기 전에도 0.8초마다 마지막 부분을 임시 번역해 보여 준다.
    /// 받아쓰기 결과는 몰려서 오므로, 간격 안에 온 것은 버리지 않고 간격이 끝날 때 가장 최신 글로 번역한다.
    /// 번역은 한 번에 하나만 돌린다 — 긴 글은 번역이 간격보다 오래 걸려, 새 요청이 앞 요청을 취소하면 아무것도 안 뜬다(11/22 실측).
    private func scheduleLiveTranslation(_ text: String, audioEnd: Double) {
        guard text.count >= 12 else { return }
        pendingLive = (text, audioEnd)
        armLiveTranslation()
    }

    private func armLiveTranslation() {
        guard pendingLive != nil, !liveInFlight, liveTimer == nil else { return }
        let wait = liveInterval - Date().timeIntervalSince(liveRequestedAt)
        if wait <= 0 {
            fireLiveTranslation()
            return
        }
        liveTimer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(wait))
            guard !Task.isCancelled else { return }
            await MainActor.run {
                self?.liveTimer = nil
                self?.armLiveTranslation()
            }
        }
    }

    private func fireLiveTranslation() {
        guard let (text, audioEnd) = pendingLive, let translation else { return }
        pendingLive = nil
        liveRequestedAt = Date()
        liveInFlight = true
        let tail = String(text.suffix(220))
        let myGeneration = generation
        liveTask = Task { [weak self] in
            let korean = try? await translation.translate(tail).targetText
            await MainActor.run {
                guard let self else { return }
                self.liveInFlight = false
                if let korean, self.generation == myGeneration {
                    self.koLive = korean
                    self.log("live \(self.lagText(audioEnd))ko=\(korean)")
                }
                self.armLiveTranslation()
            }
        }
    }

    /// 지연 = 지금 − (그 말이 끝난 소리 시각). 소리 시계가 벽시계와 같은 파일 시험에서만 맞다.
    /// 맥 소리 탭은 조용할 때 소리 덩어리를 안 보내 소리 시계가 뒤처지므로, 그때는 로그의 벽시계로 따로 잰다.
    private func lagText(_ audioEnd: Double) -> String {
        guard testFile != nil else { return "" }
        return String(format: "delay=%.2fs ", Date().timeIntervalSince(startedAt) - audioEnd)
    }

    private func report(_ message: String) {
        status = message
        log(message)
    }

    private func log(_ message: String) {
        guard debug else { return }
        let t = String(format: "%.2f", Date().timeIntervalSince(startedAt))
        let wall = String(format: "%.3f", Date().timeIntervalSince1970)
        print("[t=\(t) wall=\(wall)] \(message)")
        fflush(stdout)
    }
}

/// 시험용(--test-file): 소리 파일을 실제 속도로 흘려 실시간 입력처럼 넣는다. 기본 동작에는 쓰지 않는다.
final class FilePlayback: CaptureSource {
    private let url: URL
    private var timer: DispatchSourceTimer?

    init(url: URL) { self.url = url }

    func start(targetFormat: AVAudioFormat, onBuffer: @escaping (AVAudioPCMBuffer, Float) -> Void) throws {
        let file = try AVAudioFile(forReading: url)
        let converter = try BufferConverter(from: file.processingFormat, to: targetFormat)
        let chunk = AVAudioFrameCount(file.processingFormat.sampleRate / 10)   // 0.1초씩
        let timer = DispatchSource.makeTimerSource(queue: DispatchQueue(label: "livesubtitle.file"))
        timer.schedule(deadline: .now(), repeating: 0.1)
        timer.setEventHandler { [weak self] in
            guard let buffer = AVAudioPCMBuffer(pcmFormat: file.processingFormat, frameCapacity: chunk) else { return }
            do { try file.read(into: buffer, frameCount: chunk) } catch { self?.stop(); return }
            if buffer.frameLength == 0 { self?.stop(); return }
            if let out = converter.convert(buffer) { onBuffer(out, BufferConverter.level(buffer)) }
        }
        self.timer = timer
        timer.resume()
    }

    func stop() {
        timer?.cancel()
        timer = nil
    }
}
