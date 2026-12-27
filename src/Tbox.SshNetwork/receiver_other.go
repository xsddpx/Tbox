//go:build !windows

package main

// Only Windows uses this mode. macOS has a separate signed OpenSSH receiver.
func runReceiver(string, bool) bool { return false }
