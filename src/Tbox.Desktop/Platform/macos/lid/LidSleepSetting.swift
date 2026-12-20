import Foundation

struct LidSleepSetting {
    let marker: URL
    let pmset: ([String]) throws -> String
    let systemSleepDisabled: () -> Int32

    var needsRestore: Bool { FileManager.default.fileExists(atPath: marker.path) }

    func apply(_ hold: Bool, legacyChange: Bool = false) throws {
        let disabled = try readDisabled()
        // Record ownership before writing. A pre-existing restriction belongs to its original owner
        // unless the client explicitly requests recovery.
        if (hold && !disabled || legacyChange && disabled) && !needsRestore {
            try Data().write(to: marker, options: .withoutOverwriting)
        }
        guard needsRestore else { return }
        if disabled != hold {
            _ = try pmset(["-a", "disablesleep", hold ? "1" : "0"])
            guard try readDisabled() == hold else { throw CocoaError(.fileWriteUnknown) }
        }
        if !hold { try FileManager.default.removeItem(at: marker) }
    }

    private func readDisabled() throws -> Bool {
        let output = try pmset(["-g"])
        let lines = output.split(whereSeparator: \.isNewline).map { $0.split(whereSeparator: \.isWhitespace) }
        let settings = lines.filter { $0.first == "SleepDisabled" }
        if settings == [["SleepDisabled", "1"]] { return true }
        if settings == [["SleepDisabled", "0"]] { return false }

        // On a fresh Mac pmset can omit the key. Check the live power domain only for
        // a complete report, never for a malformed value or a failed read.
        guard settings.isEmpty, lines.contains(["System-wide", "power", "settings:"]),
              lines.contains(["Currently", "in", "use:"]),
              lines.contains(where: { $0.count >= 2 && $0[0] == "sleep" && UInt($0[1]) != nil })
        else { throw CocoaError(.fileReadCorruptFile) }
        switch systemSleepDisabled() {
        case 0: return false
        case 1: return true
        default: throw CocoaError(.fileReadUnknown)
        }
    }
}
