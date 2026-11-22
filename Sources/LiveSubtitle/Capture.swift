import AVFoundation
import AudioToolbox
import CoreAudio
import Foundation

/// 소리 입력 하나. 받은 소리를 targetFormat 으로 바꿔 onBuffer 로 넘긴다. 소리는 메모리에서만 흐르고 파일로 남기지 않는다.
protocol CaptureSource: AnyObject {
    func start(targetFormat: AVAudioFormat, onBuffer: @escaping (AVAudioPCMBuffer, Float) -> Void) throws
    func stop()
}

enum CaptureError: LocalizedError {
    case os(String, OSStatus)
    case format(String)
    case permission(String)

    var errorDescription: String? {
        switch self {
        case .os(let step, let code): return "\(step) 실패 (OSStatus \(code))"
        case .format(let what): return "소리 형식 오류: \(what)"
        case .permission(let what): return what
        }
    }
}

/// 한 덩어리 소리를 목표 형식으로 바꾼다. 실패하면 nil. level = 원본 RMS(소리 크기).
final class BufferConverter {
    private let converter: AVAudioConverter
    private let inFormat: AVAudioFormat
    private let outFormat: AVAudioFormat

    init(from inFormat: AVAudioFormat, to outFormat: AVAudioFormat) throws {
        guard let c = AVAudioConverter(from: inFormat, to: outFormat) else {
            throw CaptureError.format("\(inFormat) → \(outFormat)")
        }
        converter = c
        self.inFormat = inFormat
        self.outFormat = outFormat
    }

    func convert(_ input: AVAudioPCMBuffer) -> AVAudioPCMBuffer? {
        let ratio = outFormat.sampleRate / inFormat.sampleRate
        let capacity = AVAudioFrameCount(Double(input.frameLength) * ratio + 64)
        guard let out = AVAudioPCMBuffer(pcmFormat: outFormat, frameCapacity: capacity) else { return nil }
        var fed = false
        var error: NSError?
        converter.convert(to: out, error: &error) { _, status in
            if fed {
                status.pointee = .noDataNow
                return nil
            }
            fed = true
            status.pointee = .haveData
            return input
        }
        return (error == nil && out.frameLength > 0) ? out : nil
    }

    static func level(_ buffer: AVAudioPCMBuffer) -> Float {
        guard let data = buffer.floatChannelData, buffer.frameLength > 0 else { return 0 }
        let n = Int(buffer.frameLength)
        var sum: Float = 0
        for ch in 0..<Int(buffer.format.channelCount) {
            let p = data[ch]
            for i in 0..<n { sum += p[i] * p[i] }
        }
        return (sum / Float(n * max(1, Int(buffer.format.channelCount)))).squareRoot()
    }
}

/// 맥 전체 소리(모든 앱이 내는 소리)를 Core Audio 프로세스 탭으로 받는다(macOS 14.2+).
/// 처음 시작할 때 「시스템 오디오 녹음」 권한 창이 뜬다. 권한이 없으면 소리 대신 무음이 들어온다.
final class SystemAudioTap: CaptureSource {
    private var tapID = AudioObjectID(kAudioObjectUnknown)
    private var aggregateID = AudioObjectID(kAudioObjectUnknown)
    private var procID: AudioDeviceIOProcID?
    private let queue = DispatchQueue(label: "livesubtitle.tap", qos: .userInitiated)
    private var converter: BufferConverter?

    func start(targetFormat: AVAudioFormat, onBuffer: @escaping (AVAudioPCMBuffer, Float) -> Void) throws {
        let description = CATapDescription(stereoGlobalTapButExcludeProcesses: [])
        description.uuid = UUID()
        description.isPrivate = true
        description.muteBehavior = .unmuted
        var status = AudioHardwareCreateProcessTap(description, &tapID)
        guard status == noErr else { throw CaptureError.os("맥 소리 탭 만들기", status) }

        var asbd = AudioStreamBasicDescription()
        var size = UInt32(MemoryLayout<AudioStreamBasicDescription>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioTapPropertyFormat,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        status = AudioObjectGetPropertyData(tapID, &address, 0, nil, &size, &asbd)
        guard status == noErr else { stop(); throw CaptureError.os("탭 소리 형식 읽기", status) }
        guard let inFormat = AVAudioFormat(streamDescription: &asbd) else {
            stop(); throw CaptureError.format("탭 형식")
        }

        let outputUID = try Self.defaultOutputDeviceUID()
        let aggregate: [String: Any] = [
            kAudioAggregateDeviceNameKey: "LiveSubtitle Tap",
            kAudioAggregateDeviceUIDKey: UUID().uuidString,
            kAudioAggregateDeviceMainSubDeviceKey: outputUID,
            kAudioAggregateDeviceIsPrivateKey: true,
            kAudioAggregateDeviceIsStackedKey: false,
            kAudioAggregateDeviceTapAutoStartKey: true,
            kAudioAggregateDeviceSubDeviceListKey: [[kAudioSubDeviceUIDKey: outputUID]],
            kAudioAggregateDeviceTapListKey: [[kAudioSubTapDriftCompensationKey: true,
                                               kAudioSubTapUIDKey: description.uuid.uuidString]],
        ]
        status = AudioHardwareCreateAggregateDevice(aggregate as CFDictionary, &aggregateID)
        guard status == noErr else { stop(); throw CaptureError.os("소리 모음 장치 만들기", status) }

        let converter = try BufferConverter(from: inFormat, to: targetFormat)
        self.converter = converter
        status = AudioDeviceCreateIOProcIDWithBlock(&procID, aggregateID, queue) { _, inInputData, _, _, _ in
            guard let input = AVAudioPCMBuffer(pcmFormat: inFormat, bufferListNoCopy: inInputData, deallocator: nil) else { return }
            let level = BufferConverter.level(input)
            if let out = converter.convert(input) { onBuffer(out, level) }
        }
        guard status == noErr else { stop(); throw CaptureError.os("소리 받기 연결", status) }
        status = AudioDeviceStart(aggregateID, procID)
        guard status == noErr else { stop(); throw CaptureError.os("소리 받기 시작", status) }
    }

    func stop() {
        if let procID {
            AudioDeviceStop(aggregateID, procID)
            AudioDeviceDestroyIOProcID(aggregateID, procID)
            self.procID = nil
        }
        if aggregateID != kAudioObjectUnknown {
            AudioHardwareDestroyAggregateDevice(aggregateID)
            aggregateID = AudioObjectID(kAudioObjectUnknown)
        }
        if tapID != kAudioObjectUnknown {
            AudioHardwareDestroyProcessTap(tapID)
            tapID = AudioObjectID(kAudioObjectUnknown)
        }
        converter = nil
    }

    private static func defaultOutputDeviceUID() throws -> String {
        var deviceID = AudioObjectID(kAudioObjectUnknown)
        var size = UInt32(MemoryLayout<AudioObjectID>.size)
        var address = AudioObjectPropertyAddress(mSelector: kAudioHardwarePropertyDefaultSystemOutputDevice,
                                                 mScope: kAudioObjectPropertyScopeGlobal,
                                                 mElement: kAudioObjectPropertyElementMain)
        var status = AudioObjectGetPropertyData(AudioObjectID(kAudioObjectSystemObject), &address, 0, nil, &size, &deviceID)
        guard status == noErr else { throw CaptureError.os("기본 출력 장치 찾기", status) }
        var uid: Unmanaged<CFString>?
        size = UInt32(MemoryLayout<Unmanaged<CFString>?>.size)
        address.mSelector = kAudioDevicePropertyDeviceUID
        status = AudioObjectGetPropertyData(deviceID, &address, 0, nil, &size, &uid)
        guard status == noErr, let value = uid?.takeRetainedValue() else { throw CaptureError.os("출력 장치 UID 읽기", status) }
        return value as String
    }
}

/// 마이크 소리(예: 폰 스피커 소리를 맥 마이크로 받기). 처음에 마이크 권한 창이 뜬다.
final class MicCapture: CaptureSource {
    private let engine = AVAudioEngine()

    func start(targetFormat: AVAudioFormat, onBuffer: @escaping (AVAudioPCMBuffer, Float) -> Void) throws {
        let input = engine.inputNode
        let inFormat = input.outputFormat(forBus: 0)
        guard inFormat.sampleRate > 0 else { throw CaptureError.permission("마이크가 없거나 권한이 없습니다") }
        let converter = try BufferConverter(from: inFormat, to: targetFormat)
        input.installTap(onBus: 0, bufferSize: 4096, format: inFormat) { buffer, _ in
            let level = BufferConverter.level(buffer)
            if let out = converter.convert(buffer) { onBuffer(out, level) }
        }
        engine.prepare()
        try engine.start()
    }

    func stop() {
        engine.inputNode.removeTap(onBus: 0)
        engine.stop()
    }
}
