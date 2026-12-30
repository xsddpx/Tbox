using System.Runtime.InteropServices;
using Tbox.Core;

namespace Tbox.Desktop.Platform;

internal sealed class MacKeepAwake(string stateDirectory) : IKeepAwake
{
    private const string HelperMarker = "/private/var/db/com.xsddpx.tbox.lid-sleep";
    private const int ServiceUnavailable = -2; // LidSleepReply.unavailable
    private readonly string _legacyMarker = Path.Combine(stateDirectory, "keep-awake-sleep-disabled");
    private readonly SemaphoreSlim _sync = new(1, 1);
    private KeepAwakeRequest _applied = KeepAwakeRequest.None;
    private volatile bool _disposed;

    public bool HasLid { get; } = NativeHasLid() != 0;
    public bool LidNeedsAuthorization => true;
    public SystemSleepStatus SystemSleep => NativeSleepDisabled() switch
    {
        0 => SystemSleepStatus.Normal,
        1 => SystemSleepStatus.Disabled,
        _ => SystemSleepStatus.Unknown
    };

    public async Task<KeepAwakeResult> ApplyAsync(KeepAwakeRequest request)
    {
        await _sync.WaitAsync();
        try
        {
            if (_disposed) return new KeepAwakeResult(KeepAwakeRequest.None);
            var changingDisplay = request.Display != _applied.Display;
            var held = NativeKeepAwake(request.System ? 1 : 0, request.Display ? 1 : 0);
            _applied = new KeepAwakeRequest((held & 1) != 0, (held & 2) != 0, _applied.Lid);
            var wantLid = _applied.System && request.Lid && HasLid;
            // Changing display brightness policy must not undo an external change to lid sleep.
            if (changingDisplay && wantLid && _applied.Lid) return new KeepAwakeResult(_applied);
            var legacyChange = File.Exists(_legacyMarker);
            var needsRestore = legacyChange || File.Exists(HelperMarker);
            if (wantLid || needsRestore || _applied.Lid)
            {
                if (await Task.Run(NativeLidApproved) == 0)
                {
                    return Pending(LidServiceState.RequiresApproval);
                }

                var status = await Task.Run(() => NativeLidApply(wantLid ? 1 : 0, legacyChange ? 1 : 0));
                if (status == ServiceUnavailable) return Pending(LidServiceState.Unavailable);
                if (status < 0)
                {
                    _applied = _applied with { Lid = false };
                    var message = wantLid ? "后台组件未能开启合盖唤醒，请重试。" : "后台组件未能确认已恢复睡眠，请检查系统设置。";
                    return new KeepAwakeResult(_applied, message);
                }

                _applied = _applied with { Lid = status == 1 };
                // An older helper can report success without checking the resulting power setting.
                if (!wantLid && needsRestore && SystemSleep != SystemSleepStatus.Normal)
                {
                    return new KeepAwakeResult(_applied, "未能确认合盖睡眠已恢复，请检查「保持唤醒」。");
                }
                if (legacyChange) ClearLegacyMarker();
            }

            return new KeepAwakeResult(_applied, request.System && !_applied.System ? "系统拒绝保持唤醒。" : null);
        }
        finally { _sync.Release(); }
    }

    private KeepAwakeResult Pending(LidServiceState state)
    {
        // No live connection means we cannot claim the lease, even if sleep is still disabled.
        _applied = _applied with { Lid = false };
        return new KeepAwakeResult(_applied, LidService: state);
    }

    public async Task<KeepAwakeResult> RestoreSystemSleepAsync()
    {
        await _sync.WaitAsync();
        try
        {
            var sleep = SystemSleep;
            if (_disposed || sleep == SystemSleepStatus.Unknown) return new(_applied, "无法确认合盖睡眠状态，请重试。");
            if (sleep == SystemSleepStatus.Normal) return new(_applied);
            if (await Task.Run(NativeLidApproved) == 0)
                return new(_applied, RequestLidApproval() ?? "请在「登录项与扩展」中允许 Tbox 在后台运行，再点击恢复。");

            // Only an explicit user action may adopt an unmarked setting. The existing recovery
            // operation works with helpers still running from before an in-place upgrade.
            var status = await Task.Run(() => NativeLidApply(0, 1));
            if (status == ServiceUnavailable) return Pending(LidServiceState.Unavailable);
            if (status != 0 || SystemSleep != SystemSleepStatus.Normal)
                return new(_applied, "未能确认系统已允许睡眠，请检查后台权限后重试。");
            _applied = _applied with { Lid = false };
            if (File.Exists(_legacyMarker)) ClearLegacyMarker();
            return new(_applied);
        }
        finally { _sync.Release(); }
    }

    private void ClearLegacyMarker()
    {
        try { File.Delete(_legacyMarker); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("Legacy keep-awake marker delete failed: " + error.GetType().Name);
        }
    }

    public string? RequestLidApproval() =>
        NativeRequestLidApproval() == 0 ? null : "无法注册合盖唤醒后台组件。请从「应用程序」中打开 Tbox 后重试。";

    public void OpenLidSettings() => NativeOpenLidSettings();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var acquired = _sync.Wait(TimeSpan.FromSeconds(2));
        try
        {
            NativeKeepAwake(0, 0);
            if (_applied.Lid)
            {
                try { NativeLidApply(0, 0); }
                catch (Exception error) { AppLog.Write("Keep awake lid release on dispose failed: " + error.GetType().Name); }
            }
            _applied = KeepAwakeRequest.None;
        }
        finally
        {
            if (acquired) _sync.Release();
        }
    }

    [DllImport("TboxNative", EntryPoint = "tbox_keep_awake")] private static extern int NativeKeepAwake(int system, int display);
    [DllImport("TboxNative", EntryPoint = "tbox_has_lid")] private static extern int NativeHasLid();
    [DllImport("TboxNative", EntryPoint = "tbox_system_sleep_disabled")] private static extern int NativeSleepDisabled();
    [DllImport("TboxNative", EntryPoint = "tbox_lid_sleep_approved")] private static extern int NativeLidApproved();
    [DllImport("TboxNative", EntryPoint = "tbox_lid_sleep_request_approval")] private static extern int NativeRequestLidApproval();
    [DllImport("TboxNative", EntryPoint = "tbox_lid_sleep_open_settings")] private static extern void NativeOpenLidSettings();
    [DllImport("TboxNative", EntryPoint = "tbox_lid_sleep_apply")] private static extern int NativeLidApply(int hold, int legacyChange);
}
