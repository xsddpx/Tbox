import Foundation
import IOKit

// Read the kernel's global sleep policy, independent of assertions and helper ownership.
@_cdecl("tbox_system_sleep_disabled")
public func systemSleepDisabled() -> Int32 {
    let root = IORegistryEntryFromPath(kIOMainPortDefault, "IOPower:/IOPowerConnection/IOPMrootDomain")
    guard root != 0 else { return -1 }
    defer { IOObjectRelease(root) }
    if let property = IORegistryEntryCreateCFProperty(root, "SleepDisabled" as CFString, kCFAllocatorDefault, 0) {
        guard let disabled = property.takeRetainedValue() as? Bool else { return -1 }
        return disabled ? 1 : 0
    }
    // A Mac that has never disabled sleep can omit the key. Distinguish that from a failed read.
    var properties: Unmanaged<CFMutableDictionary>?
    guard IORegistryEntryCreateCFProperties(root, &properties, kCFAllocatorDefault, 0) == KERN_SUCCESS,
          let values = properties?.takeRetainedValue() as NSDictionary?, values.count > 0 else { return -1 }
    return values["SleepDisabled"] == nil ? 0 : -1
}
