import Foundation

// The client links against a generated signing requirement in the app. These tests use only
// the reply object, never a live system connection, registration or power change.
let lidSleepDaemonRequirement = "never"

@main struct LidSleepClientTests {
    static func main() {
        let timeout = LidSleepReply()
        precondition(timeout.wait(timeout: .now()) == -2)
        for status: Int32 in [-2, -1, 0, 1] {
            let reply = LidSleepReply()
            reply.finish(status)
            // A late error or reply must not overwrite the first completion.
            reply.finish(status == -2 ? 1 : -2)
            precondition(reply.wait(timeout: .now()) == status)
        }
    }
}
