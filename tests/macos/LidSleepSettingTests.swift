import Foundation

// The test executable links only the setting logic, with no access to the daemon's pmset runner.
@main struct LidSleepSettingTests {
    static func main() throws {
        let marker = URL(fileURLWithPath: CommandLine.arguments[1])
        var report = "SleepDisabled\t\t0\n"
        var live: Int32 = -1
        var writes: [String] = []
        var ignoreWrite = false
        let setting = LidSleepSetting(marker: marker, pmset: { arguments in
            if arguments == ["-g"] { return report }
            precondition(FileManager.default.fileExists(atPath: marker.path), "Write without recovery marker")
            precondition(arguments == ["-a", "disablesleep", "0"] || arguments == ["-a", "disablesleep", "1"])
            writes.append(arguments[2])
            if !ignoreWrite { report = " SleepDisabled  \(arguments[2])\n" }
            return ""
        }, systemSleepDisabled: { live })

        try setting.apply(true)
        precondition(setting.needsRestore && writes == ["1"])
        ignoreWrite = true
        expectFailure { try setting.apply(false) }
        precondition(setting.needsRestore && writes == ["1", "0"])
        ignoreWrite = false
        try setting.apply(false)
        precondition(!setting.needsRestore && writes == ["1", "0", "0"])

        writes = []
        report = " SleepDisabled 1\n"
        try setting.apply(true)
        try setting.apply(false)
        precondition(!setting.needsRestore && writes.isEmpty, "Preserve an external restriction")
        try setting.apply(false, legacyChange: true)
        precondition(!setting.needsRestore && writes == ["0"], "Allow explicit recovery")

        ignoreWrite = true
        expectFailure { try setting.apply(true) }
        precondition(setting.needsRestore, "Failed verification must leave a recovery marker")
        let noKey = "System-wide power settings:\nCurrently in use:\n sleep 1 (sleep prevented by powerd)"
        for invalid in ["", "Currently in use:", "SleepDisabled ?", "SleepDisabled 0\nSleepDisabled 1", noKey] {
            report = invalid
            expectFailure { try setting.apply(false) }
            precondition(setting.needsRestore && writes == ["0", "1"])
        }

        live = 0
        report = noKey + "\n SleepDisabled 2"
        expectFailure { try setting.apply(false) }
        report = noKey
        try setting.apply(false)
        precondition(!setting.needsRestore && writes == ["0", "1"], "Already restored")
        live = 1
        try setting.apply(true)
        precondition(!setting.needsRestore && writes == ["0", "1"], "Respect the live value when the key is absent")
    }

    static func expectFailure(_ action: () throws -> Void) {
        do {
            try action()
            preconditionFailure("Unexpected success")
        } catch {}
    }
}
