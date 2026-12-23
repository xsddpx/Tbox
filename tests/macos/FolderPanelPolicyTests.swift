import AppKit
import ApplicationServices
import Foundation

// Model the AX identity checks and native window preparation without requesting permissions, showing windows, or sending keys.
@main struct FolderPanelPolicyTests {
    static func main() {
        verifyOverlayAndFloatingWindowPreparation()
        verifyFolderPanelScanGate()
        verifyAXWorkRunsOnOwnerThread()
        let host: pid_t = 41
        let service: pid_t = 42
        precondition(!shouldInspectFolderPanel(host: host, ownProcess: host, hasLocalFilePanel: { false }),
            "Polling an ordinary Tbox window must skip its in-process accessibility tree")
        precondition(shouldInspectFolderPanel(host: host, ownProcess: host, hasLocalFilePanel: { true }),
            "A native Open/Save panel shown by Tbox is eligible for accessibility checks")
        precondition(shouldInspectFolderPanel(host: service, ownProcess: host, hasLocalFilePanel: { fatalError("Unrelated host") }),
            "Inspect external applications without querying Tbox's window state")
        func recognized(_ role: String?, _ identifier: String?, _ owner: pid_t, serviceChild: pid_t? = nil) -> Bool {
            standardFolderPanelService(role: role, identifier: identifier, owner: owner, host: host,
                isService: { $0 == service }, serviceChild: { serviceChild }) == service
        }

        precondition(recognized(kAXWindowRole, "open-panel", host, serviceChild: service),
            "Recognize a host-owned open panel backed by AppKit")
        precondition(recognized(kAXSheetRole, "save-panel", host, serviceChild: service),
            "Recognize a host-owned save sheet backed by AppKit")
        precondition(recognized(kAXWindowRole, "OpenPanel", service),
            "Recognize a panel window owned directly by AppKit")
        precondition(!recognized(kAXWindowRole, "open-panel", host),
            "A host cannot authorize its own ordinary window by matching the identifier")
        precondition(!recognized(kAXWindowRole, "open-panel", host, serviceChild: 43),
            "An unrelated process cannot authorize a host-owned proxy")
        precondition(!recognized(kAXWindowRole, "open-panel", 43, serviceChild: service),
            "Reject a window from a different host")
        precondition(!recognized(kAXWindowRole, nil, host, serviceChild: service),
            "An ordinary host window containing a system sheet is not itself a panel")
        precondition(!recognized(kAXSheetRole, "GoToWindow", service),
            "The nested navigation sheet is not an open or save panel")
        precondition(!recognized(kAXTextFieldRole, "open-panel", host, serviceChild: service),
            "A matching identifier on an unrelated control does not authorize navigation")

        let path = "/one/目标 同名"
        precondition(folderSuggestionMatches(path + "/", path: path),
            "The full path with a trailing slash matches")
        precondition(!folderSuggestionMatches("/two/目标 同名", path: path),
            "Two directories with the same name must be distinguished")
        precondition(!folderSuggestionMatches("目标 同名", path: path),
            "A display name is not an exact path")
        precondition(finderFolderFromItems([path + "/一.txt", path + "/二.txt"], title: "目标 同名") == path,
            "Items in the active pane can corroborate the directory title")
        precondition(finderFolderFromItems([path + "/一.txt", "/two/目标 同名/二.txt"], title: "目标 同名") == nil,
            "Mixed parents from different folders are ambiguous")
        precondition(finderFolderFromItems([path + "/一.txt"], title: "搜索结果") == nil,
            "An unrelated title does not authorize navigation")
        precondition(finderFolderFromItems([], title: "目标 同名") == nil,
            "A title alone cannot identify a directory")
        precondition(finderFolderFromItems([path + "/一.txt"], title: "目标 同名", columnSelection: path) == path,
            "The selected folder in the preceding column agrees with the active column")
        precondition(finderFolderFromItems([], title: "目标 同名", columnSelection: path) == path,
            "The preceding column supplies the exact path of an empty folder")
        precondition(finderFolderFromItems([path + "/一.txt"], title: "目标 同名", columnSelection: "/two/目标 同名") == nil,
            "A stale column with the same display name must not override the active folder")
        precondition(finderFolderFromItems([], title: "其他目录", columnSelection: path) == nil,
            "A parent selection alone cannot override a mismatched title")
        print("PASS: native folder panel, window preparation, AX threading, and path regressions")
    }

    private static func verifyOverlayAndFloatingWindowPreparation() {
        _ = NSApplication.shared
        let capture = NSWindow(contentRect: NSRect(x: 0, y: 90, width: 1512, height: 859),
                               styleMask: [.borderless], backing: .buffered, defer: false)
        configureCaptureSelectionWindow(capture)
        precondition(capture.alphaValue == 0, "Capture selection overlay must stay hidden while Avalonia orders in its clamped frame")
        precondition(capture.animationBehavior == .none, "Capture selection overlay must disable window open/close scale animations")
        precondition(capture.collectionBehavior == [.canJoinAllSpaces, .canJoinAllApplications],
            "Capture selection overlay must keep full-screen Space membership")
        precondition(capture.level == .screenSaver && !capture.hasShadow,
            "Capture selection overlay must prepare screen-saver level without shadow")
        capture.setContentSize(NSSize(width: 1512, height: 859))
        applyWindowPlacement(capture, left: 0, top: 0, width: 1512, height: 982,
                             overlay: true, primaryScreenHeight: 982, orderFront: false)
        precondition(capture.frame == NSRect(x: 0, y: 0, width: 1512, height: 982),
            "Placement must expand the capture selection overlay to the full display bounds")
        precondition(capture.alphaValue == 1 && capture.animationBehavior == .none && !capture.hasShadow,
            "Capture selection overlay must reveal only after reaching full display bounds")

        let pin = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 200, height: 150),
                           styleMask: [.borderless], backing: .buffered, defer: false)
        pin.isOpaque = true
        configureFloatingWindow(pin)
        precondition(pin.alphaValue == 0 && pin.animationBehavior == .none,
            "Floating pin window must stay hidden until placed")
        applyWindowPlacement(pin, left: 300, top: 120, width: 400, height: 260,
                             overlay: false, primaryScreenHeight: 982, orderFront: false)
        precondition(pin.frame == NSRect(x: 300, y: 602, width: 400, height: 260),
            "Floating pin window must convert top-left coordinates accurately")
        precondition(pin.alphaValue == 1 && pin.level == .floating && pin.hasShadow,
            "Opaque floating pin window must reveal with floating level and shadow")

        let border = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 100, height: 100),
                              styleMask: [.borderless], backing: .buffered, defer: false)
        configureFloatingWindow(border)
        captureOverlay(Unmanaged.passUnretained(border).toOpaque(), 1)
        applyWindowPlacement(border, left: 100, top: 80, width: 320, height: 200,
                             overlay: false, primaryScreenHeight: 982, orderFront: false)
        precondition(border.alphaValue == 1 && !border.hasShadow && !border.isOpaque && border.ignoresMouseEvents,
            "Transparent capture border overlay must stay shadowless and click-through when revealed")
    }

    private static func verifyFolderPanelScanGate() {
        precondition(!shouldScanForFolderPanel(serviceRunning: false),
            "Without AppKit's Open/Save service no folder panel can exist, so the front app's AX tree must not be scanned")
        precondition(shouldScanForFolderPanel(serviceRunning: true),
            "A running AppKit Open/Save service keeps folder panel detection enabled")
    }

    private static func verifyAXWorkRunsOnOwnerThread() {
        var result: (system: Bool, own: Bool, external: Bool)?
        DispatchQueue.global().async {
            let system = withFolderAXOwner(AXUIElementCreateSystemWide()) { Thread.isMainThread }
            let own = withFolderAXOwner(AXUIElementCreateApplication(getpid())) { Thread.isMainThread }
            let external = withFolderAXOwner(AXUIElementCreateApplication(getppid())) { !Thread.isMainThread }
            DispatchQueue.main.async { result = (system, own, external) }
        }
        let deadline = Date().addingTimeInterval(2)
        while result == nil && Date() < deadline {
            _ = RunLoop.main.run(mode: .default, before: deadline)
        }
        guard let result, result.system && result.own && result.external else {
            fputs("FAIL: system-wide and own AX reads must run on main, external reads stay off-main\n", stderr)
            exit(EXIT_FAILURE)
        }
    }
}
