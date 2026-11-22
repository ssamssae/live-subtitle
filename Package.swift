// swift-tools-version: 6.0
// 실시간 자막 — 맥이 내는 영어 소리를 기기 안에서 받아 적고 한국어로 바꿔 화면 위 창에 띄운다.
import PackageDescription

let package = Package(
    name: "LiveSubtitle",
    platforms: [.macOS("27.0")],
    targets: [
        .executableTarget(
            name: "LiveSubtitle",
            path: "Sources/LiveSubtitle",
            swiftSettings: [.swiftLanguageMode(.v5)]
        )
    ]
)
