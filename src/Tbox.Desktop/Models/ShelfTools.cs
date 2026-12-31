using Tbox.Desktop.Views;

namespace Tbox.Desktop.Models;

internal enum ShelfAction
{
    Capture, Long, PastePin, Recognize, Pin, Annotate, Resize, Video, Animation, Grid, Trim, Frame, Translate, Text, Library
}

internal sealed record ShelfTool(ShelfAction Action, string Title, IconKind Icon)
{
    internal const string EnableHint = "截图与贴图已关闭，点击前往截图面板开启";
    public bool RequiresCapture => Action is ShelfAction.Capture or ShelfAction.Long
        or ShelfAction.PastePin or ShelfAction.Recognize or ShelfAction.Pin or ShelfAction.Annotate;
}

internal static class ShelfTools
{
    private static readonly ShelfTool[] All =
    [
        new(ShelfAction.Capture, "区域截图", IconKind.Capture),
        new(ShelfAction.Resize, "图片缩放", IconKind.ImageResize),
        new(ShelfAction.Video, "视频转换", IconKind.Film),
        new(ShelfAction.Translate, "翻译", IconKind.Translate),
        new(ShelfAction.Recognize, "识别文字", IconKind.Ocr),
        new(ShelfAction.Long, "长截图", IconKind.Long),
        new(ShelfAction.PastePin, "贴出剪贴板", IconKind.Clipboard),
        new(ShelfAction.Annotate, "标注", IconKind.Pen),
        new(ShelfAction.Pin, "贴到屏幕", IconKind.Pin),
        new(ShelfAction.Animation, "转动图", IconKind.Convert),
        new(ShelfAction.Grid, "宫格图", IconKind.ContactSheet),
        new(ShelfAction.Trim, "裁剪片段", IconKind.Cut),
        new(ShelfAction.Frame, "提取单帧", IconKind.Image),
        new(ShelfAction.Text, "添加文字", IconKind.Text),
        new(ShelfAction.Library, "全部素材", IconKind.Library)
    ];

    public static ShelfTool Get(ShelfAction action) => All.First(tool => tool.Action == action);
}
