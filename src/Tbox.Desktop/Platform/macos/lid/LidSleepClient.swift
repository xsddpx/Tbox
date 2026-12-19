import Foundation
import ServiceManagement

private let connectionLock = NSLock()
private var connection: NSXPCConnection?

private func resetConnection(_ expected: NSXPCConnection? = nil) {
    let stale: NSXPCConnection? = connectionLock.withLock {
        if let expected, connection !== expected { return nil }
        let current = connection
        connection = nil
        return current
    }
    stale?.invalidate()
}

private func currentConnection() -> NSXPCConnection {
    connectionLock.withLock {
        if let existing = connection { return existing }
        let newConnection = NSXPCConnection(machServiceName: lidSleepServiceName, options: .privileged)
        newConnection.setCodeSigningRequirement(lidSleepDaemonRequirement)
        newConnection.remoteObjectInterface = NSXPCInterface(with: LidSleepService.self)
        newConnection.invalidationHandler = { [weak newConnection] in resetConnection(newConnection) }
        newConnection.interruptionHandler = { [weak newConnection] in resetConnection(newConnection) }
        newConnection.resume()
        connection = newConnection
        return newConnection
    }
}

private func sendApply(_ active: NSXPCConnection, _ hold: Bool, _ legacyChange: Bool) -> Int32 {
    let result = LidSleepReply()
    guard let service = active.remoteObjectProxyWithErrorHandler({ _ in result.finish(-1) }) as? LidSleepService else { return -1 }
    service.apply(hold, legacyChange: legacyChange, reply: result.finish)
    return result.wait()
}

@_cdecl("tbox_lid_sleep_approved")
public func lidSleepApproved() -> Int32 {
    SMAppService.daemon(plistName: lidSleepServicePlist).status == .enabled ? 1 : 0
}

@_cdecl("tbox_lid_sleep_request_approval")
public func lidSleepRequestApproval() -> Int32 {
    let service = SMAppService.daemon(plistName: lidSleepServicePlist)
    if service.status == .notRegistered || service.status == .notFound {
        do {
            try service.register()
        } catch {
            // macOS can report an error while successfully recording a pending approval.
            guard service.status == .requiresApproval || service.status == .enabled else { return -1 }
        }
    }
    if service.status == .requiresApproval { SMAppService.openSystemSettingsLoginItems() }
    return service.status == .enabled || service.status == .requiresApproval ? 0 : -1
}

// Calls are serialized by MacKeepAwake. Keep a connection while the app holds the wake lease.
@_cdecl("tbox_lid_sleep_apply")
public func lidSleepApply(_ hold: Int32, _ legacyChange: Int32) -> Int32 {
    let reused = connectionLock.withLock { connection != nil }
    var active = currentConnection()
    var status = sendApply(active, hold != 0, legacyChange != 0)
    if status < 0 && reused {
        resetConnection(active)
        active = currentConnection()
        status = sendApply(active, hold != 0, legacyChange != 0)
    }
    if status != 1 {
        resetConnection(active)
    }
    return status
}

private final class LidSleepReply: @unchecked Sendable {
    private let completed = DispatchSemaphore(value: 0)
    private let lock = NSLock()
    private var status: Int32 = -1

    func finish(_ result: Int32) {
        lock.withLock { status = result }
        completed.signal()
    }

    func wait() -> Int32 {
        guard completed.wait(timeout: .now() + 5) == .success else { return -1 }
        return lock.withLock { status }
    }
}
