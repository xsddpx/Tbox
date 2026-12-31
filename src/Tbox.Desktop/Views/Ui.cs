using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace Tbox.Desktop.Views;

// Shared building blocks so the tray panel, settings, OCR, update and task windows read as one product.
internal static class Ui
{
    public static readonly IBrush Blue = Brush.Parse(DesignTokens.CaptureBlue);
    public static readonly IBrush LongYellow = Brush.Parse(DesignTokens.LongYellow);
    public static readonly IBrush RecordRed = Brush.Parse(DesignTokens.Recording);
    // Capture blue, long-capture yellow and recording red identify the selection mode only.
    public static IBrush ModeBrush(CaptureAction? preset) => preset switch
    {
        CaptureAction.Record => RecordRed, CaptureAction.Long => LongYellow, _ => Blue
    };
    public static readonly IBrush ToolbarBackground = DesignTokens.Paint(DesignTokens.TaskBackground);
    public static readonly IBrush ToolbarBorder = DesignTokens.Paint(DesignTokens.TaskBorder);
    public static readonly IBrush ToolbarText = DesignTokens.Paint(DesignTokens.TaskText);

    public static TextBlock Text(string text, double size = 14) => new()
    {
        Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap
    };
    public static Button Button(string text, Action action, string? tooltip = null)
    {
        var button = new Button { Content = text, MinHeight = DesignTokens.ControlHeight, Padding = new Thickness(14, 5), FontSize = 13,
            CornerRadius = new CornerRadius(DesignTokens.ControlRadius), VerticalAlignment = VerticalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center };
        if (tooltip is not null) ToolTip.SetTip(button, tooltip);
        AutomationProperties.SetName(button, tooltip ?? text);
        button.Click += (_, _) => action();
        return button;
    }
    public static Button Primary(string text, Action action, string? tooltip = null)
    {
        var button = Button(text, action, tooltip);
        button.Classes.Add("accent"); button.FontWeight = FontWeight.SemiBold;
        return button;
    }
    public static Button Destructive(string text, Action action)
    {
        var button = Button(text, action);
        button.FontWeight = FontWeight.SemiBold;
        foreach (var (state, color) in new[] { ("", DesignTokens.Danger), ("PointerOver", "#C42F37"), ("Pressed", "#AE2830") })
        {
            button.Resources["ButtonBackground" + state] = DesignTokens.Paint(color);
            button.Resources["ButtonForeground" + state] = Brushes.White;
            button.Resources["ButtonBorderBrush" + state] = DesignTokens.Paint(color);
        }
        return button;
    }
    // Borderless text button used for secondary links such as "打开文件夹" or "退出".
    public static Button Link(string text, Action action, string? tooltip = null, bool accent = true)
    {
        var button = Button(text, action, tooltip);
        button.Classes.Add("link"); button.Padding = new Thickness(6, 2); button.MinHeight = 0;
        return Themed(button, (b, c) =>
        {
            b.Foreground = DesignTokens.Paint(accent ? c.Accent : c.SecondaryText); b.Background = Brushes.Transparent; b.BorderThickness = default;
            b.Resources["ButtonBackgroundPointerOver"] = DesignTokens.Paint(c.Hover);
            b.Resources["ButtonForegroundPointerOver"] = b.Foreground;
            b.Resources["ButtonBackgroundPressed"] = DesignTokens.Paint(c.Border);
            b.Resources["ButtonForegroundPressed"] = b.Foreground;
        });
    }
    // Square icon-only button on a page surface, e.g. the tray panel's gear.
    public static Button IconButton(IconKind icon, string label, Action action)
    {
        var button = Button(label, action, label);
        button.Content = new LineIcon(icon);
        button.Padding = new Thickness(6); button.MinHeight = 32; button.MinWidth = 32;
        return Themed(button, (b, c) =>
        {
            b.Background = Brushes.Transparent; b.BorderThickness = default;
            b.Resources["ButtonBackgroundPointerOver"] = DesignTokens.Paint(c.Hover);
            b.Resources["ButtonBackgroundPressed"] = DesignTokens.Paint(c.Border);
        });
    }

    // Icon button for the shared task surfaces: capture, pin, long capture and recording toolbars.
    public static Button ToolbarButton(IconKind icon, string tooltip, Action action, IBrush? brush = null)
    {
        if (icon == IconKind.Copy) return ToolbarCopy(tooltip, action);
        var button = TaskButton(tooltip, action);
        button.Content = new LineIcon(icon, brush: brush ?? ToolbarText) { Width = 18, Height = 18 };
        if (brush is not null) button.Classes.Add("tinted");
        return button;
    }
    private static Button ToolbarCopy(string tooltip, Action action)
    {
        var button = TaskButton(tooltip, action);
        var ink = Brush.Parse(DesignTokens.OnAccent);
        button.Width = 66;
        button.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new LineIcon(IconKind.Copy, brush: ink) { Width = 18, Height = 18 },
                new TextBlock { Text = "复制", Foreground = ink, FontSize = 13, FontWeight = FontWeight.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center }
            }
        };
        button.Background = DesignTokens.Fill;
        button.Resources["ButtonBackgroundDisabled"] = button.Background;
        button.Resources["ButtonBackgroundPointerOver"] = Brush.Parse(DesignTokens.AccentHover);
        button.Resources["ButtonBackgroundPressed"] = Brush.Parse(DesignTokens.AccentPressed);
        return button;
    }

    public static Button ToolbarButton(string glyph, string tooltip, Action action)
    {
        var button = TaskButton(tooltip, action);
        button.Content = glyph; button.FontSize = 15; button.FontWeight = FontWeight.SemiBold; button.Foreground = ToolbarText;
        return button;
    }
    private static Button TaskButton(string tooltip, Action action)
    {
        var button = Button(tooltip, action, tooltip);
        button.Width = 30; button.Height = 32; button.MinWidth = 30; button.MinHeight = 32;
        button.Padding = new Thickness(0); button.CornerRadius = new CornerRadius(DesignTokens.ControlRadius);
        button.HorizontalContentAlignment = HorizontalAlignment.Center;
        button.VerticalContentAlignment = VerticalAlignment.Center;
        button.Background = Brushes.Transparent; button.BorderThickness = default; button.Foreground = ToolbarText;
        button.Resources["ButtonBackgroundPointerOver"] = DesignTokens.Paint(DesignTokens.TaskHover);
        button.Resources["ButtonBackgroundPressed"] = DesignTokens.Paint(DesignTokens.TaskBorder);
        button.Resources["ButtonForegroundPointerOver"] = ToolbarText;
        button.Resources["ButtonForegroundPressed"] = ToolbarText;
        button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
        button.PropertyChanged += (_, change) =>
        {
            if (change.Property == InputElement.IsEffectivelyEnabledProperty)
                button.Opacity = button.IsEffectivelyEnabled ? 1 : .45;
        };
        return button;
    }
    // Rounded surface shared by every task toolbar.
    public static Border ToolbarSurface(Control child, double padding = 4) => new()
    {
        Child = child, Background = ToolbarBackground, BorderBrush = ToolbarBorder, BorderThickness = new Thickness(1),
        Padding = new Thickness(padding), CornerRadius = new CornerRadius(DesignTokens.TaskRadius)
    };
    public static Border ToolbarDivider() => new()
    {
        Width = 1, Height = 20, Margin = new Thickness(4, 0), Background = ToolbarBorder, VerticalAlignment = VerticalAlignment.Center
    };
    // One task toolbar (spec ⑤): groups of items separated by 1 px dividers, no labels between them.
    public static Border Toolbar(params Control[][] groups)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        foreach (var group in groups.Where(g => g.Length > 0))
        {
            if (row.Children.Count > 0) row.Children.Add(ToolbarDivider());
            foreach (var item in group) { item.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(item); }
        }
        return ToolbarSurface(row);
    }
    // Non-interactive reading on compact toolbars.
    public static TextBlock ToolbarLabel(string text, bool strong = true) => new()
    {
        Text = text, FontSize = strong ? 12 : 13, FontWeight = strong ? FontWeight.SemiBold : FontWeight.Normal,
        Foreground = DesignTokens.Paint(DesignTokens.TaskSecondaryText), Margin = new Thickness(8, 0), VerticalAlignment = VerticalAlignment.Center
    };
    // A selected drawing tool keeps its foreground stable while hovered or pressed.
    public static void SetToolbarSelected(Button button, bool selected)
    {
        if (button.Classes.Contains("selected") == selected) return;
        button.Classes.Set("selected", selected);
        button.Resources["ButtonBackgroundPressed"] = DesignTokens.Paint(selected ? DesignTokens.SelectedPressed : DesignTokens.TaskBorder);
        button.Background = selected ? DesignTokens.Paint(DesignTokens.TaskSelected) : Brushes.Transparent;
        button.Resources["ButtonBackgroundPointerOver"] = DesignTokens.Paint(selected ? DesignTokens.SelectedHover : DesignTokens.TaskHover);
        if (button.Content is LineIcon icon && !button.Classes.Contains("tinted")) icon.Stroke = selected ? DesignTokens.Paint(DesignTokens.Accent) : ToolbarText;
    }
    // Segmented choice used by the recording frame rate.
    public static Border ToolbarSegmented(IReadOnlyList<string> options, int selected, out Func<int> current, out Action<bool> enable)
    {
        var buttons = new List<Button>();
        var index = selected;
        void Paint()
        {
            for (var i = 0; i < buttons.Count; i++)
            {
                var on = i == index;
                buttons[i].Background = on ? DesignTokens.Paint(DesignTokens.Raised) : Brushes.Transparent;
                buttons[i].Foreground = on ? ToolbarText : DesignTokens.Paint(DesignTokens.TaskSecondaryText);
                buttons[i].Resources["ButtonBackgroundPointerOver"] = on ? DesignTokens.Paint(DesignTokens.Raised) : DesignTokens.Paint(DesignTokens.Hover);
            }
        }
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        for (var i = 0; i < options.Count; i++)
        {
            var position = i;
            var button = new Button { Content = options[i], Height = 24, MinHeight = 24, MinWidth = 30, Padding = new Thickness(8, 0), FontSize = 12,
                CornerRadius = new CornerRadius(6), BorderThickness = default, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(button, $"{options[i]} 帧每秒");
            ToolTip.SetTip(button, $"{options[i]} 帧每秒");
            foreach (var state in new[] { "PointerOver", "Pressed" }) button.Resources["ButtonForeground" + state] = ToolbarText;
            button.Resources["ButtonBackgroundPressed"] = DesignTokens.Paint(DesignTokens.Raised);
            button.Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
            button.Click += (_, _) => { index = position; Paint(); };
            buttons.Add(button); row.Children.Add(button);
        }
        Paint();
        current = () => index;
        var surface = new Border { Padding = new Thickness(3), CornerRadius = new CornerRadius(8), Background = DesignTokens.Paint(DesignTokens.TaskHover), Child = row,
            VerticalAlignment = VerticalAlignment.Center };
        enable = on => { surface.IsEnabled = on; surface.Opacity = on ? 1 : .5; };
        return surface;
    }
    // Filled red "开始录制" — the one place a toolbar uses recording red as a fill.
    public static Button RecordButton(string tooltip, Action action)
    {
        var button = Button("开始录制", action, tooltip);
        button.Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children =
        {
            new LineIcon(IconKind.Record, brush: Brushes.White) { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = "开始录制", FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center }
        } };
        button.Height = 32; button.MinHeight = 32; button.Padding = new Thickness(12, 0); button.Margin = new Thickness(2, 0);
        foreach (var (state, color) in new[] { ("", DesignTokens.Recording), ("PointerOver", "#D63C41"), ("Pressed", "#BF3439"), ("Disabled", DesignTokens.Recording) })
        {
            button.Resources["ButtonBackground" + state] = DesignTokens.Paint(color);
            button.Resources["ButtonBorderBrush" + state] = DesignTokens.Paint(color);
            button.Resources["ButtonForeground" + state] = Brushes.White;
        }
        return button;
    }

    public static StackPanel Row(params Control[] items)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var item in items) { item.VerticalAlignment = VerticalAlignment.Center; row.Children.Add(item); }
        return row;
    }
    public static Border Card(Control content)
    {
        var card = new Border
        {
            Child = content, Padding = new Thickness(24), CornerRadius = new CornerRadius(DesignTokens.CardRadius),
            BorderThickness = new Thickness(1)
        };
        return Themed(card, (b, c) => { b.Background = DesignTokens.Paint(c.Surface); b.BorderBrush = DesignTokens.Paint(c.Border); });
    }

    // Window header used by settings, OCR and update: brand mark, title, optional subtitle and trailing actions.
    public static Grid Header(string title, string? subtitle, Control? trailing, out Bitmap brand)
    {
        using (var asset = AssetLoader.Open(new Uri("avares://Tbox.Desktop/Assets/StoreLogo.png"))) brand = new Bitmap(asset);
        var name = Text(title, DesignTokens.SectionTitle); name.FontWeight = FontWeight.SemiBold;
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { name } };
        if (subtitle is not null) titles.Children.Add(Caption(subtitle));
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        header.Children.Add(new Image { Source = brand, Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false });
        Grid.SetColumn(titles, 1); header.Children.Add(titles);
        if (trailing is not null) { trailing.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(trailing, 2); header.Children.Add(trailing); }
        return header;
    }

    // Small semibold label above a group card, matching "最近截图" on the tray panel.
    public static TextBlock SectionLabel(string text)
    {
        var label = Caption(text); label.FontWeight = FontWeight.SemiBold; label.Margin = new Thickness(4, 6, 0, 0);
        return label;
    }

    // A card holding rows separated by hairlines, like a native settings group.
    public static Border Group(params Control[] rows)
    {
        var panel = new StackPanel();
        for (var i = 0; i < rows.Length; i++)
        {
            if (i > 0) panel.Children.Add(Themed(new Border { Height = 1 }, (b, c) => b.Background = DesignTokens.Paint(c.Border)));
            panel.Children.Add(rows[i]);
        }
        var card = Card(panel); card.Padding = default; card.ClipToBounds = true;
        return card;
    }

    // Key caps on filled actions use the same dark ink as the label.
    public static Border Key(string text, bool onAccent = false) => Themed(new Border
    {
        CornerRadius = new CornerRadius(5), Padding = new Thickness(6, 0), Height = 20, MinWidth = 20, VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center }
    }, (b, c) =>
    {
        b.Background = onAccent ? new SolidColorBrush(Color.Parse(DesignTokens.OnAccent), .13) : DesignTokens.Paint(DesignTokens.Raised);
        ((TextBlock)b.Child!).Foreground = onAccent ? Brush.Parse(DesignTokens.OnAccent) : DesignTokens.Paint(c.SecondaryText);
    });

    // Page building blocks from spec ③: grey group title, 46 px rows with hairlines, dot statuses, notes and the warning bar.
    public static TextBlock GroupTitle(string text) => new()
    {
        Text = text, FontSize = DesignTokens.Caption, FontWeight = FontWeight.SemiBold, Foreground = DesignTokens.Paint(DesignTokens.Hint),
        VerticalAlignment = VerticalAlignment.Center
    };
    public static Grid GroupHeader(string text, Control? trailing = null)
    {
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 14, 0, 2), MinHeight = 22 };
        header.Children.Add(GroupTitle(text));
        if (trailing is not null) { trailing.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(trailing, 1); header.Children.Add(trailing); }
        return header;
    }
    public static Border Rows(params Control[] rows)
    {
        var panel = new StackPanel();
        foreach (var row in rows)
        {
            if (panel.Children.Count > 0)
            {
                var separator = new Border { Height = 1, Background = DesignTokens.Paint(DesignTokens.Hairline) };
                separator.Bind(Visual.IsVisibleProperty, row.GetObservable(Visual.IsVisibleProperty));
                panel.Children.Add(separator);
            }
            row.MinHeight = Math.Max(49, row.MinHeight);
            panel.Children.Add(row);
        }
        return new Border
        {
            Margin = new Thickness(0, 7, 0, 0), Padding = new Thickness(16, 1),
            CornerRadius = new CornerRadius(13), Background = DesignTokens.Paint(DesignTokens.Surface), Child = panel
        };
    }
    public static TextBlock Description(string text) => new()
    {
        Text = text, FontSize = DesignTokens.Description, LineHeight = 18, TextWrapping = TextWrapping.Wrap, Foreground = DesignTokens.Paint(DesignTokens.Hint)
    };
    // Coloured dot plus a word: 可用, 冲突, 未授权.
    public static StackPanel Status(string text, string color)
    {
        var brush = DesignTokens.Paint(color);
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children =
        {
            new Border { Width = 6, Height = 6, CornerRadius = new CornerRadius(3), Background = brush, VerticalAlignment = VerticalAlignment.Center },
            new TextBlock { Text = text, FontSize = DesignTokens.Caption, Foreground = brush, VerticalAlignment = VerticalAlignment.Center }
        } };
    }
    public static Border Note(string text) => new()
    {
        CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12), Background = DesignTokens.Paint(DesignTokens.Surface),
        Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 8, Children =
        {
            new LineIcon(IconKind.Info, brush: DesignTokens.Paint(DesignTokens.Hint)) { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) },
            Column(Description(text), 1)
        } }
    };
    // Yellow attention bar above a page's hero; its button becomes the page's only primary action.
    public static Border WarningBar(IconKind icon, string title, string detail, Button action)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children =
        {
            new TextBlock { Text = title, FontSize = 13, FontWeight = FontWeight.SemiBold, Foreground = DesignTokens.Paint(DesignTokens.Text) },
            new TextBlock { Text = detail, FontSize = DesignTokens.Caption, TextWrapping = TextWrapping.Wrap, Foreground = DesignTokens.Paint(DesignTokens.Attention) }
        } };
        action.MinHeight = 30; action.Height = 30; action.Padding = new Thickness(12, 0);
        return new Border
        {
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 10), Background = DesignTokens.Paint(DesignTokens.WarningSurface),
            BorderBrush = DesignTokens.Paint(DesignTokens.WarningBorder), BorderThickness = new Thickness(1),
            Child = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Children =
            {
                new LineIcon(icon, brush: DesignTokens.Paint(DesignTokens.Attention)) { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center },
                Column(text, 1), Column(action, 2)
            } }
        };
    }
    // Soft square behind a tool icon. Each tool keeps one colour everywhere.
    public static Border IconChip(IconKind icon, ToolTone tone, double size = 28, double glyph = 16)
    {
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size >= 40 ? 12 : 8),
            Background = DesignTokens.Paint(DesignTokens.Surface),
            Child = new LineIcon(icon, brush: DesignTokens.Paint(DesignTokens.Text)) { Width = glyph, Height = glyph, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
    }
    public static T Column<T>(T control, int column) where T : Control { Grid.SetColumn(control, column); return control; }

    // Result windows use the same lifted surface as tool pages.
    public static Grid ResultHeader(IconKind icon, ToolTone tone, string title, TextBlock subtitle, Control? trailing = null, bool trimTitle = false)
    {
        subtitle.FontSize = DesignTokens.Caption; subtitle.LineHeight = 16;
        var titleText = new TextBlock { Text = title, FontSize = DesignTokens.SectionTitle, LineHeight = 22,
            FontWeight = FontWeight.SemiBold, Foreground = DesignTokens.Paint(DesignTokens.Text),
            TextTrimming = trimTitle ? TextTrimming.CharacterEllipsis : TextTrimming.None };
        if (trimTitle) ToolTip.SetTip(titleText, title);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { titleText, subtitle } };
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Margin = new Thickness(20, 4, 20, 14),
            Children = { IconChip(icon, tone, 40, 20), Column(titles, 1) } };
        if (trailing is not null) { trailing.VerticalAlignment = VerticalAlignment.Center; header.Children.Add(Column(trailing, 2)); }
        return header;
    }
    public static Border Sheet(Control content) => new()
    {
        Child = content, Background = DesignTokens.Paint(DesignTokens.Surface), CornerRadius = new CornerRadius(DesignTokens.PanelRadius), Margin = new Thickness(12, 0, 12, 0),
        ClipToBounds = true, BoxShadow = BoxShadows.Parse("0 0 0 1 #1CFFFFFF, 0 10 30 0 #26000000")
    };
    // Bottom bar: status on the left, buttons on the right with the primary one last.
    public static Grid ResultBar(Control status, params Control[] actions)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        foreach (var action in actions) { action.VerticalAlignment = VerticalAlignment.Center; buttons.Children.Add(action); }
        status.VerticalAlignment = VerticalAlignment.Center;
        return new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12, Margin = new Thickness(20, 12, 20, 14),
            Children = { status, Column(buttons, 1) } };
    }
    // The window's own top strip: 16 px mark and title, sitting under the system caption buttons.
    public static Grid TitleStrip(string title, Bitmap brand) => new()
    {
        Height = 34, IsHitTestVisible = false, Children =
        {
            new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(OperatingSystem.IsMacOS() ? 78 : 14, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Children =
                {
                    new Image { Source = brand, Width = 16, Height = 16 },
                    new TextBlock { Text = title, FontSize = 12, Foreground = DesignTokens.Paint(DesignTokens.Text), VerticalAlignment = VerticalAlignment.Center }
                } }
        }
    };
    public static Bitmap Brand()
    {
        using var asset = AssetLoader.Open(new Uri("avares://Tbox.Desktop/Assets/StoreLogo.png"));
        return new Bitmap(asset);
    }
    public static void ConfigureResultWindow(Window window, string title, int width, int height, int minWidth, int minHeight)
    {
        Configure(window, title, width, height);
        window.MinWidth = minWidth; window.MinHeight = minHeight;
        window.ExtendClientAreaToDecorationsHint = true; window.ExtendClientAreaTitleBarHeightHint = 34;
        window.Opened += FitOnFirstOpen;

        void FitOnFirstOpen(object? sender, EventArgs e)
        {
            window.Opened -= FitOnFirstOpen;
            if ((window.Screens.ScreenFromWindow(window) ?? window.Screens.Primary) is { } screen)
                FitResultWindow(window, screen.WorkingArea, screen.Scaling);
        }
    }

    // The OS centres the requested size even when its caption and bottom actions would be off screen.
    internal static void FitResultWindow(Window window, PixelRect work, double scaling)
    {
        if (window.WindowState != WindowState.Normal || work.Width <= 0 || work.Height <= 0 || scaling <= 0) return;
        const int margin = 16;
        var width = Math.Min(window.Width, Math.Max(1, Math.Floor(work.Width / scaling) - 2 * margin));
        var height = Math.Min(window.Height, Math.Max(1, Math.Floor(work.Height / scaling) - 2 * margin));
        if (width == window.Width && height == window.Height) return;
        window.MinWidth = Math.Min(window.MinWidth, width);
        window.MinHeight = Math.Min(window.MinHeight, height);
        window.Width = width;
        window.Height = height;
        window.Position = new PixelPoint(work.X + (int)((work.Width - width * scaling) / 2),
            work.Y + (int)((work.Height - height * scaling) / 2));
    }

    public static Border WindowDragRegion(Control? content = null)
    {
        var region = new Border { Background = Brushes.Transparent, Child = content };
        (IPointer Pointer, Window Window, PixelPoint PointerOrigin, PixelPoint WindowOrigin)? drag = null;
        region.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(region).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed ||
                TopLevel.GetTopLevel(region) is not Window window || window.WindowState != WindowState.Normal) return;
            drag = (e.Pointer, window, region.PointToScreen(e.GetPosition(region)), window.Position);
            e.Pointer.Capture(region);
            e.Handled = true;
        };
        region.PointerMoved += (_, e) =>
        {
            if (drag is not { } start || e.Pointer != start.Pointer) return;
            var position = region.PointToScreen(e.GetPosition(region));
            var offset = position - start.PointerOrigin;
            start.Window.Position = start.WindowOrigin + offset;
            e.Handled = true;
        };
        region.PointerReleased += (_, e) =>
        {
            if (drag is not { } start || e.Pointer != start.Pointer ||
                e.InitialPressMouseButton != MouseButton.Left) return;
            drag = null;
            e.Pointer.Capture(null);
            e.Handled = true;
        };
        region.PointerCaptureLost += (_, _) => drag = null;
        return region;
    }

    public static Border TitleBarDragRegion()
    {
        var region = WindowDragRegion();
        region.Height = 34;
        region.VerticalAlignment = VerticalAlignment.Top;
        region.Margin = OperatingSystem.IsMacOS() ? new Thickness(82, 0, 0, 0) : new Thickness(0, 0, 150, 0);
        return region;
    }

    // 2–4 mutually exclusive choices (spec ②). The selected segment is raised.
    public static Border Segmented(IReadOnlyList<string> options, int selected, Action<int> changed, out Func<int> current, out Action<bool> enable, bool equalWidth = false)
    {
        var buttons = new List<Button>();
        var chips = new List<Border>();
        var index = selected;
        void Paint()
        {
            for (var i = 0; i < buttons.Count; i++)
            {
                var on = i == index;
                chips[i].Background = on ? DesignTokens.Paint(DesignTokens.Hover) : Brushes.Transparent;
                chips[i].BoxShadow = on ? BoxShadows.Parse("0 1 2 0 #1A101220, 0 0 0 1 #0A101220") : default;
                buttons[i].FontWeight = on ? FontWeight.SemiBold : FontWeight.Normal;
                buttons[i].Foreground = DesignTokens.Paint(on ? DesignTokens.Accent : DesignTokens.Hint);
                buttons[i].Resources["ButtonForegroundPointerOver"] = buttons[i].Foreground;
                buttons[i].Resources["ButtonForegroundPressed"] = buttons[i].Foreground;
                buttons[i].Resources["ButtonBackgroundDisabled"] = Brushes.Transparent;
                buttons[i].Resources["ButtonBackgroundPointerOver"] = on ? Brushes.Transparent : DesignTokens.Paint(DesignTokens.Raised);
            }
        }
        Panel row = equalWidth
            ? new UniformGrid { Rows = 1, Columns = options.Count }
            : new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2 };
        for (var i = 0; i < options.Count; i++)
        {
            var position = i;
            var button = new Button { Content = options[i], Height = 26, MinHeight = 26, Padding = new Thickness(equalWidth ? 2 : 8, 0), FontSize = equalWidth ? 12 : 13,
                MinWidth = 0, HorizontalAlignment = equalWidth ? HorizontalAlignment.Stretch : HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                CornerRadius = new CornerRadius(7), BorderThickness = default, Background = Brushes.Transparent, VerticalContentAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(button, options[i]);
            button.Resources["ButtonBackgroundPressed"] = Brushes.Transparent;
            button.Click += (_, _) => { if (index == position) return; index = position; Paint(); changed(position); };
            var chip = new Border { CornerRadius = new CornerRadius(7), Child = button };
            buttons.Add(button); chips.Add(chip); row.Children.Add(chip);
        }
        Paint();
        current = () => index;
        var surface = new Border { Padding = new Thickness(3), CornerRadius = new CornerRadius(9), Background = DesignTokens.Paint(DesignTokens.Surface), Child = row,
            VerticalAlignment = VerticalAlignment.Center };
        enable = on => { surface.IsEnabled = on; surface.Opacity = on ? 1 : .5; };
        return surface;
    }

    // Neutral surface holding a page's main entry (spec ③).
    public static Border Hero(Control content, double minHeight = 112) => new()
    {
        MinHeight = minHeight, CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 18), ClipToBounds = true,
        Background = DesignTokens.Paint(DesignTokens.Surface), Child = content
    };

    public static void Configure(Window window, string title, int width, int height)
    {
        window.Title = title;
        window.Width = width;
        window.Height = height;
        window.FontSize = DesignTokens.Body;
        window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Themed(window, (w, c) => { w.Background = DesignTokens.Paint(c.Background); w.Foreground = DesignTokens.Paint(c.Text); });
    }

    public static TextBlock Caption(string text) =>
        Themed(Text(text, DesignTokens.Caption), (b, c) => b.Foreground = DesignTokens.Paint(c.SecondaryText));

    public static T Themed<T>(T control, Action<T, ThemeColors> apply) where T : Control
    {
        apply(control, DesignTokens.Palette);
        return control;
    }
}

// A surface button hosts a complete feature card or thumbnail.
internal sealed class SurfaceButton : Button
{
    protected override Type StyleKeyOverride => typeof(Button);
    public SurfaceButton(string name, Action? action = null)
    {
        AutomationProperties.SetName(this, name); ToolTip.SetTip(this, name);
        Padding = default; BorderThickness = default; Background = Brushes.Transparent;
        HorizontalAlignment = HorizontalAlignment.Stretch; HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        if (action is not null) Click += (_, e) => { if (ReferenceEquals(e.Source, this)) action(); };
    }
}

// A settings row: optional icon, title with an optional description, and a trailing control.
internal sealed class SettingsRow : Grid
{
    private readonly TextBlock _description;
    public SettingsRow(string title, Control? input, string? description = null, IconKind? icon = null)
    {
        MinHeight = 40; ColumnSpacing = 12; Margin = new Thickness(16, 8);
        ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"); RowDefinitions = new RowDefinitions("Auto,Auto");
        if (icon is { } kind)
        {
            var glyph = new LineIcon(kind) { VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRowSpan(glyph, 2); Children.Add(glyph);
        }
        else ColumnDefinitions[0].Width = new GridLength(0);
        _description = Ui.Caption(description ?? "");
        _description.IsVisible = description is not null;
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2, Children = { Ui.Text(title), _description } };
        Grid.SetColumn(text, 1); Grid.SetRowSpan(text, 2); Children.Add(text);
        if (input is null) return;
        input.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(input, 2); Grid.SetRowSpan(input, 2); Children.Add(input);
        SizeChanged += (_, e) =>
        {
            // Narrow windows move the control under the title instead of squeezing the text.
            var stacked = e.NewSize.Width < 300;
            Grid.SetColumn(input, stacked ? 1 : 2); Grid.SetRow(input, stacked ? 1 : 0); Grid.SetRowSpan(input, stacked ? 1 : 2);
            Grid.SetRowSpan(text, stacked ? 1 : 2);
            input.HorizontalAlignment = stacked ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            input.Margin = stacked ? new Thickness(0, 6, 0, 0) : default;
        };
    }
    public string? Description
    {
        get => _description.Text;
        set { _description.Text = value; _description.IsVisible = !string.IsNullOrWhiteSpace(value); }
    }
}

// Tool colours from spec ①: pin amber, long capture blue, recording red, OCR green, page headers violet.
internal enum ToolTone { Violet, Amber, Blue, Red, Green, Grey }
