package main

import (
	"context"
	"io"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"unicode/utf8"
	"unsafe"

	"golang.org/x/sys/windows"
	"tailscale.com/util/winutil"
)

// ValidateWindowsAccount checks the process token, which is also the token
// CreateProcess uses. Never launch under a supplied or impersonated identity.
func ValidateWindowsAccount(sid, username string) error {
	token := windows.GetCurrentProcessToken()
	user, err := token.GetTokenUser()
	if err != nil {
		return err
	}
	id := user.User.Sid
	if sid == "" || username == "" || id.String() != sid || id.IsWellKnown(windows.WinLocalSystemSid) ||
		id.IsWellKnown(windows.WinLocalServiceSid) || id.IsWellKnown(windows.WinNetworkServiceSid) ||
		id.IsWellKnown(windows.WinAnonymousSid) {
		return os.ErrPermission
	}
	// Token.IsElevated also returns false on a failed query. Fail closed instead.
	for _, class := range []uint32{windows.TokenElevation, windows.TokenSessionId} {
		var value, size uint32
		if err := windows.GetTokenInformation(token, class, (*byte)(unsafe.Pointer(&value)), 4, &size); err != nil {
			return err
		}
		if size != 4 || (class == windows.TokenElevation && value != 0) || (class == windows.TokenSessionId && value == 0) {
			return os.ErrPermission
		}
	}
	groups, err := token.GetTokenGroups()
	if err != nil {
		return err
	}
	for _, group := range groups.AllGroups() {
		if group.Attributes&windows.SE_GROUP_ENABLED != 0 && (group.Sid.IsWellKnown(windows.WinBuiltinAdministratorsSid) ||
			group.Sid.IsWellKnown(windows.WinBuiltinGuestsSid) || group.Sid.IsWellKnown(windows.WinServiceSid)) {
			return os.ErrPermission
		}
	}
	login, _, kind, err := id.LookupAccount("")
	if err != nil {
		return err
	}
	if kind != windows.SidTypeUser || !strings.EqualFold(login, username) {
		return os.ErrPermission
	}
	return nil
}

// Callers drain Stdout and Stderr concurrently with Wait, then Close. A
// pseudoconsole has a single output stream, so its Stderr is nil.
type WindowsCommand struct {
	Stdin          io.WriteCloser
	Stdout, Stderr io.ReadCloser

	ptyMu              sync.Mutex
	pty                windows.Handle
	job                windows.Handle
	endJob, closePipes sync.Once
	done               chan struct{}
	code               uint32
	waitErr            error
}

func terminalCoord(cols, rows int) (windows.Coord, error) {
	if cols < 1 || rows < 1 || cols > 4096 || rows > 4096 || cols*rows > 1<<20 {
		return windows.Coord{}, os.ErrInvalid
	}
	return windows.Coord{X: int16(cols), Y: int16(rows)}, nil
}

func (c *WindowsCommand) Resize(cols, rows int) error {
	size, err := terminalCoord(cols, rows)
	if err != nil {
		return err
	}
	c.ptyMu.Lock()
	defer c.ptyMu.Unlock()
	if c.pty == 0 {
		return os.ErrClosed
	}
	return windows.ResizePseudoConsole(c.pty, size)
}

func (c *WindowsCommand) connectPipes(si *winutil.StartupInfoBuilder, cols, rows int) error {
	var in, out, stderr windows.Handle
	// Only transfer ownership of these child handles if SetStdHandles succeeds.
	defer func() {
		for _, h := range [...]windows.Handle{in, out, stderr} {
			if h != 0 {
				windows.CloseHandle(h)
			}
		}
	}()
	var parent windows.Handle
	if err := windows.CreatePipe(&in, &parent, nil, 0); err != nil {
		return err
	}
	c.Stdin = os.NewFile(uintptr(parent), "session stdin")
	if err := windows.CreatePipe(&parent, &out, nil, 0); err != nil {
		return err
	}
	c.Stdout = os.NewFile(uintptr(parent), "session stdout")
	if cols != 0 || rows != 0 {
		size, err := terminalCoord(cols, rows)
		if err != nil {
			return err
		}
		// Keep the output pipe separate from the console handle. On recent
		// Windows releases ClosePseudoConsole can return before the final output.
		if err := windows.CreatePseudoConsole(size, in, out, 0, &c.pty); err != nil {
			return err
		}
		if err := si.SetStdHandles(0, 0, 0); err != nil {
			return err
		}
		return si.SetPseudoConsole(c.pty)
	}
	if err := windows.CreatePipe(&parent, &stderr, nil, 0); err != nil {
		return err
	}
	c.Stderr = os.NewFile(uintptr(parent), "session stderr")
	if err := si.SetStdHandles(in, out, stderr); err != nil {
		return err
	}
	in, out, stderr = 0, 0, 0
	return nil
}

func StartWindowsCommand(ctx context.Context, sid, username, command string, cols, rows int) (*WindowsCommand, error) {
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	if err := ValidateWindowsAccount(sid, username); err != nil {
		return nil, err
	}
	if !utf8.ValidString(command) {
		return nil, os.ErrInvalid
	}

	system, err := windows.GetSystemDirectory()
	if err != nil {
		return nil, err
	}
	path := filepath.Join(system, "cmd.exe")
	app, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return nil, err
	}
	line := `"` + path + `" /d`
	if command != "" {
		// /s strips exactly the outer pair; preserve the command's own quotes.
		line += ` /s /c "` + command + `"`
	}
	args, err := windows.UTF16FromString(line)
	if err != nil || len(args) > 8192 {
		return nil, os.ErrInvalid
	}

	// Use the logged-in user's profile environment, never the bridge's environment.
	var token windows.Token
	if err := windows.OpenProcessToken(windows.CurrentProcess(), windows.TOKEN_QUERY|windows.TOKEN_DUPLICATE, &token); err != nil {
		return nil, err
	}
	defer token.Close()
	profile, err := token.GetUserProfileDirectory()
	if err != nil {
		return nil, err
	}
	dir, err := windows.UTF16PtrFromString(profile)
	if err != nil {
		return nil, err
	}
	var env *uint16
	if err := windows.CreateEnvironmentBlock(&env, token, false); err != nil {
		return nil, err
	}
	defer windows.DestroyEnvironmentBlock(env)

	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return nil, err
	}
	c := &WindowsCommand{job: job, done: make(chan struct{}), code: 255}
	var info windows.ProcessInformation
	defer func() {
		if info.Process == 0 {
			c.stop()
			c.closeConsole()
		}
	}()
	var limits windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	limits.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err := windows.SetInformationJobObject(job, windows.JobObjectExtendedLimitInformation,
		uintptr(unsafe.Pointer(&limits)), uint32(unsafe.Sizeof(limits))); err != nil {
		return nil, err
	}

	// The job and the explicit handle list take effect atomically at creation.
	// No runnable child exists outside the session's job, even during startup.
	var sib winutil.StartupInfoBuilder
	defer sib.Close()
	if err := sib.AssignToJob(job); err != nil {
		return nil, err
	}
	if err := c.connectPipes(&sib, cols, rows); err != nil {
		return nil, err
	}
	startup, inherit, flags, err := sib.Resolve()
	if err != nil {
		return nil, err
	}
	if c.pty == 0 {
		flags |= windows.CREATE_NO_WINDOW
	}
	if err := ctx.Err(); err != nil {
		return nil, err
	}
	if err := windows.CreateProcess(app, &args[0], nil, nil, inherit, flags, env, dir, startup, &info); err != nil {
		return nil, err
	}
	windows.CloseHandle(info.Thread)
	stop := context.AfterFunc(ctx, c.stop)
	go func() {
		defer close(c.done)
		defer stop()
		_, c.waitErr = windows.WaitForSingleObject(info.Process, windows.INFINITE)
		if c.waitErr == nil {
			c.waitErr = windows.GetExitCodeProcess(info.Process, &c.code)
		}
		windows.CloseHandle(info.Process)
		c.killTree()
		c.closeConsole()
	}()
	return c, nil
}

func (c *WindowsCommand) closeConsole() {
	c.ptyMu.Lock()
	defer c.ptyMu.Unlock()
	if c.pty != 0 {
		windows.ClosePseudoConsole(c.pty)
		c.pty = 0
	}
}

func (c *WindowsCommand) killTree() {
	c.endJob.Do(func() { windows.CloseHandle(c.job) })
}

func (c *WindowsCommand) stop() {
	c.killTree()
	c.closePipes.Do(func() {
		for _, stream := range []io.Closer{c.Stdout, c.Stderr, c.Stdin} {
			if stream != nil {
				stream.Close()
			}
		}
	})
}

func (c *WindowsCommand) Wait() (uint32, error) {
	<-c.done
	return c.code, c.waitErr
}

func (c *WindowsCommand) Close() error {
	c.stop()
	<-c.done
	return c.waitErr
}
