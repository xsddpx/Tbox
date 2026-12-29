namespace Tbox.Core;

public sealed record HotkeySettings(bool Control = true, bool Alt = false, bool Shift = false, bool Windows = false, int Key = 0x47)
{
    public string DisplayText
    {
        get
        {
            var parts = new List<string>();
            if (Control) parts.Add("Ctrl");
            if (Alt) parts.Add("Alt");
            if (Shift) parts.Add("Shift");
            if (Windows) parts.Add("Win");
            parts.Add(((char)Key).ToString().ToUpperInvariant());
            return string.Join(" + ", parts);
        }
    }
}

public sealed record AppSettings
{
    public bool FolderJumpEnabled { get; init; } = true;
    // Opt in separately, including when upgrading settings that already contain a key combination.
    public bool FolderJumpHotkeyEnabled { get; init; }
    public bool ShowFolderJumpBar { get; init; } = true;
    public bool NewFolderWithSelectionEnabled { get; init; } = true;
    public string[]? FavoriteFolders { get; init; }
    public string[]? RecentFolderJumps { get; init; }
    public bool ScreenPasteEnabled { get; init; } = true;
    public bool TakeOverSystemScreenshotShortcut { get; init; }
    public string? ScreenCaptureCacheDirectory { get; init; }
    public bool StartWithWindows { get; init; }
    public bool ShowFailureNotifications { get; init; } = true;
    // Keep awake (AWAKE-001–003): remembered across restarts like PowerToys Awake.
    public bool KeepAwakeEnabled { get; init; }
    public bool KeepAwakeDisplay { get; init; } = true;
    public bool KeepAwakeLidClosed { get; init; }
    public string[]? FavoriteTools { get; init; }
    public bool ShelfBarAutoHide { get; init; }
    public bool ShelfAutoPlay { get; init; } = true;
    public bool ShelfCollapseAfterPin { get; init; } = true;
    public bool ShelfPrivate { get; init; }
    public string AppTheme { get; init; } = "system";
    public HotkeySettings FolderJumpHotkey { get; init; } = new();
    // Shared desktop app: global shortcuts chosen in the main window; unset entries use the platform defaults.
    public HotkeyBindings? Hotkeys { get; init; }
    public QuickLookSettings QuickLook { get; init; } = new();
    public bool WindowTopmostEnabled { get; init; }
    public bool WindowTopmostBorder { get; init; } = true;
}
