package main

import (
	"strings"
	"testing"
)

func TestRejectUntrustedDestinations(t *testing.T) {
	c := config{Dir: t.TempDir(), Hostname: "desktop-1", Control: "https://headscale.invalid", Proof: strings.Repeat("a", 64), Port: 45000}
	if !c.valid() {
		t.Fatal("rejected private configuration")
	}
	for _, u := range []string{"", "http://hs.invalid", "https://user@hs.invalid", "https://hs.invalid/?q=1"} {
		c.Control = u
		if c.valid() {
			t.Fatal(u)
		}
	}
	d := request{Command: "dial", ID: c.Proof, Node: "17", Address: "100.64.1.3"}
	if !d.validDial() {
		t.Fatal("rejected overlay peer")
	}
	for _, a := range []string{"127.0.0.1", "localhost", "10.0.0.2", "100.128.0.1", "100.64.0.1:22", "::1"} {
		d.Address = a
		if d.validDial() {
			t.Fatal(a)
		}
	}
}
