package main

import (
	"bytes"
	"context"
	"errors"
	"fmt"
	"io"
	"os"
	"os/exec"
	"strings"
	"sync"
	"syscall"
	"testing"
	"time"
	"unsafe"

	"golang.org/x/sys/windows"
)

func windowsTestAccount(t *testing.T) (string, string) {
	t.Helper()
	user, err := windows.GetCurrentProcessToken().GetTokenUser()
	if err != nil {
		t.Fatal(err)
	}
	name, _, _, err := user.User.Sid.LookupAccount("")
	if err != nil {
		t.Fatal(err)
	}
	if login, err := receiverLogin(name); err == nil {
		name = login
	}
	return user.User.Sid.String(), name
}

func windowsTestSession(t *testing.T) uint32 {
	t.Helper()
	var session uint32
	if err := windows.ProcessIdToSessionId(uint32(os.Getpid()), &session); err != nil {
		t.Fatal(err)
	}
	return session
}

func TestWindowsAccount(t *testing.T) {
	sid, name := windowsTestAccount(t)
	for _, pair := range [][2]string{{"", name}, {sid, ""}, {sid, name + "-other"}, {"S-1-5-18", name}} {
		if err := ValidateWindowsAccount(pair[0], pair[1]); !errors.Is(err, os.ErrPermission) {
			t.Fatalf("invalid identity accepted or unexpected error: %v", err)
		}
	}
	if windows.GetCurrentProcessToken().IsElevated() || windowsTestSession(t) == 0 {
		if err := ValidateWindowsAccount(sid, name); !errors.Is(err, os.ErrPermission) {
			t.Fatalf("elevated or service account: %v", err)
		}
		cmd, err := StartWindowsCommand(t.Context(), sid, name, "exit /b 0", 0, 0)
		if cmd != nil {
			cmd.Close()
			t.Fatal("launched elevated or service shell")
		}
		if !errors.Is(err, os.ErrPermission) {
			t.Fatalf("elevated or service command: %v", err)
		}
	}
	for _, size := range [][2]int{{-1, 24}, {0, 24}, {80, 0}, {1 << 16, 1}, {4096, 4096}} {
		if _, err := terminalCoord(size[0], size[1]); !errors.Is(err, os.ErrInvalid) {
			t.Fatalf("invalid terminal size accepted: %v", size)
		}
	}
}

func TestWindowsReceiverLogin(t *testing.T) {
	for _, name := range []string{"", " \t", "Administrator", "aDmInIsTrAtOr", "root", "ROOT", "0"} {
		if _, err := receiverLogin(name); err == nil {
			t.Fatalf("accepted a forbidden account %q", name)
		}
	}
	for _, name := range []string{"Desktop01", "_test.user-1", strings.Repeat("u", 64)} {
		if got, err := receiverLogin(name); err != nil || got != name {
			t.Fatalf("valid SSH login changed: %q, %v", got, err)
		}
	}
	for _, name := range []string{"用户", "Someone Else", "my@example.com", strings.Repeat("u", 65)} {
		if got, err := receiverLogin(name); err != nil || got != "tbox-user" {
			t.Fatalf("unexpected mapped login: %q, %v", got, err)
		}
	}
}

// An elevated test runner may have a linked, non-elevated token for the same
// user. Relaunch only this test under that token. Production never switches users.
func TestWindowsCommand(t *testing.T) {
	if windowsTestSession(t) == 0 {
		t.Skip("requires an interactive desktop user")
	}
	sid, name := windowsTestAccount(t)
	exe, err := os.Executable()
	if err != nil {
		t.Fatal(err)
	}
	token := windows.GetCurrentProcessToken()
	if token.IsElevated() {
		if os.Args[len(os.Args)-1] == "restricted-test" {
			t.Fatal("test child was still elevated")
		}
		linked, err := token.GetLinkedToken()
		if err != nil {
			t.Skipf("requires a non-elevated desktop user: %v", err)
		}
		defer linked.Close()
		user, err := linked.GetTokenUser()
		if err != nil || linked.IsElevated() || user.User.Sid.String() != sid {
			t.Fatal("linked token is not a limited token of the same user")
		}
		ctx, cancel := context.WithTimeout(t.Context(), time.Minute)
		defer cancel()
		test := exec.CommandContext(ctx, exe, "-test.run=^TestWindowsCommand$", "-test.v", "--", "restricted-test")
		test.SysProcAttr = &syscall.SysProcAttr{Token: syscall.Token(linked)}
		output, err := test.CombinedOutput()
		t.Logf("%s", output)
		if errors.Is(err, windows.ERROR_PRIVILEGE_NOT_HELD) {
			t.Skipf("rerun from a non-elevated desktop: %v", err)
		}
		if err != nil || !bytes.Contains(output, []byte("PASS: TestWindowsCommand/")) {
			t.Fatalf("non-elevated command tests failed: %v", err)
		}
		return
	}
	if err := ValidateWindowsAccount(sid, name); err != nil {
		t.Fatalf("expected an ordinary desktop user: %v", err)
	}
	start := func(t *testing.T, line string, cols, rows int) (*WindowsCommand, context.CancelFunc) {
		t.Helper()
		ctx, cancel := context.WithTimeout(t.Context(), 15*time.Second)
		t.Cleanup(cancel)
		cmd, err := StartWindowsCommand(ctx, sid, name, line, cols, rows)
		if err != nil {
			t.Fatal(err)
		}
		t.Cleanup(func() { cmd.Close() })
		return cmd, cancel
	}

	t.Run("exec", func(t *testing.T) {
		t.Setenv("TBOX_TEST_PARENT_ONLY", "private")
		// cmd.exe makes the entire remainder of an IF line conditional.
		cmd, _ := start(t, `set /p "TBOX_STDIN="&set TBOX_STDIN&echo streamed 1>&2`+
			`&if defined TBOX_TEST_PARENT_ONLY (exit /b 1) else (exit /b 23)`, 0, 0)
		var stdout, stderr bytes.Buffer
		var drain sync.WaitGroup
		drain.Go(func() { io.Copy(&stdout, cmd.Stdout) })
		drain.Go(func() { io.Copy(&stderr, cmd.Stderr) })
		if _, err := io.WriteString(cmd.Stdin, "test input\r\n"); err != nil {
			t.Fatal(err)
		}
		cmd.Stdin.Close()
		code, err := cmd.Wait()
		drain.Wait()
		if err != nil || code != 23 || strings.TrimSpace(stdout.String()) != "TBOX_STDIN=test input" ||
			strings.TrimSpace(stderr.String()) != "streamed" {
			t.Fatalf("exit %d, %v, stdout %q, stderr %q", code, err, stdout.String(), stderr.String())
		}
		if err := cmd.Close(); err != nil {
			t.Fatal(err)
		}
	})

	t.Run("pty", func(t *testing.T) {
		cmd, _ := start(t, "", 80, 25)
		if cmd.Stderr != nil {
			t.Fatal("unexpected separate PTY stderr")
		}
		var stdout bytes.Buffer
		var drain sync.WaitGroup
		drain.Go(func() { io.Copy(&stdout, cmd.Stdout) })
		if err := cmd.Resize(110, 40); err != nil {
			t.Fatal(err)
		}
		if _, err := io.WriteString(cmd.Stdin, "echo TBOX-PTY\rexit 19\r"); err != nil {
			t.Fatal(err)
		}
		code, err := cmd.Wait()
		drain.Wait()
		if err != nil || code != 19 || !strings.Contains(stdout.String(), "TBOX-PTY") {
			t.Fatalf("PTY exit %d, %v, output length %d", code, err, stdout.Len())
		}
		if !errors.Is(cmd.Resize(110, 40), os.ErrClosed) {
			t.Fatal("resize after exit")
		}
	})

	t.Run("cancelTree", func(t *testing.T) {
		reader, writer, err := os.Pipe()
		if err != nil {
			t.Fatal(err)
		}
		defer reader.Close()
		defer writer.Close()
		if err := windows.SetHandleInformation(windows.Handle(writer.Fd()), windows.HANDLE_FLAG_INHERIT, windows.HANDLE_FLAG_INHERIT); err != nil {
			t.Fatal(err)
		}
		cmd, cancel := start(t, `"`+exe+`" -test.run=^TestWindowsJobChild$ -- tbox-wait`, 0, 0)
		writer.Close()
		var pid uint32
		if _, err := fmt.Fscan(cmd.Stdout, &pid); err != nil {
			t.Fatal(err)
		}
		child, err := windows.OpenProcess(windows.SYNCHRONIZE, false, pid)
		if err != nil {
			t.Fatal(err)
		}
		defer windows.CloseHandle(child)
		// EOF while the child is still alive proves the unrelated inheritable
		// writer was omitted from this session's allow-list.
		var b [1]byte
		if _, err := reader.Read(b[:]); err != io.EOF {
			t.Fatalf("unexpected pipe state: %v", err)
		}
		if status, err := windows.WaitForSingleObject(child, 0); err != nil || status != uint32(windows.WAIT_TIMEOUT) {
			t.Fatalf("child already terminated: %d, %v", status, err)
		}
		cancel()
		if status, err := windows.WaitForSingleObject(child, 3000); err != nil || status != windows.WAIT_OBJECT_0 {
			t.Fatalf("child still alive after cancellation: %d, %v", status, err)
		}
		if _, err := cmd.Wait(); err != nil {
			t.Fatal(err)
		}
	})
}

func TestWindowsJobChild(t *testing.T) {
	if os.Args[len(os.Args)-1] != "tbox-wait" {
		return
	}
	// Independently inspect the actual grandchild of cmd.exe. The parent
	// validates the identity and login session before testing disconnection.
	token := windows.GetCurrentProcessToken()
	groups, err := token.GetTokenGroups()
	if err != nil || token.IsElevated() {
		t.Fatal("expected an ordinary process token")
	}
	for _, group := range groups.AllGroups() {
		if group.Sid.IsWellKnown(windows.WinBuiltinAdministratorsSid) &&
			group.Attributes&(windows.SE_GROUP_ENABLED|windows.SE_GROUP_USE_FOR_DENY_ONLY) != windows.SE_GROUP_USE_FOR_DENY_ONLY {
			t.Fatal("child can enable Administrators")
		}
	}
	var info struct {
		label windows.Tokenmandatorylabel
		data  [68]byte // SECURITY_MAX_SID_SIZE
	}
	var size uint32
	if err := windows.GetTokenInformation(token, windows.TokenIntegrityLevel, (*byte)(unsafe.Pointer(&info)),
		uint32(unsafe.Sizeof(info)), &size); err != nil || !info.label.Label.Sid.IsWellKnown(windows.WinMediumLabelSid) {
		t.Fatal("child does not run with medium integrity")
	}
	sid, _ := windowsTestAccount(t)
	fmt.Println(os.Getpid(), sid, windowsTestSession(t))
	time.Sleep(20 * time.Second)
}
