import AppKit
import SwiftUI

/// 테두리 없는 창도 단추를 누를 수 있게 키 창이 될 수 있어야 한다.
final class SubtitlePanel: NSPanel {
    override var canBecomeKey: Bool { true }
}

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate {
    private var panel: SubtitlePanel!
    let model = SubtitleModel()

    func applicationDidFinishLaunching(_ notification: Notification) {
        buildMenu()
        let panel = SubtitlePanel(contentRect: NSRect(x: 0, y: 0, width: 960, height: 520),
                                  styleMask: [.borderless, .resizable, .nonactivatingPanel],
                                  backing: .buffered, defer: false)
        panel.isFloatingPanel = true
        panel.level = .statusBar
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.isOpaque = false
        panel.backgroundColor = .clear
        panel.hasShadow = true
        panel.isMovableByWindowBackground = true
        panel.hidesOnDeactivate = false
        panel.minSize = NSSize(width: 420, height: 150)
        // 글이 길어져도 창 크기는 그대로 둔다(11/22 창이 210→530 으로 저절로 커진 일) — 넘치는 옛 줄은 위에서 잘린다.
        let hosting = NSHostingView(rootView: SubtitleView(model: model))
        hosting.sizingOptions = []
        panel.contentView = hosting
        if model.testFile != nil {
            // 시험(--test-file)은 화면에 창을 띄우지 않고 저장된 창 위치도 건드리지 않는다 — 사용 중인 자막 창과 겹치지 않게.
            panel.layoutIfNeeded()
        } else {
            if !panel.setFrameUsingName("LiveSubtitlePanel"), let screen = NSScreen.main {
                let f = screen.visibleFrame
                panel.setFrameOrigin(NSPoint(x: f.midX - 480, y: f.minY + 60))
            }
            panel.setFrameAutosaveName("LiveSubtitlePanel")
            panel.orderFrontRegardless()
        }
        self.panel = panel
        if model.testFile != nil || ProcessInfo.processInfo.arguments.contains("--autostart") {
            model.start()
        }
        // 시험용: SIGUSR1 을 받으면 자막 창 모습을 LIVESUB_SNAPSHOT 경로에 PNG 로 남긴다(기본 동작 아님).
        signal(SIGUSR1, SIG_IGN)
        let source = DispatchSource.makeSignalSource(signal: SIGUSR1, queue: .main)
        source.setEventHandler { [weak self] in self?.snapshot() }
        source.resume()
        snapshotSource = source
    }

    private var snapshotSource: DispatchSourceSignal?

    private func snapshot() {
        guard let path = ProcessInfo.processInfo.environment["LIVESUB_SNAPSHOT"],
              let view = panel.contentView,
              let rep = view.bitmapImageRepForCachingDisplay(in: view.bounds) else { return }
        view.cacheDisplay(in: view.bounds, to: rep)
        try? rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: path))
    }

    func applicationShouldTerminateAfterLastWindowClosed(_ sender: NSApplication) -> Bool { true }

    func applicationWillTerminate(_ notification: Notification) {
        model.stop()
    }

    private func buildMenu() {
        let main = NSMenu()
        let appItem = NSMenuItem()
        main.addItem(appItem)
        let appMenu = NSMenu()
        appMenu.addItem(withTitle: "실시간 자막 시작/멈춤", action: #selector(toggle), keyEquivalent: "s")
        appMenu.addItem(.separator())
        appMenu.addItem(withTitle: "실시간 자막 끝내기", action: #selector(NSApplication.terminate(_:)), keyEquivalent: "q")
        appItem.submenu = appMenu
        NSApp.mainMenu = main
    }

    @objc private func toggle() { model.toggle() }
}

MainActor.assumeIsolated {
    let app = NSApplication.shared
    let delegate = AppDelegate()
    app.delegate = delegate
    app.setActivationPolicy(.regular)
    app.run()
}
