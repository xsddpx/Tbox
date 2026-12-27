//go:build !windows

package main

// Only Windows uses this mode. macOS has a separate signed OpenSSH receiver.
func runReceiver() bool { return false }
