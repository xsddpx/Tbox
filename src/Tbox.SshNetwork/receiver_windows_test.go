package main

import (
	"bytes"
	"context"
	"crypto/ed25519"
	"encoding/json"
	"encoding/pem"
	"errors"
	"fmt"
	"io"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strconv"
	"strings"
	"testing"
	"time"

	"github.com/pkg/sftp"
	"golang.org/x/crypto/ssh"
	"golang.org/x/sys/windows"
)

// The receiver relaunches its own executable after reducing privileges. Use
// the real command-line dispatch in both processes, including the child guard.
func TestMain(m *testing.M) {
	if len(os.Args) > 1 && (os.Args[1] == "--receive" || os.Args[1] == "--check-receive") {
		main()
		os.Exit(0)
	}
	os.Exit(m.Run())
}

func windowsReceiverProcess(t *testing.T) func(io.Reader, io.Writer) bool {
	t.Helper()
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	return func(in io.Reader, out io.Writer) bool {
		// receiverClient closes its end in t.Cleanup, after t.Context ends.
		// Allow the child to observe EOF and exit normally before the deadline.
		ctx, cancel := context.WithTimeout(context.Background(), 25*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, exe, "--receive")
		stdin, err := cmd.StdinPipe()
		if err != nil {
			return false
		}
		defer stdin.Close()
		stdout, err := cmd.StdoutPipe()
		if err != nil {
			return false
		}
		defer stdout.Close()
		if cmd.Start() != nil {
			return false
		}
		go func() {
			io.Copy(stdin, in)
			stdin.Close()
		}()
		io.Copy(out, stdout)
		return cmd.Wait() == nil
	}
}

// An elevated process can create files owned by Administrators. Make the
// fixture owner explicit so the limited receiver can verify its host key.
func setFixtureACL(t *testing.T, path, sid, acl string) {
	t.Helper()
	owner, err := windows.StringToSid(sid)
	if err != nil {
		t.Fatal(err)
	}
	security, err := windows.SecurityDescriptorFromString("D:P" + acl)
	if err != nil {
		t.Fatal(err)
	}
	dacl, _, err := security.DACL()
	if err != nil {
		t.Fatal(err)
	}
	if err := windows.SetNamedSecurityInfo(path, windows.SE_FILE_OBJECT,
		windows.OWNER_SECURITY_INFORMATION|windows.DACL_SECURITY_INFORMATION|windows.PROTECTED_DACL_SECURITY_INFORMATION,
		owner, nil, dacl, nil); err != nil {
		t.Fatal(err)
	}
}

func writeFixtureKey(t *testing.T, path, sid string, key ed25519.PrivateKey) {
	t.Helper()
	block, err := ssh.MarshalPrivateKey(key, "temporary")
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(path, nil, 0600); err != nil {
		t.Fatal("cannot create temporary key")
	}
	setFixtureACL(t, path, sid, "(A;;FA;;;"+sid+")")
	if err := os.WriteFile(path, pem.EncodeToMemory(block), 0600); err != nil {
		t.Fatal("cannot write temporary key")
	}
}

func windowsFixture(t *testing.T) (receiverConfig, ssh.Signer, ssh.Signer) {
	t.Helper()
	if windowsTestSession(t) == 0 {
		t.Skip("requires an interactive desktop")
	}
	sid, login := windowsTestAccount(t)
	if _, err := receiverLogin(login); err != nil {
		t.Skip("the current account is explicitly forbidden")
	}
	host, hostPrivate := fixtureKey(t)
	client, clientPrivate := fixtureKey(t)
	dir := t.TempDir()
	setFixtureACL(t, dir, sid, "(A;OICI;FA;;;"+sid+")")
	cfg := receiverConfig{Account: sid, Login: login, PublicKey: fixturePublic(client), HostKeyPath: filepath.Join(dir, "host")}
	writeFixtureKey(t, cfg.HostKeyPath, sid, hostPrivate)
	writeFixtureKey(t, filepath.Join(dir, "client"), sid, clientPrivate)
	return cfg, host, client
}

func TestWindowsReceiverCheck(t *testing.T) {
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	sid, login := windowsTestAccount(t)
	_, loginErr := receiverLogin(login)
	interactive := windowsTestSession(t) != 0 && loginErr == nil
	check := func(t *testing.T, account, name string, limitedChild, allowed bool) {
		t.Helper()
		args := []string{"--check-receive"}
		if limitedChild {
			args = append(args, "--limited-child")
		}
		ctx, cancel := context.WithTimeout(t.Context(), 15*time.Second)
		defer cancel()
		cmd := exec.CommandContext(ctx, exe, args...)
		line, err := json.Marshal(struct{ Account, Login string }{account, name})
		if err != nil {
			t.Fatal(err)
		}
		cmd.Stdin = bytes.NewReader(append(line, '\n'))
		out, err := cmd.Output()
		if allowed {
			if err != nil || string(out) != "OK\n" {
				t.Fatalf("ordinary receiver unavailable: %v", err)
			}
		} else if cmd.ProcessState == nil || cmd.ProcessState.ExitCode() != 1 || len(out) != 0 {
			t.Fatalf("invalid receiver was not rejected cleanly: %v", err)
		}
	}
	t.Run("current", func(t *testing.T) { check(t, sid, login, false, interactive) })
	t.Run("wrongSID", func(t *testing.T) { check(t, "S-1-5-18", login, false, false) })
	t.Run("wrongLogin", func(t *testing.T) { check(t, sid, login+"-other", false, false) })
	if windows.GetCurrentProcessToken().IsElevated() || !interactive {
		t.Run("rejectPrivilegedChild", func(t *testing.T) { check(t, sid, login, true, false) })
	}
}

// Exercise the fallback even on machines where an ordinary linked token is
// available. Do not change the runner's own token or account privileges.
func TestWindowsReceiverFilteredToken(t *testing.T) {
	if windowsTestSession(t) == 0 || !windows.GetCurrentProcessToken().IsElevated() {
		t.Skip("requires an elevated desktop to test filtering")
	}
	sid, login := windowsTestAccount(t)
	if _, err := receiverLogin(login); err != nil {
		t.Skip("the current account is explicitly forbidden")
	}
	var source windows.Token
	const rights = windows.TOKEN_QUERY | windows.TOKEN_DUPLICATE | windows.TOKEN_ASSIGN_PRIMARY | windows.TOKEN_ADJUST_DEFAULT
	if err := windows.OpenProcessToken(windows.CurrentProcess(), rights, &source); err != nil {
		t.Fatal(err)
	}
	defer source.Close()
	owner, err := inspectDesktopToken(source)
	if err != nil || owner != (desktopIdentity{sid, login, windowsTestSession(t)}) {
		t.Fatalf("cannot verify the source desktop identity: %v", err)
	}
	if verifyOrdinaryToken(source, owner) == nil {
		t.Fatal("accepted the elevated source token")
	}
	filtered, err := restrictedDesktopToken(source, owner)
	if err != nil {
		t.Fatalf("cannot derive a limited token: %v", err)
	}
	defer filtered.Close()
	if err := verifyOrdinaryToken(filtered, owner); err != nil {
		t.Fatalf("derived token is not an ordinary desktop token: %v", err)
	}
	if err := verifyPrivileges(filtered, true); err != nil {
		t.Fatalf("unexpected privileges in derived token: %v", err)
	}
	other := owner
	other.session++
	if verifyOrdinaryToken(filtered, other) == nil {
		t.Fatal("accepted the wrong desktop session")
	}
	if !source.IsElevated() || !windows.GetCurrentProcessToken().IsElevated() {
		t.Fatal("source token changed")
	}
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
	c := receiverClient(t, windowsReceiverProcess(t), append(header, '\n'), cfg.Login, host, client, true)
	s, err := c.NewSession()
	if err != nil {
		t.Fatal(err)
	}
	out, err := s.Output("echo tbox-test")
	if err != nil || strings.TrimSpace(string(out)) != "tbox-test" {
		t.Fatalf("Windows exec failed: %v", err)
	}
	t.Run("sftp", func(t *testing.T) {
		fs, err := sftp.NewClient(c)
		if err != nil {
			t.Fatal(err)
		}
		defer fs.Close()
		dir := filepath.Dir(cfg.HostKeyPath)
		sample := filepath.Join(dir, "ordinary.txt")
		f, err := fs.Create("/" + filepath.ToSlash(sample))
		if err != nil {
			t.Fatal(err)
		}
		if _, err := io.WriteString(f, "temporary sample"); err != nil {
			f.Close()
			t.Fatal(err)
		}
		if err := f.Close(); err != nil {
			t.Fatal(err)
		}
		if b, err := os.ReadFile(sample); err != nil || string(b) != "temporary sample" {
			t.Fatalf("could not access SFTP test file: %v", err)
		}

		// Only Administrators can read this fixture. The user may delete it
		// during cleanup. Never touch a protected system or user file.
		guarded := filepath.Join(dir, "guarded.txt")
		if err := os.WriteFile(guarded, []byte("test marker"), 0600); err != nil {
			t.Fatal(err)
		}
		setFixtureACL(t, guarded, cfg.Account, "(A;;FA;;;BA)(A;;SD;;;"+cfg.Account+")")
		if windows.GetCurrentProcessToken().IsElevated() {
			if _, err := os.ReadFile(guarded); err != nil {
				t.Fatalf("elevated test host cannot read its own fixture: %v", err)
			}
		}
		if f, err := fs.Open("/" + filepath.ToSlash(guarded)); err == nil {
			f.Close()
			t.Fatal("SFTP inherited Administrators access")
		} else if !errors.Is(err, os.ErrPermission) {
			// pkg/sftp maps Windows ERROR_ACCESS_DENIED to SSH_FX_FAILURE.
			var status *sftp.StatusError
			if !errors.As(err, &status) || status.FxCode() != sftp.ErrSSHFxFailure ||
				!strings.Contains(err.Error(), windows.ERROR_ACCESS_DENIED.Error()) {
				t.Fatalf("expected SFTP access denied: %v", err)
			}
		}
	})
	t.Run("pty", func(t *testing.T) {
		shell, err := c.NewSession()
		if err != nil {
			t.Fatal(err)
		}
		defer shell.Close()
		if err := shell.RequestPty("xterm", 25, 80, nil); err != nil {
			t.Fatal(err)
		}
		out, err := shell.Output("echo TBOX-PTY")
		if err != nil || !bytes.Contains(out, []byte("TBOX-PTY")) {
			t.Fatalf("pseudoconsole failed: %v", err)
		}
	})
	t.Run("commandAndDisconnect", func(t *testing.T) {
		exe, err := os.Executable()
		if err != nil {
			t.Fatal(err)
		}
		session, err := c.NewSession()
		if err != nil {
			t.Fatal(err)
		}
		stdout, err := session.StdoutPipe()
		if err != nil {
			t.Fatal(err)
		}
		if err := session.Start(`"` + exe + `" -test.run=^TestWindowsJobChild$ -- tbox-wait`); err != nil {
			t.Fatal(err)
		}
		var pid, desktop uint32
		var sid string
		if _, err = fmt.Fscan(stdout, &pid, &sid, &desktop); err != nil {
			t.Fatalf("command failed the ordinary token checks: %v", err)
		}
		if sid != cfg.Account || desktop != windowsTestSession(t) {
			t.Fatal("command changed the user or desktop session")
		}
		child, err := windows.OpenProcess(windows.SYNCHRONIZE, false, pid)
		if err != nil {
			t.Fatal(err)
		}
		defer windows.CloseHandle(child)
		if status, err := windows.WaitForSingleObject(child, 0); err != nil || status != uint32(windows.WAIT_TIMEOUT) {
			t.Fatal("command already stopped before disconnect")
		}
		c.Close()
		if status, err := windows.WaitForSingleObject(child, 5000); err != nil || status != windows.WAIT_OBJECT_0 {
			t.Fatalf("command survived SSH disconnect: %d, %v", status, err)
		}
	})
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
	serve := windowsReceiverProcess(t)
	go func() {
		conn, err := listener.AcceptTCP()
		if err != nil {
			done <- false
			return
		}
		listener.Close()
		defer conn.Close()
		conn.SetDeadline(time.Now().Add(15 * time.Second))
		done <- serve(io.MultiReader(bytes.NewReader(append(header, '\n')), conn), conn)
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
