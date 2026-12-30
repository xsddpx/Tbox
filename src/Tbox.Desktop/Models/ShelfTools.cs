using Tbox.Desktop.Views;

namespace Tbox.Desktop.Models;

internal enum ShelfAction
{
    Capture, Record, Long, PastePin, CaptureSettings, Recognize, Pin, Annotate, Resize, Video, Animation, Grid, Trim, Frame,
    Translate, Folders, QuickLook, Topmost, Awake, Ssh, Settings, Import, Paste, Text, Library, Shortcuts, Models
}

internal sealed record ShelfTool(ShelfAction Action, string Title, IconKind Icon, string Category, string Keywords, MainPage? Page = null)
{
    internal const string EnableHint = "截图与贴图已关闭，点击前往设置开启";
    public bool RequiresCapture => Action is ShelfAction.Capture or ShelfAction.Record or ShelfAction.Long
        or ShelfAction.PastePin or ShelfAction.Recognize or ShelfAction.Pin or ShelfAction.Annotate;

    // Keep workspace actions available to search, existing shortcuts and the relevant card.
    public bool InDirectory => Page is not null and not MainPage.Settings ||
        Action is ShelfAction.Capture or ShelfAction.Record or ShelfAction.Recognize;
    public bool CanFavorite => Action != ShelfAction.Settings;

    public string Hint(bool captureEnabled, string? activity = null) =>
        RequiresCapture && !captureEnabled ? $"{Title} · {EnableHint}" : activity ?? Action switch
        {
            ShelfAction.Capture => $"{Title} · {ShortcutLabels.Capture}",
            ShelfAction.PastePin => $"{Title} · {ShortcutLabels.Pin}",
            ShelfAction.Video => "视频转换 · 转动图、宫格图、裁剪片段、提取单帧",
            ShelfAction.CaptureSettings => "截图与贴图 · 长截图、贴出剪贴板、最近截图和设置",
            _ => Title
        };

    public bool Matches(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
        .All(word => Title.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Keywords.Contains(word, StringComparison.OrdinalIgnoreCase) ||
            Category.StartsWith(word, StringComparison.OrdinalIgnoreCase));
}

internal static class ShelfTools
{
    // Never infer a shortcut from the current task, a running service or an empty list.
    public static IEnumerable<string> FavoriteIds(string[]? saved) =>
        (saved ?? []).Distinct(StringComparer.Ordinal);

    private static readonly ShelfTool[] All =
    [
        new(ShelfAction.Capture, "区域截图", IconKind.Capture, "屏幕", "截图 截屏 框选 screen capture jt jietu"),
        new(ShelfAction.Record, "录屏", IconKind.Record, "屏幕", "录制 record luping"),
        new(ShelfAction.CaptureSettings, "截图与贴图", IconKind.Sliders, "屏幕", "截图设置 最近 历史 缓存 保存位置 权限 快捷键", MainPage.Capture),
        new(ShelfAction.Resize, "图片缩放", IconKind.ImageResize, "图文与视频", "批量 调整尺寸 文件夹 resize tupian", MainPage.ImageResizer),
        new(ShelfAction.Video, "视频转换", IconKind.Film, "图文与视频", "转换 格式 MP4 视频转换", MainPage.VideoConverter),
        new(ShelfAction.Translate, "翻译", IconKind.Translate, "图文与视频", "translate fanyi", MainPage.Translation),
        new(ShelfAction.Recognize, "识别文字", IconKind.Ocr, "图文与视频", "离线 OCR AI 提取 文字识别"),
        new(ShelfAction.Folders, "文件夹跳转", IconKind.Jump, "桌面", "文件对话框 收藏 最近 folder", MainPage.Folders),
        new(ShelfAction.QuickLook, "速览", IconKind.QuickLook, "桌面", "预览 空格 peek", MainPage.QuickLook),
        new(ShelfAction.Topmost, "窗口置顶", IconKind.WindowTopmost, "桌面", "topmost", MainPage.WindowTopmost),
        new(ShelfAction.Awake, "保持唤醒", IconKind.Awake, "桌面", "合盖 常亮 睡眠 awake", MainPage.KeepAwake),
        new(ShelfAction.Ssh, "SSH 互连", IconKind.Ssh, "桌面", "设备 远程 终端 互联", MainPage.Ssh),
        new(ShelfAction.Long, "长截图", IconKind.Long, "截图与贴图", "屏幕 滚动拼接 长截屏 changjietu"),
        new(ShelfAction.PastePin, "贴出剪贴板", IconKind.Clipboard, "截图与贴图", "屏幕 贴图 文字 剪切板 paste"),
        new(ShelfAction.Annotate, "标注", IconKind.Pen, "截图与贴图", "画笔 马赛克 文字 箭头"),
        new(ShelfAction.Pin, "贴到屏幕", IconKind.Pin, "截图与贴图", "贴图 图片 文字 pin"),
        new(ShelfAction.Animation, "转动图", IconKind.Convert, "视频转换", "GIF WebP 转换"),
        new(ShelfAction.Grid, "宫格图", IconKind.ContactSheet, "视频转换", "多帧 contact sheet gg"),
        new(ShelfAction.Trim, "裁剪片段", IconKind.Cut, "视频转换", "剪辑 截取 MP4"),
        new(ShelfAction.Frame, "提取单帧", IconKind.Image, "视频转换", "抽帧 取帧 JPEG PNG"),
        new(ShelfAction.Import, "添加素材", IconKind.Plus, "暂存台", "导入 视频 图片"),
        new(ShelfAction.Paste, "粘贴到暂存台", IconKind.Import, "暂存台", "剪贴板 文字 图片 粘贴"),
        new(ShelfAction.Text, "添加文字", IconKind.Text, "暂存台", "输入 文本 text"),
        new(ShelfAction.Library, "全部素材", IconKind.Library, "暂存台", "素材网格 网格素材 网络素材 多选 列表"),
        new(ShelfAction.Shortcuts, "快捷键", IconKind.Keyboard, "暂存台", "键盘 shortcut"),
        new(ShelfAction.Settings, "设置", IconKind.Gear, "偏好设置", "开机启动 检查更新 反馈 preferences", MainPage.Settings),
        new(ShelfAction.Models, "模型服务", IconKind.Model, "偏好设置", "AI 大模型 API", MainPage.Settings)
    ];

    public static ShelfTool Get(ShelfAction action) => All.First(tool => tool.Action == action);
    public static ShelfTool[] ForPlatform(bool quickLook, bool topmost) => All.Where(tool =>
        (tool.Action != ShelfAction.QuickLook || quickLook) && (tool.Action != ShelfAction.Topmost || topmost)).ToArray();
}
