using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace Tbox.Desktop.Views;

// One set of tokens for both Windows and macOS. Platform code must not restyle pages.
internal static class DesignTokens
{
    public const double PageTitle = 18, SectionTitle = 16, Body = 14, Description = 12.5, Caption = 12;
    public const double CardRadius = 12, ControlRadius = 8, TaskRadius = 14, PanelRadius = 14;
    public const double ControlHeight = 32;

    // One palette for the shelf, tool pages, floating controls and detached windows.
    public const string Canvas = "#16171E", Surface = "#23242D", Raised = "#30313B", Hover = "#3B3D49";
    public const string Border = "#484954", Hairline = "#383943", Text = "#F8F8FD", Hint = "#B8B9C7";
    public const string Accent = "#CEF78C", OnAccent = "#19240F", AccentHover = "#DEFFA7", AccentPressed = "#B0D973";
    public const string ActiveSurface = "#394333", Disabled = "#353640", DisabledText = "#A6A7B4";
    public const string Error = "#FF989B", ErrorSurface = "#42292F", ErrorBorder = "#79434D", Danger = "#CB313C";
    public const string Attention = "#F9CA7F", AttentionDot = "#E8A13A", WarningSurface = "#3B3024", WarningBorder = "#735838";
    public const string Ready = "#84D7AB", DropStroke = "#818392", MediaCanvas = "#101116";
    public const string TaskBackground = Surface, TaskBorder = Border, TaskHover = Hover, TaskText = Text;
    public const string TaskSelected = ActiveSurface, TaskSecondaryText = Hint;
    public const string SelectedHover = "#45523A", SelectedPressed = "#303B29";
    // Preserve capture mode identification independently of the action accent.
    public const string CaptureBlue = "#3D7BFF", LongYellow = "#E8A13A", Recording = "#E5484D";
    public static readonly ThemeColors Palette = new(Canvas, Surface, Raised, Hover, Border, Text, Hint, ActiveSurface, Accent, Attention);

    public static readonly ThemeColors LightPalette = new("#F6F7F9", "#FFFFFF", "#F1F2F6", "#E7E9EF",
        "#C7CBD5", "#1C1D25", "#555968", "#E6F5D5", "#3C691C", "#824F09");
    public const string Sidebar = "#1D1E26", SidebarLabel = "#DEDFEA", SidebarSelection = "#343E30",
        SidebarHover = "#2C2D37", DropArea = "#1B1C24";
    private const string LightFill = "#C6F47F";
    private static readonly SolidColorBrush PrimaryFill = new(Color.Parse(Accent));
    public static IBrush Fill => PrimaryFill;

    // UI-only paint. Existing views retain the same brush objects when the appearance changes.
    // Never resolve image pixels, annotation colours or provider artwork through this table.
    private sealed record Swatch(string Light, SolidColorBrush Brush);
    private static readonly Dictionary<string, Swatch> Colors = new()
    {
        [Canvas] = Pair(Canvas, LightPalette.Background), [Surface] = Pair(Surface, LightPalette.Surface),
        [Raised] = Pair(Raised, LightPalette.SecondarySurface), [Hover] = Pair(Hover, LightPalette.Hover),
        [Border] = Pair(Border, LightPalette.Border), [Hairline] = Pair(Hairline, "#DFE1E7"),
        [Text] = Pair(Text, LightPalette.Text), [Hint] = Pair(Hint, LightPalette.SecondaryText),
        [Accent] = Pair(Accent, LightPalette.Accent), [ActiveSurface] = Pair(ActiveSurface, LightPalette.AccentSurface),
        [Disabled] = Pair(Disabled, "#E4E6EC"), [DisabledText] = Pair(DisabledText, "#696E79"),
        [Error] = Pair(Error, "#AF2033"), [ErrorSurface] = Pair(ErrorSurface, "#FFE9ED"), [ErrorBorder] = Pair(ErrorBorder, "#E9A4AF"),
        [Attention] = Pair(Attention, LightPalette.Warning), [AttentionDot] = Pair(AttentionDot, "#985D07"),
        [WarningSurface] = Pair(WarningSurface, "#FFF4DD"), [WarningBorder] = Pair(WarningBorder, "#E4C483"),
        [Ready] = Pair(Ready, "#186A43"), [DropStroke] = Pair(DropStroke, "#787F8F"),
        [SelectedHover] = Pair(SelectedHover, "#DBEEC7"), [SelectedPressed] = Pair(SelectedPressed, "#CBE7AD"),
        [Sidebar] = Pair(Sidebar, "#EEF0F4"), [SidebarLabel] = Pair(SidebarLabel, "#30323D"),
        [SidebarHover] = Pair(SidebarHover, "#E2E5EC"), [SidebarSelection] = Pair(SidebarSelection, "#DEF1C8"),
        [DropArea] = Pair(DropArea, "#FBFCFE")
    };

    private static Swatch Pair(string dark, string light) => new(light, new SolidColorBrush(Color.Parse(dark)));
    public static IBrush Paint(string token) => Colors.TryGetValue(token, out var pair) ? pair.Brush : Brush.Parse(token);
    private static bool _light;
    public static void Apply(bool light)
    {
        if (_light != light)
        {
            _light = light;
            foreach (var (dark, pair) in Colors)
                pair.Brush.Color = Color.Parse(light ? pair.Light : dark);
            PrimaryFill.Color = Color.Parse(light ? LightFill : Accent);
        }
        var theme = light ? ThemeVariant.Light : ThemeVariant.Dark;
        if (Application.Current is { } app && app.RequestedThemeVariant != theme) app.RequestedThemeVariant = theme;
    }

    public static FluentTheme CreateTheme()
    {
        var theme = new FluentTheme();
        foreach (var variant in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            var c = variant == ThemeVariant.Light ? LightPalette : Palette;
            theme.Palettes.Add(variant, new ColorPaletteResources
            {
                Accent = Color.Parse(c.Accent), RegionColor = Color.Parse(c.Background),
                BaseHigh = Color.Parse(c.Text), BaseMedium = Color.Parse(c.SecondaryText),
                ChromeLow = Color.Parse(c.Surface), ChromeMediumLow = Color.Parse(c.SecondarySurface),
                ChromeHigh = Color.Parse(c.Hover), ChromeDisabledLow = Color.Parse(c.Border)
            });
            // Theme dictionaries on the theme itself are found before Fluent's own control resources.
            theme.Resources.ThemeDictionaries[variant] = ControlResources(c);
        }
        theme.Add(new Style(x => x.OfType<ComboBox>()) { Setters = {
            new Setter(ComboBox.PaddingProperty, new Thickness(10, 4, 4, 4)),
            new Setter(ComboBox.VerticalContentAlignmentProperty, Avalonia.Layout.VerticalAlignment.Center) } });
        theme.Resources["ControlCornerRadius"] = new CornerRadius(ControlRadius);
        theme.Resources["OverlayCornerRadius"] = new CornerRadius(CardRadius);
        theme.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1);
        // Later styles in the theme win over Fluent's own; check boxes keep a square-ish box under the 8 px control radius.
        theme.Add(new Style(x => x.OfType<CheckBox>()) { Setters = { new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(4)) } });
        // The colour picker draws its own surface, so the presenter itself is bare.
        theme.Add(new Style(x => x.OfType<FlyoutPresenter>().Class("task")) { Setters =
        {
            new Setter(TemplatedControl.BackgroundProperty, Brushes.Transparent), new Setter(TemplatedControl.BorderThicknessProperty, new Thickness(0)),
            new Setter(TemplatedControl.PaddingProperty, new Thickness(0)), new Setter(Avalonia.Layout.Layoutable.MinWidthProperty, 0d), new Setter(Avalonia.Layout.Layoutable.MinHeightProperty, 0d)
        } });
        return theme;
    }

    private static ResourceDictionary ControlResources(ThemeColors c)
    {
        var light = c == LightPalette;
        IBrush B(string color, double opacity = 1) =>
            new SolidColorBrush(Color.Parse(light && Colors.TryGetValue(color, out var pair) ? pair.Light : color), opacity);
        var surface = B(c.Surface); var secondary = B(c.SecondarySurface); var hover = B(c.Hover);
        var border = B(c.Border); var text = B(c.Text); var muted = B(c.SecondaryText);
        var disabledText = B(DisabledText); var accent = B(c.Accent);
        var fill = light ? B(LightFill) : accent; var onFill = B(OnAccent);
        var transparent = Brushes.Transparent;
        var r = new ResourceDictionary();
        void Set(object value, params string[] keys) { foreach (var key in keys) r[key] = value; }

        Set(secondary, "ButtonBackground", "ToggleButtonBackground", "RepeatButtonBackground");
        Set(hover, "ButtonBackgroundPointerOver", "ToggleButtonBackgroundPointerOver", "RepeatButtonBackgroundPointerOver");
        Set(border, "ButtonBackgroundPressed", "ToggleButtonBackgroundPressed", "RepeatButtonBackgroundPressed");
        Set(B(Disabled), "ButtonBackgroundDisabled", "ToggleButtonBackgroundDisabled");
        Set(border, "ButtonBorderBrush", "ButtonBorderBrushPointerOver", "ButtonBorderBrushPressed", "ButtonBorderBrushDisabled",
            "ToggleButtonBorderBrush", "ToggleButtonBorderBrushPointerOver", "ToggleButtonBorderBrushPressed", "ToggleButtonBorderBrushDisabled");
        Set(text, "ButtonForeground", "ButtonForegroundPointerOver", "ButtonForegroundPressed",
            "ToggleButtonForeground", "ToggleButtonForegroundPointerOver", "ToggleButtonForegroundPressed");
        Set(disabledText, "ButtonForegroundDisabled", "ToggleButtonForegroundDisabled", "ToggleButtonForegroundCheckedDisabled");
        Set(new Thickness(1), "ButtonBorderThemeThickness", "ToggleButtonBorderThemeThickness");

        Set(fill, "AccentButtonBackground", "ToggleButtonBackgroundChecked");
        Set(B(AccentHover), "AccentButtonBackgroundPointerOver", "ToggleButtonBackgroundCheckedPointerOver");
        Set(B(AccentPressed), "AccentButtonBackgroundPressed", "ToggleButtonBackgroundCheckedPressed");
        Set(B(Disabled), "AccentButtonBackgroundDisabled", "ToggleButtonBackgroundCheckedDisabled");
        Set(transparent, "AccentButtonBorderBrush", "AccentButtonBorderBrushPointerOver", "AccentButtonBorderBrushPressed", "AccentButtonBorderBrushDisabled",
            "ToggleButtonBorderBrushChecked", "ToggleButtonBorderBrushCheckedPointerOver", "ToggleButtonBorderBrushCheckedPressed", "ToggleButtonBorderBrushCheckedDisabled");
        Set(disabledText, "AccentButtonForegroundDisabled");
        Set(onFill, "AccentButtonForeground", "AccentButtonForegroundPointerOver", "AccentButtonForegroundPressed",
            "ToggleButtonForegroundChecked", "ToggleButtonForegroundCheckedPointerOver", "ToggleButtonForegroundCheckedPressed");

        Set(B(light ? c.Surface : c.Background), "ComboBoxBackground", "ComboBoxBackgroundPointerOver", "ComboBoxBackgroundUnfocused", "ComboBoxBackgroundPressed",
            "TextControlBackground", "TextControlBackgroundPointerOver", "TextControlBackgroundFocused");
        Set(secondary, "ComboBoxBackgroundDisabled", "TextControlBackgroundDisabled");
        Set(border, "ComboBoxBorderBrush", "ComboBoxBorderBrushDisabled", "TextControlBorderBrush", "TextControlBorderBrushDisabled");
        Set(B(c.SecondaryText, .6), "ComboBoxBorderBrushPointerOver", "TextControlBorderBrushPointerOver");
        Set(accent, "ComboBoxBorderBrushPressed", "TextControlBorderBrushFocused", "ComboBoxBackgroundBorderBrushFocused");
        Set(text, "ComboBoxForeground", "ComboBoxForegroundFocused", "ComboBoxForegroundFocusedPressed",
            "TextControlForeground", "TextControlForegroundPointerOver", "TextControlForegroundFocused");
        Set(muted, "ComboBoxDropDownGlyphForeground", "ComboBoxDropDownGlyphForegroundFocused", "ComboBoxDropDownGlyphForegroundFocusedPressed",
            "ComboBoxPlaceHolderForeground", "TextControlPlaceholderForeground", "TextControlPlaceholderForegroundPointerOver",
            "TextControlPlaceholderForegroundFocused");
        Set(disabledText, "ComboBoxForegroundDisabled", "ComboBoxDropDownGlyphForegroundDisabled", "TextControlForegroundDisabled");
        Set(new SolidColorBrush(Color.Parse(c.Accent), .28), "TextControlSelectionHighlightColor");

        // Drop-downs, menus and flyouts share the tray panel surface.
        Set(surface, "ComboBoxDropDownBackground", "MenuFlyoutPresenterBackground", "FlyoutPresenterBackground");
        Set(border, "ComboBoxDropDownBorderBrush", "MenuFlyoutPresenterBorderBrush", "FlyoutBorderThemeBrush");
        Set(new Thickness(4), "MenuFlyoutPresenterThemePadding", "ComboBoxDropdownBorderPadding");
        Set(transparent, "ComboBoxItemBackground", "MenuFlyoutItemBackground");
        Set(hover, "ComboBoxItemBackgroundPointerOver", "MenuFlyoutItemBackgroundPointerOver", "ComboBoxItemBackgroundSelectedPointerOver");
        Set(border, "ComboBoxItemBackgroundPressed", "MenuFlyoutItemBackgroundPressed", "ComboBoxItemBackgroundSelectedPressed");
        Set(B(c.AccentSurface), "ComboBoxItemBackgroundSelected");
        Set(text, "ComboBoxItemForeground", "ComboBoxItemForegroundPointerOver", "ComboBoxItemForegroundPressed",
            "ComboBoxItemForegroundSelected", "ComboBoxItemForegroundSelectedPointerOver", "ComboBoxItemForegroundSelectedPressed",
            "MenuFlyoutItemForeground", "MenuFlyoutItemForegroundPointerOver", "MenuFlyoutItemForegroundPressed");
        Set(muted, "MenuFlyoutItemKeyboardAcceleratorTextForeground", "MenuFlyoutItemKeyboardAcceleratorTextForegroundPointerOver",
            "MenuFlyoutItemKeyboardAcceleratorTextForegroundPressed");

        Set(light ? B("#ABDF66") : fill, "ToggleSwitchFillOn", "ToggleSwitchStrokeOn", "CheckBoxCheckBackgroundFillChecked", "CheckBoxCheckBackgroundFillCheckedPointerOver",
            "CheckBoxCheckBackgroundFillCheckedPressed");
        Set(B(AccentHover), "ToggleSwitchFillOnPointerOver", "ToggleSwitchStrokeOnPointerOver");
        Set(B(AccentPressed), "ToggleSwitchFillOnPressed", "ToggleSwitchStrokeOnPressed");
        Set(light ? secondary : hover, "ToggleSwitchFillOff");
        Set(border, "ToggleSwitchFillOffPointerOver", "ToggleSwitchFillOffPressed");
        Set(B(DropStroke), "ToggleSwitchStrokeOff", "ToggleSwitchStrokeOffPointerOver", "ToggleSwitchStrokeOffPressed");
        Set(light ? muted : text, "ToggleSwitchKnobFillOff", "ToggleSwitchKnobFillOffPointerOver", "ToggleSwitchKnobFillOffPressed");
        Set(B(Disabled), "ToggleSwitchFillOffDisabled", "ToggleSwitchStrokeOffDisabled", "ToggleSwitchFillOnDisabled", "ToggleSwitchStrokeOnDisabled");
        Set(disabledText, "ToggleSwitchKnobFillOffDisabled", "ToggleSwitchKnobFillOnDisabled");
        Set(onFill, "ToggleSwitchKnobFillOn", "ToggleSwitchKnobFillOnPointerOver", "ToggleSwitchKnobFillOnPressed");

        Set(surface, "CheckBoxCheckBackgroundFillUnchecked", "CheckBoxCheckBackgroundFillUncheckedPointerOver");
        Set(hover, "CheckBoxCheckBackgroundFillUncheckedPressed");
        Set(muted, "CheckBoxCheckBackgroundStrokeUnchecked", "CheckBoxCheckBackgroundStrokeUncheckedPointerOver", "CheckBoxCheckBackgroundStrokeUncheckedPressed");
        Set(onFill, "CheckBoxCheckGlyphForegroundChecked", "CheckBoxCheckGlyphForegroundCheckedPointerOver",
            "CheckBoxCheckGlyphForegroundCheckedPressed");
        Set(text, "CheckBoxForegroundUnchecked", "CheckBoxForegroundUncheckedPointerOver", "CheckBoxForegroundUncheckedPressed",
            "CheckBoxForegroundChecked", "CheckBoxForegroundCheckedPointerOver", "CheckBoxForegroundCheckedPressed");
        Set(transparent, "CheckBoxBackgroundUnchecked", "CheckBoxBackgroundUncheckedPointerOver", "CheckBoxBackgroundUncheckedPressed",
            "CheckBoxBackgroundChecked", "CheckBoxBackgroundCheckedPointerOver", "CheckBoxBackgroundCheckedPressed");

        Set(accent, "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
            "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed");
        Set(border, "SliderTrackFill", "SliderTrackFillPointerOver", "SliderTrackFillPressed");
        Set(accent, "SystemControlHighlightAccentBrush", "SystemControlFocusVisualPrimaryBrush");
        Set(B(Canvas), "SystemControlFocusVisualSecondaryBrush");
        Set(surface, "ToolTipBackground", "ExpanderHeaderBackground", "ExpanderContentBackground");
        Set(secondary, "ExpanderHeaderBackgroundPointerOver");
        Set(hover, "ExpanderHeaderBackgroundPressed");
        Set(border, "ToolTipBorderBrush", "ExpanderContentBorderBrush", "ExpanderHeaderBorderBrush",
            "ExpanderHeaderBorderBrushPointerOver", "ExpanderHeaderBorderBrushPressed");
        Set(text, "ToolTipForeground", "ExpanderHeaderForeground", "ExpanderHeaderForegroundPointerOver", "ExpanderHeaderForegroundPressed");
        Set(muted, "ExpanderChevronForeground", "ExpanderChevronForegroundPointerOver", "ExpanderChevronForegroundPressed");
        return r;
    }
}

internal sealed record ThemeColors(string Background, string Surface, string SecondarySurface, string Hover,
    string Border, string Text, string SecondaryText, string AccentSurface, string Accent, string Warning);
