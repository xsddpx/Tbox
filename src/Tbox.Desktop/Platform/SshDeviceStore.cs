using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Tbox.Desktop.Platform;

// Only the enrolled device grant belongs here. A password is never a device credential.
internal sealed class SshDeviceStore(string directory)
{
    private const UnixFileMode PrivateDirectory = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
    private readonly DirectoryInfo _folder = new(Path.GetFullPath(directory));
    private string PathOnWindows => Path.Combine(_folder.FullName, "device.dpapi");
    private string ReceiverOff => Path.Combine(_folder.FullName, "receiver-off");
    private string LogoutPending => Path.Combine(_folder.FullName, "logout-pending");
    private static UnauthorizedAccessException Denied() => new("设备凭据目录或系统凭据存储不可用。");

    public void Prepare() => CheckStorage(true);

    // A zero-byte marker can only remove permissions. Record the decision before
    // asking the credential store to replace an older, possibly auto-enabled grant.
    internal void MarkRevocation(bool leaving)
    {
        CheckStorage(true);
        var path = leaving ? LogoutPending : ReceiverOff;
        if (HasMarker(path)) return;
        using var marker = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        marker.Flush(true);
    }

    private static bool HasMarker(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0 ||
                new FileInfo(path).Length != 0) throw Denied();
            return true;
        }
        catch (FileNotFoundException) { return false; }
    }

    private void ClearMarkers()
    {
        if (HasMarker(ReceiverOff)) File.Delete(ReceiverOff);
        if (HasMarker(LogoutPending)) File.Delete(LogoutPending);
    }

    public void Save(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object || ContainsPassword(document.RootElement))
            throw new InvalidDataException("仅允许保存设备授权信息。");
        CheckStorage(true);
        var data = Encoding.UTF8.GetBytes(json);
        try
        {
            if (OperatingSystem.IsMacOS()) MacItem(data);
            else if (OperatingSystem.IsWindows())
            {
                var encrypted = Dpapi(data, true);
                var temporary = new FileInfo(PathOnWindows + "." + Guid.NewGuid().ToString("N"));
                var security = new FileSecurity();
                SetPrivateAcl(security);
                var stream = temporary.Create(FileMode.CreateNew, FileSystemRights.Write, FileShare.None, 4096,
                    FileOptions.None, security);
                try
                {
                    using (stream)
                    {
                        stream.Write(encrypted);
                        stream.Flush(true);
                    }
                    RequirePrivateAcl(temporary.GetAccessControl());
                    File.Move(temporary.FullName, PathOnWindows, true);
                }
                finally { temporary.Delete(); }
            }
        }
        finally { CryptographicOperations.ZeroMemory(data); }
        ClearMarkers();
    }

    public string? Load()
    {
        if (!CheckStorage(false)) return null;
        var json = ReadCredential();
        if (json == null) return null;
        var leaving = HasMarker(LogoutPending);
        if (!leaving && !HasMarker(ReceiverOff)) return json;
        var grant = JsonNode.Parse(json)?.AsObject() ?? throw Denied();
        grant["LocalAccount"] = null;
        grant["FirstSync"] = false;
        if (leaving) grant["Leaving"] = true;
        return grant.ToJsonString();
    }

    private string? ReadCredential()
    {
        if (OperatingSystem.IsMacOS()) return MacItem();
        var data = Dpapi(File.ReadAllBytes(PathOnWindows), false);
        try { return Encoding.UTF8.GetString(data); }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    public void Delete()
    {
        if (!CheckStorage(false)) return;
        if (OperatingSystem.IsMacOS()) MacItem(delete: true);
        else File.Delete(PathOnWindows);
        ClearMarkers();
    }

    private static bool ContainsPassword(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(p =>
            p.Name.Equals("password", StringComparison.OrdinalIgnoreCase) || ContainsPassword(p.Value)),
        JsonValueKind.Array => element.EnumerateArray().Any(ContainsPassword),
        _ => false
    };

    private bool CheckStorage(bool create)
    {
        _folder.Refresh();
        for (DirectoryInfo? dir = _folder; dir != null; dir = dir.Parent)
            if (dir.LinkTarget != null || (dir.Exists && dir.Attributes.HasFlag(FileAttributes.ReparsePoint))) throw Denied();
        if (!_folder.Exists && !create) return false;
        if (OperatingSystem.IsMacOS())
        {
            if (!_folder.Exists) Directory.CreateDirectory(_folder.FullName, PrivateDirectory);
            _folder.Refresh();
            if (_folder.LinkTarget != null || _folder.UnixFileMode != PrivateDirectory) throw Denied();
            return true;
        }
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        if (!_folder.Exists)
        {
            var security = new DirectorySecurity();
            SetPrivateAcl(security);
            _folder.Create(security);
        }
        RequirePrivateAcl(_folder.GetAccessControl());
        var file = new FileInfo(PathOnWindows);
        if (file.LinkTarget != null || (file.Exists && file.Attributes.HasFlag(FileAttributes.ReparsePoint))) throw Denied();
        if (!file.Exists) return create;
        RequirePrivateAcl(file.GetAccessControl());
        return true;
    }

    [SupportedOSPlatform("windows")]
    internal static void ProtectNewKey(FileInfo file)
    {
        if (!file.Exists || file.LinkTarget != null || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) throw Denied();
        var existingOwner = file.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier));
        var security = new FileSecurity();
        SetPrivateAcl(security, existingOwner);
        file.SetAccessControl(security);
        RequirePrivateAcl(file.GetAccessControl());
    }

    [SupportedOSPlatform("windows")]
    private static void SetPrivateAcl(FileSystemSecurity security, IdentityReference? existingOwner = null)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw Denied();
        // ssh-keygen can grant Modify without WRITE_OWNER. Only request an owner write
        // on creation or when an elevated process created the key under Administrators.
        if (!owner.Equals(existingOwner)) security.SetOwner(owner);
        security.SetAccessRuleProtection(true, false);
        var inheritance = security is DirectorySecurity
            ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
        security.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            inheritance, PropagationFlags.None, AccessControlType.Allow));
    }

    [SupportedOSPlatform("windows")]
    private static void RequirePrivateAcl(FileSystemSecurity security)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw Denied();
        if (!Equals(security.GetOwner(typeof(SecurityIdentifier)), owner)) throw Denied();
        foreach (FileSystemAccessRule rule in security.GetAccessRules(true, true, typeof(SecurityIdentifier)))
        {
            var sid = (SecurityIdentifier)rule.IdentityReference;
            if (rule.AccessControlType == AccessControlType.Allow && !sid.Equals(owner) &&
                !sid.IsWellKnown(WellKnownSidType.LocalSystemSid) && !sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid))
                throw Denied();
        }
    }

    // No CRYPTPROTECT_LOCAL_MACHINE. Scope is the current Windows user, with UI forbidden.
    private static unsafe byte[] Dpapi(byte[] value, bool protect)
    {
        fixed (byte* bytes = value)
        {
            Blob input = new() { Length = value.Length, Data = (nint)bytes };
            var ok = protect ? CryptProtectData(in input, 0, 0, 0, 0, 1, out var output)
                : CryptUnprotectData(in input, 0, 0, 0, 0, 1, out output);
            if (!ok) throw Denied();
            var result = new Span<byte>((void*)output.Data, output.Length);
            try { return result.ToArray(); }
            finally { CryptographicOperations.ZeroMemory(result); LocalFree(output.Data); }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Blob { public int Length; public nint Data; }

    [DllImport("crypt32.dll")] private static extern bool CryptProtectData(in Blob input, nint description, nint entropy,
        nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("crypt32.dll")] private static extern bool CryptUnprotectData(in Blob input, nint description, nint entropy,
        nint reserved, nint prompt, int flags, out Blob output);
    [DllImport("kernel32.dll")] private static extern nint LocalFree(nint data);

    // The keychain service is separate from Tbox model credentials. Only a path digest identifies the account.
    private string? MacItem(byte[]? save = null, bool delete = false)
    {
        const string service = "Tbox SSH";
        const int notFound = -25300;
        var account = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(_folder.FullName)));
        if (SecKeychainCopyDefault(out var chain) != 0) throw Denied();
        try
        {
            int status = SecKeychainFindGenericPassword(chain, service.Length, service, account.Length, account,
                out var length, out var data, out var item);
            try
            {
                if (status == notFound)
                {
                    if (save != null && SecKeychainAddGenericPassword(chain, service.Length, service, account.Length,
                            account, save.Length, save, 0) != 0) throw Denied();
                    return null;
                }
                if (status != 0) throw Denied();
                if (delete) status = SecKeychainItemDelete(item);
                else if (save != null) status = SecKeychainItemModifyAttributesAndData(item, 0, save.Length, save);
                else return Marshal.PtrToStringUTF8(data, length);
                if (status != 0) throw Denied();
                return null;
            }
            finally
            {
                if (data != 0) SecKeychainItemFreeContent(0, data);
                if (item != 0) CFRelease(item);
            }
        }
        finally { CFRelease(chain); }
    }

    private const string Security = "/System/Library/Frameworks/Security.framework/Security";
    [DllImport(Security)] private static extern int SecKeychainCopyDefault(out nint chain);
    [DllImport(Security)] private static extern int SecKeychainFindGenericPassword(nint chain, int serviceLength,
        string service, int accountLength, string account, out int length, out nint data, out nint item);
    [DllImport(Security)] private static extern int SecKeychainAddGenericPassword(nint chain, int serviceLength,
        string service, int accountLength, string account, int length, byte[] data, nint item);
    [DllImport(Security)] private static extern int SecKeychainItemModifyAttributesAndData(nint item, nint attributes,
        int length, byte[] data);
    [DllImport(Security)] private static extern int SecKeychainItemFreeContent(nint attributes, nint data);
    [DllImport(Security)] private static extern int SecKeychainItemDelete(nint item);
    [DllImport("/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation")] private static extern void CFRelease(nint item);
}
