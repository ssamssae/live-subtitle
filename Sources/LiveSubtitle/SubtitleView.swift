import SwiftUI

/// 늘 위에 뜨는 반투명 자막 창. 최근 확정 문장 5개를 「영어 한 줄 + 한국어 한 줄」씩 쌓고(오래된 것일수록 흐리게),
/// 지금 말하는 문장은 맨 아래에 같은 모양으로 붙인다. 아래 줄에 소리 선택·시작/멈춤·글자 크기.
struct SubtitleView: View {
    @ObservedObject var model: SubtitleModel
    @State private var hovering = false

    var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            Spacer(minLength: 0)
            ForEach(Array(model.lines.enumerated()), id: \.element.id) { index, line in
                let age = model.lines.count - 1 - index + (isSpeaking ? 1 : 0)   // 0 = 가장 최근
                pair(en: line.en, ko: line.ko, brightness: max(0.45, 1 - Double(age) * 0.12), live: false)
            }
            if isSpeaking {
                pair(en: model.enText, ko: model.koLive.isEmpty ? "…" : model.koLive, brightness: 1, live: true)
            }
            controls
        }
        .padding(.horizontal, 18)
        .padding(.vertical, 12)
        .frame(minWidth: 420, maxWidth: .infinity, minHeight: 150, maxHeight: .infinity, alignment: .bottomLeading)
        .clipped()
        .background(RoundedRectangle(cornerRadius: 14).fill(Color.black.opacity(0.62)))
        .onHover { hovering = $0 }
    }

    private var isSpeaking: Bool { !model.enText.isEmpty || !model.koLive.isEmpty }

    /// 문장 한 개 = 위에 영어(작게), 아래에 한국어(크게). 말하는 중인 문장의 한국어는 아직 임시라 살짝 노랗게.
    private func pair(en: String, ko: String, brightness: Double, live: Bool) -> some View {
        VStack(alignment: .leading, spacing: 2) {
            Text(en.isEmpty ? " " : en)
                .font(.system(size: max(12, model.fontSize * 0.55)))
                .foregroundStyle(.white.opacity(0.7 * brightness))
                .lineLimit(2)
                .truncationMode(.head)
            Text(ko)
                .font(.system(size: model.fontSize, weight: .bold))
                .foregroundStyle(live ? Color(red: 1, green: 0.95, blue: 0.75) : Color.white.opacity(brightness))
                .lineLimit(2)
                .truncationMode(.head)
                .shadow(color: .black.opacity(0.8), radius: 2)
        }
    }

    private var controls: some View {
        HStack(spacing: 10) {
            Button(action: model.toggle) {
                Image(systemName: model.running ? "stop.fill" : "play.fill")
                    .frame(width: 18)
            }
            .help(model.running ? "멈춤" : "시작")
            .disabled(model.busy)
            Picker("", selection: $model.source) {
                ForEach(SubtitleModel.Source.allCases) { Text($0.rawValue).tag($0) }
            }
            .pickerStyle(.segmented)
            .frame(width: 150)
            .disabled(model.running || model.busy)
            Button { model.fontSize = max(16, model.fontSize - 4) } label: { Text("가-") }
                .help("글자 작게")
            Button { model.fontSize = min(72, model.fontSize + 4) } label: { Text("가+") }
                .help("글자 크게")
            Text(model.status)
                .font(.system(size: 11))
                .foregroundStyle(.white.opacity(0.7))
                .lineLimit(1)
                .truncationMode(.tail)
            Spacer()
            Button { NSApp.terminate(nil) } label: { Image(systemName: "xmark") }
                .help("끝내기")
        }
        .controlSize(.small)
        .opacity(hovering || !model.running ? 1 : 0.35)
    }
}
