package main

import (
	"bytes"
	"context"
	"crypto/ed25519"
	"encoding/json"
	"encoding/pem"
	"io"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"

	"golang.org/x/crypto/ssh"
	"golang.org/x/sys/windows"
)

func writeFixtureKey(t *testing.T, path, sid string, key ed25519.PrivateKey) {
	t.Helper()
	block, err := ssh.MarshalPrivateKey(key, "temporary")
	if err != nil {
		t.Fatal(err)
	}
	security, err := windows.SecurityDescriptorFromString("D:P(A;;FA;;;" + sid + ")")
	if err != nil {
		t.Fatal(err)
	}
	dacl, _, err := security.DACL()
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, nil, 0600); err != nil {
		t.Fatal("cannot create temporary key")
	}
	if err := windows.SetNamedSecurityInfo(path, windows.SE_FILE_OBJECT,
		windows.DACL_SECURITY_INFORMATION|windows.PROTECTED_DACL_SECURITY_INFORMATION, nil, nil, dacl, nil); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, pem.EncodeToMemory(block), 0600); err != nil {
		t.Fatal("cannot write temporary key")
	}
}

func windowsFixture(t *testing.T) (receiverConfig, ssh.Signer, ssh.Signer) {
	t.Helper()
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	sid := user.User.Sid.String()
	login, _, _, err := user.User.Sid.LookupAccount("")
	if err != nil {
		t.Fatal("cannot determine current test account")
	}
	if ValidateWindowsAccount(sid, login) != nil {
		t.Skip("requires a non-elevated interactive Windows account")
	}
	host, hostPrivate := fixtureKey(t)
	client, clientPrivate := fixtureKey(t)
	dir := t.TempDir()
	cfg := receiverConfig{Account: sid, Login: login, PublicKey: fixturePublic(client), HostKeyPath: filepath.Join(dir, "host")}
	writeFixtureKey(t, cfg.HostKeyPath, sid, hostPrivate)
	writeFixtureKey(t, filepath.Join(dir, "client"), sid, clientPrivate)
	return cfg, host, client
}

func TestWindowsReceiverLoopback(t *testing.T) {
	cfg, host, client := windowsFixture(t)
	if _, err := cfg.readHostKey(); err != nil {
		t.Fatal("private host key was rejected")
	}
	bad := cfg
	bad.Account = "S-1-5-18"
	if _, err := bad.readHostKey(); err == nil {
		t.Fatal("accepted incorrect host key owner")
	}
	header, _ := json.Marshal(cfg)
	c := receiverClient(t, windowsReceiver, append(header, '\n'), cfg.Login, host, client, true)
	s, err := c.NewSession()
	if err != nil {
		t.Fatal(err)
	}
	out, err := s.Output("echo tbox-test")
	if err != nil || strings.TrimSpace(string(out)) != "tbox-test" {
		t.Fatalf("Windows exec failed: %v", err)
	}
}

// The only TCP listener in this integration test accepts a single local
// connection. Its configuration line is supplied by this fixture, never TCP.
func TestWindowsReceiverOpenSSH(t *testing.T) {
	cfg, host, _ := windowsFixture(t)
	system, err := windows.GetSystemDirectory()
	if err != nil {
		t.Fatal(err)
	}
	binary := filepath.Join(system, "OpenSSH", "ssh.exe")
	if _, err := os.Stat(binary); os.IsNotExist(err) {
		t.Skip("requires the Windows OpenSSH client")
	}
	dir := filepath.Dir(cfg.HostKeyPath)
	known := filepath.Join(dir, "known_hosts")
	if err := os.WriteFile(known, []byte("test-host "+fixturePublic(host)+"\n"), 0600); err != nil {
		t.Fatal("cannot write test host pin")
	}
	listener, err := net.ListenTCP("tcp4", &net.TCPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	listener.SetDeadline(time.Now().Add(10 * time.Second))
	port := strconv.Itoa(listener.Addr().(*net.TCPAddr).Port)
	header, _ := json.Marshal(cfg)
	done := make(chan bool, 1)
	go func() {
		conn, err := listener.AcceptTCP()
		if err != nil {
			done <- false
			return
		}
		listener.Close()
		defer conn.Close()
		conn.SetDeadline(time.Now().Add(15 * time.Second))
		done <- windowsReceiver(io.MultiReader(bytes.NewReader(append(header, '\n')), conn), conn)
	}()
	ctx, cancel := context.WithTimeout(t.Context(), 15*time.Second)
	defer cancel()
	command := exec.CommandContext(ctx, binary, "-F", "none", "-T",
		"-o", "BatchMode=yes", "-o", "IdentitiesOnly=yes", "-o", "IdentityAgent=none",
		"-o", "PreferredAuthentications=publickey", "-o", "StrictHostKeyChecking=yes",
		"-o", "HostKeyAlias=test-host", "-o", "GlobalKnownHostsFile=none",
		"-o", "UserKnownHostsFile=\""+filepath.ToSlash(known)+"\"",
		"-i", filepath.Join(dir, "client"), "-p", port, "-l", cfg.Login, "127.0.0.1", "echo tbox-native")
	out, err := command.Output()
	if err != nil || strings.TrimSpace(string(out)) != "tbox-native" {
		t.Fatalf("Windows OpenSSH client could not run test command: %v", err)
	}
	select {
	case ok := <-done:
		if !ok {
			t.Fatal("receiver rejected Windows OpenSSH client")
		}
	case <-ctx.Done():
		t.Fatal("receiver did not terminate")
	}
}
