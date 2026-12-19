using LibVLCSharp.Shared;
using System.Runtime.InteropServices;

namespace Tbox.Desktop.Models;

internal static class MediaRuntime
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private static bool _macPluginEnvPrepared;
    private static string? _macPluginEnvRoot;

    // POSIX setenv mutates global environ and is not thread-safe against concurrent getenv/Process.Start.
    // Call once during early main-thread app startup before background threads spin up.
    internal static void PrepareEnvironment()
    {
        if (!OperatingSystem.IsMacOS()) return;
        lock (Gate)
        {
            var custom = Environment.GetEnvironmentVariable("TBOX_VLC_DIRECTORY");
            var root = custom ?? Path.Combine(AppContext.BaseDirectory, "ThirdParty", "VLC");
            if (!Directory.Exists(root)) return;
            if (_macPluginEnvPrepared && string.Equals(_macPluginEnvRoot, root, StringComparison.Ordinal)) return;
            if (SetEnvironment("VLC_PLUGIN_PATH", Path.Combine(root, "plugins"), 1) == 0)
            {
                _macPluginEnvPrepared = true;
                _macPluginEnvRoot = root;
            }
        }
    }

    public static LibVLC Create()
    {
        lock (Gate)
        {
            if (!_initialized)
            {
                var custom = Environment.GetEnvironmentVariable("TBOX_VLC_DIRECTORY");
                if (OperatingSystem.IsMacOS())
                {
                    var root = custom ?? Path.Combine(AppContext.BaseDirectory, "ThirdParty", "VLC");
                    if (!Directory.Exists(root)) throw new DirectoryNotFoundException("录屏回放组件缺失，仍可保存母版。");
                    if (!_macPluginEnvPrepared || !string.Equals(_macPluginEnvRoot, root, StringComparison.Ordinal))
                    {
                        // Fallback when Create() is called directly in tests or with a custom TBOX_VLC_DIRECTORY.
                        if (SetEnvironment("VLC_PLUGIN_PATH", Path.Combine(root, "plugins"), 1) != 0)
                            throw new InvalidOperationException("无法设置回放组件目录。");
                        _macPluginEnvPrepared = true;
                        _macPluginEnvRoot = root;
                    }
                    LibVLCSharp.Shared.Core.Initialize(Path.Combine(root, "lib"));
                }
                else LibVLCSharp.Shared.Core.Initialize(custom);
                _initialized = true;
            }
        }
        return new LibVLC("--no-video-title-show", "--no-metadata-network-access");
    }

    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "setenv")]
    private static extern int SetEnvironment([MarshalAs(UnmanagedType.LPUTF8Str)] string name,
        [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int overwrite);
}
