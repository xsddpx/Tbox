package main

import (
	"errors"
	"os"
	"runtime"
	"strings"
	"unsafe"

	"golang.org/x/sys/windows"
	"tailscale.com/util/winutil"
)

type desktopIdentity struct {
	sid, login string
	session    uint32
}

// This is a protocol label only. The token's SID identifies the actual user.
func receiverLogin(name string) (string, error) {
	if strings.TrimSpace(name) == "" || strings.EqualFold(name, "administrator") ||
		strings.EqualFold(name, "root") || name == "0" {
		return "", os.ErrPermission
	}
	if !loginPattern.MatchString(name) {
		return "tbox-user", nil
	}
	return name, nil
}

func tokenValue(token windows.Token, class uint32) (uint32, error) {
	var value, size uint32
	if err := windows.GetTokenInformation(token, class, (*byte)(unsafe.Pointer(&value)), 4, &size); err != nil {
		return 0, err
	}
	if size != 4 {
		return 0, os.ErrPermission
	}
	return value, nil
}

// Only allow a real interactive desktop user, including at the initial
// elevated entry point. Never obtain a token from another process or session.
func inspectDesktopToken(token windows.Token) (desktopIdentity, error) {
	var owner desktopIdentity
	session, err := tokenValue(token, windows.TokenSessionId)
	if err != nil || session == 0 {
		return owner, os.ErrPermission
	}
	if typ, err := tokenValue(token, windows.TokenType); err != nil || typ != windows.TokenPrimary {
		return owner, os.ErrPermission
	}
	if ui, err := tokenValue(token, windows.TokenUIAccess); err != nil || ui != 0 {
		return owner, os.ErrPermission
	}
	user, err := token.GetTokenUser()
	if err != nil {
		return owner, err
	}
	id := user.User.Sid
	if id.IsWellKnown(windows.WinLocalSystemSid) || id.IsWellKnown(windows.WinLocalServiceSid) ||
		id.IsWellKnown(windows.WinNetworkServiceSid) || id.IsWellKnown(windows.WinAnonymousSid) {
		return owner, os.ErrPermission
	}
	groups, err := token.GetTokenGroups()
	if err != nil {
		return owner, err
	}
	interactive := false
	for _, group := range groups.AllGroups() {
		if group.Attributes&windows.SE_GROUP_ENABLED == 0 {
			continue
		}
		if group.Sid.IsWellKnown(windows.WinBuiltinGuestsSid) || group.Sid.IsWellKnown(windows.WinServiceSid) {
			return owner, os.ErrPermission
		}
		interactive = interactive || group.Sid.IsWellKnown(windows.WinInteractiveSid) ||
			group.Sid.IsWellKnown(windows.WinRemoteLogonIdSid)
	}
	name, _, kind, err := id.LookupAccount("")
	if !interactive || err != nil || kind != windows.SidTypeUser {
		return owner, os.ErrPermission
	}
	login, err := receiverLogin(name)
	if err != nil {
		return owner, err
	}
	return desktopIdentity{id.String(), login, session}, nil
}

func privilegedGroup(sid *windows.SID) bool {
	for _, kind := range [...]windows.WELL_KNOWN_SID_TYPE{
		windows.WinBuiltinAdministratorsSid, windows.WinLocalAccountAndAdministratorSid,
		windows.WinBuiltinBackupOperatorsSid, windows.WinBuiltinAccountOperatorsSid,
		windows.WinBuiltinSystemOperatorsSid, windows.WinBuiltinPrintOperatorsSid,
		windows.WinBuiltinPowerUsersSid, windows.WinBuiltinNetworkConfigurationOperatorsSid,
		windows.WinBuiltinHyperVAdminsSid, windows.WinAccountDomainAdminsSid,
		windows.WinAccountEnterpriseAdminsSid, windows.WinAccountSchemaAdminsSid,
	} {
		if sid.IsWellKnown(kind) {
			return true
		}
	}
	return false
}

func hasIntegrity(token windows.Token, level windows.WELL_KNOWN_SID_TYPE) bool {
	var data [32]uintptr
	var size uint32
	if windows.GetTokenInformation(token, windows.TokenIntegrityLevel, (*byte)(unsafe.Pointer(&data[0])),
		uint32(unsafe.Sizeof(data)), &size) != nil || size < uint32(unsafe.Sizeof(windows.Tokenmandatorylabel{})) {
		return false
	}
	label := (*windows.Tokenmandatorylabel)(unsafe.Pointer(&data[0]))
	return label.Label.Sid != nil && label.Label.Sid.IsWellKnown(level)
}

// A disabled privilege could be re-enabled by an authenticated command. Check
// the complete set, not only the currently enabled subset.
func verifyPrivileges(token windows.Token, restricted bool) error {
	var p struct {
		Count      uint32
		Privileges [64]windows.LUIDAndAttributes
	}
	var size uint32
	if err := windows.GetTokenInformation(token, windows.TokenPrivileges, (*byte)(unsafe.Pointer(&p)),
		uint32(unsafe.Sizeof(p)), &size); err != nil {
		return err
	}
	if p.Count > uint32(len(p.Privileges)) || size != 4+p.Count*uint32(unsafe.Sizeof(p.Privileges[0])) {
		return os.ErrPermission
	}
	standard := []string{"SeChangeNotifyPrivilege"}
	if !restricted {
		standard = append(standard, "SeShutdownPrivilege", "SeUndockPrivilege", "SeIncreaseWorkingSetPrivilege", "SeTimeZonePrivilege")
	}
	allowed := make(map[windows.LUID]bool)
	for _, name := range standard {
		var luid windows.LUID
		p, _ := windows.UTF16PtrFromString(name)
		if err := windows.LookupPrivilegeValue(nil, p, &luid); err != nil {
			return err
		}
		allowed[luid] = true
	}
	for _, priv := range p.Privileges[:p.Count] {
		if !allowed[priv.Luid] {
			return os.ErrPermission
		}
	}
	return nil
}

func verifyOrdinaryToken(token windows.Token, expected desktopIdentity) error {
	actual, err := inspectDesktopToken(token)
	if err != nil || actual != expected {
		return os.ErrPermission
	}
	if elevated, err := tokenValue(token, windows.TokenElevation); err != nil || elevated != 0 {
		return errors.New("elevated receiver token")
	}
	if !hasIntegrity(token, windows.WinMediumLabelSid) {
		return errors.New("receiver requires medium integrity")
	}
	groups, err := token.GetTokenGroups()
	if err != nil {
		return err
	}
	for _, group := range groups.AllGroups() {
		if privilegedGroup(group.Sid) && (group.Attributes&windows.SE_GROUP_ENABLED != 0 ||
			group.Attributes&windows.SE_GROUP_USE_FOR_DENY_ONLY == 0) {
			return errors.New("privileged receiver group")
		}
	}
	return verifyPrivileges(token, false)
}

var createRestricted = windows.NewLazySystemDLL("advapi32.dll").NewProc("CreateRestrictedToken")

// An unsplit administrator token may default to Administrators as owner
// and grant access only to that group and SYSTEM. The filtered process can
// no longer use that group, including for objects created during startup.
// Set defaults on this temporary token only.
func setUserDefaults(token windows.Token, owner desktopIdentity) error {
	sid, err := windows.StringToSid(owner.sid)
	if err != nil {
		return err
	}
	if err := windows.SetTokenInformation(token, windows.TokenOwner, (*byte)(unsafe.Pointer(&sid)), uint32(unsafe.Sizeof(sid))); err != nil {
		return err
	}
	sd, err := windows.SecurityDescriptorFromString("D:(A;;GA;;;" + owner.sid + ")(A;;GA;;;SY)")
	if err != nil {
		return err
	}
	acl, _, err := sd.DACL()
	if err != nil || acl == nil {
		return os.ErrPermission
	}
	return windows.SetTokenInformation(token, windows.TokenDefaultDacl, (*byte)(unsafe.Pointer(&acl)), uint32(unsafe.Sizeof(acl)))
}

// Some local administrator desktops have no linked user token. Derive a
// temporary filtered primary token from this process only. Do not adjust the
// original token, session, account rights, UAC or machine settings.
func restrictedDesktopToken(source windows.Token, owner desktopIdentity) (windows.Token, error) {
	groups, err := source.GetTokenGroups()
	if err != nil {
		return 0, err
	}
	var disabled []windows.SIDAndAttributes
	for _, group := range groups.AllGroups() {
		if privilegedGroup(group.Sid) && group.Attributes&windows.SE_GROUP_USE_FOR_DENY_ONLY == 0 {
			disabled = append(disabled, windows.SIDAndAttributes{Sid: group.Sid})
		}
	}
	if len(disabled) == 0 || createRestricted.Find() != nil {
		return 0, os.ErrPermission
	}
	const disableMaxPrivilege = 1
	var filtered windows.Token
	ok, _, err := createRestricted.Call(uintptr(source), disableMaxPrivilege,
		uintptr(len(disabled)), uintptr(unsafe.Pointer(&disabled[0])), 0, 0, 0, 0, uintptr(unsafe.Pointer(&filtered)))
	runtime.KeepAlive(groups)
	if ok == 0 {
		return 0, err
	}
	medium, err := windows.CreateWellKnownSid(windows.WinMediumLabelSid)
	if err == nil {
		label := windows.Tokenmandatorylabel{Label: windows.SIDAndAttributes{Sid: medium, Attributes: windows.SE_GROUP_INTEGRITY}}
		err = windows.SetTokenInformation(filtered, windows.TokenIntegrityLevel, (*byte)(unsafe.Pointer(&label)), label.Size())
		runtime.KeepAlive(medium)
	}
	if err == nil {
		err = setUserDefaults(filtered, owner)
	}
	if err == nil {
		err = verifyOrdinaryToken(filtered, owner)
	}
	if err == nil {
		err = verifyPrivileges(filtered, true)
	}
	if err != nil {
		filtered.Close()
		return 0, err
	}
	return filtered, nil
}

func launchLimitedReceiver(mode string, owner desktopIdentity) bool {
	var source windows.Token
	const rights = windows.TOKEN_QUERY | windows.TOKEN_DUPLICATE | windows.TOKEN_ASSIGN_PRIMARY | windows.TOKEN_ADJUST_DEFAULT
	if windows.OpenProcessToken(windows.CurrentProcess(), rights, &source) != nil {
		return false
	}
	defer source.Close()
	if elevated, err := tokenValue(source, windows.TokenElevation); err != nil || elevated == 0 ||
		!hasIntegrity(source, windows.WinHighLabelSid) {
		return false
	}
	if linked, err := source.GetLinkedToken(); err == nil {
		defer linked.Close()
		if verifyOrdinaryToken(linked, owner) == nil {
			if started, ok := startLimitedChild(mode, linked, owner); started {
				return ok
			}
		}
	}
	filtered, err := restrictedDesktopToken(source, owner)
	if err != nil {
		return false
	}
	defer filtered.Close()
	_, ok := startLimitedChild(mode, filtered, owner)
	return ok
}

func duplicatePipe(f *os.File) (windows.Handle, error) {
	h := windows.Handle(f.Fd())
	if typ, err := windows.GetFileType(h); err != nil || typ != windows.FILE_TYPE_PIPE {
		return 0, os.ErrPermission
	}
	var copy windows.Handle
	self := windows.CurrentProcess()
	err := windows.DuplicateHandle(self, h, self, &copy, 0, false, windows.DUPLICATE_SAME_ACCESS)
	return copy, err
}

// Only the input and output pipes are passed. Start suspended in a kill-on-
// close job, verify the resulting process token and then allow it to read.
// Never retry a pipe after a child has started consuming its contents.
func startLimitedChild(mode string, token windows.Token, owner desktopIdentity) (started, ok bool) {
	exe, err := os.Executable()
	if err != nil || (mode != "--receive" && mode != "--check-receive") {
		return false, false
	}
	app, err := windows.UTF16PtrFromString(exe)
	if err != nil {
		return false, false
	}
	cmd, err := windows.UTF16PtrFromString(windows.ComposeCommandLine([]string{exe, mode, "--limited-child"}))
	if err != nil {
		return false, false
	}
	profile, err := token.GetUserProfileDirectory()
	if err != nil {
		return false, false
	}
	dir, err := windows.UTF16PtrFromString(profile)
	if err != nil {
		return false, false
	}
	var env *uint16
	if windows.CreateEnvironmentBlock(&env, token, false) != nil {
		return false, false
	}
	defer windows.DestroyEnvironmentBlock(env)
	job, err := windows.CreateJobObject(nil, nil)
	if err != nil {
		return false, false
	}
	defer windows.CloseHandle(job)
	var limits windows.JOBOBJECT_EXTENDED_LIMIT_INFORMATION
	limits.BasicLimitInformation.LimitFlags = windows.JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
	if _, err := windows.SetInformationJobObject(job, windows.JobObjectExtendedLimitInformation,
		uintptr(unsafe.Pointer(&limits)), uint32(unsafe.Sizeof(limits))); err != nil {
		return false, false
	}
	var startup winutil.StartupInfoBuilder
	defer startup.Close()
	if startup.AssignToJob(job) != nil {
		return false, false
	}
	in, err := duplicatePipe(os.Stdin)
	if err != nil {
		return false, false
	}
	out, err := duplicatePipe(os.Stdout)
	if err != nil {
		windows.CloseHandle(in)
		return false, false
	}
	if startup.SetStdHandles(in, out, 0) != nil {
		windows.CloseHandle(in)
		windows.CloseHandle(out)
		return false, false
	}
	si, inherit, flags, err := startup.Resolve()
	if err != nil || !inherit {
		return false, false
	}
	var proc windows.ProcessInformation
	if windows.CreateProcessAsUser(token, app, cmd, nil, nil, true,
		flags|windows.CREATE_SUSPENDED|windows.CREATE_NO_WINDOW, env, dir, si, &proc) != nil {
		return false, false
	}
	defer windows.CloseHandle(proc.Process)
	defer windows.CloseHandle(proc.Thread)
	var child windows.Token
	if windows.OpenProcessToken(proc.Process, windows.TOKEN_QUERY, &child) != nil {
		return false, false
	}
	defer child.Close()
	if verifyOrdinaryToken(child, owner) != nil {
		return false, false
	}
	if count, err := windows.ResumeThread(proc.Thread); err != nil || count != 1 {
		return true, false
	}
	wait, err := windows.WaitForSingleObject(proc.Process, windows.INFINITE)
	var status uint32
	return true, err == nil && wait == windows.WAIT_OBJECT_0 && windows.GetExitCodeProcess(proc.Process, &status) == nil && status == 0
}
