package main

import (
	"bufio"
	"context"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"strings"
	"sync"
	"unsafe"

	"golang.org/x/crypto/ssh"
	"golang.org/x/sys/windows"
)

func runReceiver(mode string, child bool) bool {
	if mode != "--receive" && mode != "--check-receive" {
		return false
	}
	token := windows.GetCurrentProcessToken()
	owner, err := inspectDesktopToken(token)
	if err != nil {
		return false
	}
	// An elevated parent must not consume any stdin, even the first byte.
	// The fixed child marker prevents recursion; it never relaxes any checks.
	if verifyOrdinaryToken(token, owner) != nil {
		return !child && launchLimitedReceiver(mode, owner)
	}
	if mode == "--receive" {
		return windowsReceiver(os.Stdin, os.Stdout)
	}
	var probe struct{ Account, Login string }
	line, err := bufio.NewReaderSize(os.Stdin, maxReceiverHeader).ReadSlice('\n')
	if err != nil || json.Unmarshal(line, &probe) != nil ||
		ValidateWindowsAccount(probe.Account, probe.Login) != nil {
		return false
	}
	_, err = io.WriteString(os.Stdout, "OK\n")
	return err == nil
}

func windowsReceiver(in io.Reader, out io.Writer) bool {
	reader := bufio.NewReaderSize(in, maxReceiverHeader)
	cfg, err := readReceiverHeader(reader)
	if err != nil || ValidateWindowsAccount(cfg.Account, cfg.Login) != nil {
		return false
	}
	host, err := cfg.readHostKey()
	if err != nil {
		return false
	}
	server, err := cfg.serverConfig(host)
	if err != nil {
		return false
	}
	home, err := os.UserHomeDir()
	if err != nil || !filepath.IsAbs(home) {
		return false
	}
	r := receiver{config: server, home: home, shell: cfg.runWindowsShell}
	return r.pipes(reader, out)
}

// Never follow a junction to find the key. Check attributes and the DACL on
// the open handle whose bytes will actually be used, not just the file name.
func (cfg receiverConfig) readHostKey() (ssh.Signer, error) {
	path := cfg.HostKeyPath
	if !filepath.IsAbs(path) || len(filepath.VolumeName(path)) != 2 ||
		filepath.Clean(path) != path || strings.Contains(path[2:], ":") {
		return nil, errReceiver
	}
	for dir := filepath.Dir(path); ; dir = filepath.Dir(dir) {
		p, err := windows.UTF16PtrFromString(dir)
		if err != nil {
			return nil, err
		}
		attrs, err := windows.GetFileAttributes(p)
		if err != nil || attrs&windows.FILE_ATTRIBUTE_REPARSE_POINT != 0 {
			return nil, errReceiver
		}
		if dir == filepath.Dir(dir) {
			break
		}
	}
	p, err := windows.UTF16PtrFromString(path)
	if err != nil {
		return nil, err
	}
	h, err := windows.CreateFile(p, windows.GENERIC_READ, windows.FILE_SHARE_READ, nil,
		windows.OPEN_EXISTING, windows.FILE_FLAG_OPEN_REPARSE_POINT, 0)
	if err != nil {
		return nil, err
	}
	f := os.NewFile(uintptr(h), path)
	defer f.Close()
	var info windows.ByHandleFileInformation
	if windows.GetFileInformationByHandle(h, &info) != nil || info.NumberOfLinks != 1 ||
		info.FileAttributes&(windows.FILE_ATTRIBUTE_REPARSE_POINT|windows.FILE_ATTRIBUTE_DIRECTORY) != 0 ||
		!privateHostKey(h, cfg.Account) {
		return nil, errReceiver
	}
	raw, err := io.ReadAll(io.LimitReader(f, 16385))
	defer clear(raw)
	if err != nil || len(raw) > 16384 {
		return nil, errReceiver
	}
	return ssh.ParsePrivateKey(raw)
}

func privateHostKey(h windows.Handle, account string) bool {
	sd, err := windows.GetSecurityInfo(h, windows.SE_FILE_OBJECT,
		windows.OWNER_SECURITY_INFORMATION|windows.DACL_SECURITY_INFORMATION)
	if err != nil {
		return false
	}
	owner, _, err := sd.Owner()
	if err != nil || owner == nil || owner.String() != account {
		return false
	}
	acl, _, err := sd.DACL()
	if err != nil || acl == nil {
		return false
	}
	for i := uint32(0); i < uint32(acl.AceCount); i++ {
		var ace *windows.ACCESS_ALLOWED_ACE
		if windows.GetAce(acl, i, &ace) != nil {
			return false
		}
		if ace.Header.AceType == windows.ACCESS_DENIED_ACE_TYPE {
			continue
		}
		if ace.Header.AceType != windows.ACCESS_ALLOWED_ACE_TYPE {
			return false
		}
		sid := (*windows.SID)(unsafe.Pointer(&ace.SidStart))
		if !sid.Equals(owner) && !sid.IsWellKnown(windows.WinLocalSystemSid) &&
			!sid.IsWellKnown(windows.WinBuiltinAdministratorsSid) {
			return false
		}
	}
	return true
}

func (cfg receiverConfig) runWindowsShell(ctx context.Context, ch ssh.Channel, command string,
	size terminalSize, resizes <-chan terminalSize) (uint32, error) {
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	cmd, err := StartWindowsCommand(ctx, cfg.Account, cfg.Login, command, int(size.Width), int(size.Height))
	if err != nil {
		return 0, err
	}
	defer cmd.Close()
	go func(stdin io.WriteCloser) {
		io.Copy(stdin, ch)
		// A half-closed SSH input is not a disconnected session. Closing
		// ConPTY's input kills the console, even for a running command.
		// The job owns the PTY until process exit or channel cancellation.
		if !size.valid() {
			stdin.Close()
		}
	}(cmd.Stdin)
	if size.valid() {
		go func() {
			for {
				select {
				case <-ctx.Done():
					return
				case s := <-resizes:
					if cmd.Resize(int(s.Width), int(s.Height)) != nil {
						return
					}
				}
			}
		}()
	}
	// A pseudoconsole may block during shutdown unless its output is drained.
	var output sync.WaitGroup
	drain := func(dst io.Writer, src io.Reader) {
		if _, err := io.Copy(dst, src); err != nil {
			cancel()
		}
	}
	output.Go(func() { drain(ch, cmd.Stdout) })
	if cmd.Stderr != nil {
		output.Go(func() { drain(ch.Stderr(), cmd.Stderr) })
	}
	code, err := cmd.Wait()
	output.Wait()
	return code, err
}
