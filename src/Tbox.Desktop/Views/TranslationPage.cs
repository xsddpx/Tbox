using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Tbox.Core.ModelServices;
using Tbox.Core.Translation;
using Tbox.Desktop.Translation;

namespace Tbox.Desktop.Views;

internal sealed class TranslationPage : UserControl, IDisposable
{
    private readonly Func<Task<ModelConfiguration>> _configuration;
    private readonly Func<Task<string?>> _readClipboard;
    private readonly Func<string, Task> _writeClipboard;
    internal TranslationSession Session { get; }
    internal TextBox Source { get; } = Editor("翻译原文", "输入或主动粘贴需要翻译的文字");
    internal TextBox Result { get; } = Editor("翻译译文", "译文将在这里逐步显示");
    internal ComboBox From { get; } = new() { Width = 106, MinWidth = 0, FontSize = 13 };
    internal ComboBox Target { get; } = new() { MinWidth = 100, FontSize = 13 };
    internal ComboBox Model { get; } = new() { Width = 176, MinWidth = 0, PlaceholderText = "选择模型", FontSize = 13 };
    internal Action<string, bool>? SendResultToShelf { get; set; }
    private readonly Button _translate, _copy, _paste, _clear, _shelf, _swap;
    private readonly TextBlock _status = Ui.Description("");
    private readonly TextBlock _destination = Ui.Description("尚未选择模型，不会发送文字。");
    private readonly TextBlock _count = Ui.Description("0 / 20000");
    private readonly TextBlock _resultLabel = Ui.Description("待翻译");
    private readonly Grid _editors = new() { ColumnDefinitions = new("*,*"), RowDefinitions = new("Auto,Auto"), ColumnSpacing = 12, RowSpacing = 12 };
    private readonly Control _sourcePane, _resultPane;
    private readonly Control _unconfigured, _choices;
    private readonly ToolBanner _banner;
    private readonly Grid _footer;
    private ModelConfiguration _snapshot = new();
    private ModelReference? _resolved;
    private ModelReference? _chosen;
    private bool _loading, _disposed;
    private long _openRevision;
    private readonly DispatcherTimer _streamTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    private TranslationState _lastRenderedState = TranslationState.Idle;
    private long _lastStreamRenderTick;

    public TranslationPage(ITextModelService capability, Func<Task<ModelConfiguration>> configuration, Action configure,
        Func<Task<string?>>? readClipboard = null, Func<string, Task>? writeClipboard = null)
    {
        _configuration = configuration;
        _readClipboard = readClipboard ?? (() => (TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException()).TryGetTextAsync());
        _writeClipboard = writeClipboard ?? (text => (TopLevel.GetTopLevel(this)?.Clipboard ?? throw new InvalidOperationException()).SetTextAsync(text));
        _streamTimer.Tick += (_, _) => { _streamTimer.Stop(); Refresh(); };
        Session = new(capability); Session.Changed += OnSessionChanged;
        Source.MaxLength = TranslationPolicy.MaximumInputLength; Result.IsReadOnly = true;
        From.ItemsSource = TranslationPolicy.Languages.Prepend(new TranslationLanguage("", "自动检测", "")).ToArray();
        From.SelectedIndex = 0;
        From.ItemTemplate = new FuncDataTemplate<TranslationLanguage>((item, _) => Ui.Text(item?.Name ?? "", 13));
        AutomationProperties.SetName(From, "翻译原文语言");
        Target.ItemsSource = TranslationPolicy.Languages; Target.SelectedItem = TranslationPolicy.Languages[0];
        Target.ItemTemplate = new FuncDataTemplate<TranslationLanguage>((item, _) => Ui.Text(item?.Name ?? "", 13));
        Model.ItemTemplate = new FuncDataTemplate<ModelOption>((item, _) => ModelLabel(item?.MenuLabel));
        Model.SelectionBoxItemTemplate = new FuncDataTemplate<ModelOption>((item, _) => ModelLabel(item?.Reference.ModelId));
        AutomationProperties.SetName(Target, "翻译目标语言"); AutomationProperties.SetName(Model, "翻译使用的模型");
        _translate = Ui.Primary("翻译", () => Run(TranslateOrStopAsync));
        _copy = Ui.Button("复制译文", () => Run(CopyAsync));
        _shelf = Ui.Button("加入暂存台", () => SendResultToShelf?.Invoke(Session.Text, Session.State != TranslationState.Completed));
        _paste = Ui.Link("粘贴文字", () => Run(PasteAsync));
        _clear = Ui.Link("清空", () => Source.Text = "", accent: false);
        _sourcePane = Pane("原文", Source, _count);
        _resultPane = Pane("译文", Result, _resultLabel);
        _editors.Children.Add(_sourcePane); _editors.Children.Add(Ui.Column(_resultPane, 1));
        _unconfigured = Ui.Primary("配置模型", configure);
        Model.Width = 136; Target.Width = 106;
        _swap = Ui.IconButton(IconKind.Swap, "交换原文和目标语言", SwapLanguages);
        _choices = new Grid
        {
            ColumnDefinitions = new("Auto,*,Auto"),
            Children = { Ui.Row(From, _swap, Target), Ui.Column(Model, 2) }
        };
        _choices.IsVisible = false;
        _banner = new ToolBanner(IconKind.Translate, "先配置翻译模型", "添加服务连接和模型后即可翻译。", _unconfigured);
        var heading = new TextBlock { Text = "翻译", FontSize = DesignTokens.PageTitle, FontWeight = FontWeight.SemiBold,
            Height = 36, Padding = new Thickness(0, 6, 0, 0) };
        var sourceActions = Ui.Row(_paste, _clear);
        var actionsRow = new Grid { ColumnDefinitions = new("*,Auto"), Children = { sourceActions, Ui.Column(Ui.Row(_shelf, _copy, _translate), 1) } };
        _destination.VerticalAlignment = VerticalAlignment.Center;
        _destination.FontSize = DesignTokens.Caption;
        _footer = actionsRow;
        _footer.RowDefinitions = new("Auto,Auto");
        _footer.RowSpacing = 6;
        Content = new StackPanel { Spacing = 12, Children =
        {
            new Grid { ColumnDefinitions = new("*,Auto"), Children = { heading,
                Ui.Column(ShelfUi.Button("模型服务", IconKind.Model, configure, iconSize: 17), 1) } },
            _banner, _choices, _editors, _footer, _destination, _status
        } };
        Source.PropertyChanged += (_, args) => { if (args.Property == TextBox.TextProperty && !_loading) Session.Invalidate(); };
        From.SelectionChanged += (_, _) => { if (!_loading) Session.Invalidate(); };
        Target.SelectionChanged += (_, _) => { if (!_loading) Session.Invalidate(); };
        Model.SelectionChanged += (_, _) =>
        {
            if (_loading) return;
            _chosen = (Model.SelectedItem as ModelOption)?.Reference;
            ResolveSelection();
            Session.Invalidate();
        };
        SizeChanged += (_, _) => Reflow();
        Refresh();
    }

    internal Task OpenAsync() => RefreshModelsAsync();

    private async Task<bool> RefreshModelsAsync()
    {
        var revision = ++_openRevision;
        try
        {
            var configuration = await _configuration();
            if (_disposed || revision != _openRevision) return false;
            _snapshot = configuration;
            var order = ModelPolicy.OrderedModels(configuration);
            var repeated = order.GroupBy(model => model.ModelId).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet();
            var connections = configuration.Connections.ToDictionary(connection => connection.Id);
            var options = order.Select(model => new ModelOption(model, repeated.Contains(model.ModelId)
                ? $"{model.ModelId} · {connections[model.ConnectionId].Name}" : model.ModelId)).ToArray();
            var old = _resolved;
            _loading = true;
            Model.ItemsSource = options;
            Model.SelectedItem = _chosen is null ? options.FirstOrDefault() : options.FirstOrDefault(o => o.Reference == _chosen);
            Model.PlaceholderText = _chosen is not null && Model.SelectedItem is null ? "重新选择模型" : "选择模型";
            _loading = false;
            ResolveSelection();
            if (old != _resolved) Session.Invalidate();
            Refresh();
            return true;
        }
        catch (ModelServiceException error)
        {
            if (!_disposed && revision == _openRevision) { _resolved = null; Refresh(); ShowStatus(error.Message); }
            return false;
        }
    }

    private void SwapLanguages()
    {
        if (Session.IsRunning || From.SelectedItem is not TranslationLanguage { Id.Length: > 0 } input ||
            Target.SelectedItem is not TranslationLanguage output) return;
        _loading = true;
        From.SelectedItem = output;
        Target.SelectedItem = input;
        _loading = false;
        Session.Invalidate();
    }

    internal async Task TranslateOrStopAsync()
    {
        if (Session.IsRunning) { Session.Stop(); return; }
        // Re-read configuration before a request, but never silently replace an explicitly chosen model.
        if (!await RefreshModelsAsync() || _resolved is null) return;
        var source = Source.Text ?? "";
        var language = (Target.SelectedItem as TranslationLanguage)?.Id ?? "zh-Hans";
        var from = From.SelectedItem as TranslationLanguage;
        await Session.TranslateAsync(source, language, _resolved, from is { Id.Length: > 0 } ? from.Id : null);
    }
    internal async Task PasteAsync()
    {
        var before = Source.Text;
        var text = await _readClipboard();
        if (_disposed || Session.IsRunning || before != Source.Text) return;
        if (string.IsNullOrEmpty(text)) { ShowStatus("剪贴板中没有文字。"); return; }
        if (text.Length > TranslationPolicy.MaximumInputLength) { ShowStatus("剪贴板文字超过 20000 字符，请分段粘贴。"); return; }
        Source.Text = text; Source.Focus();
    }
    internal async Task CopyAsync()
    {
        if (Session.IsRunning || Session.Text.Length == 0) return;
        var revision = Session.Revision;
        var complete = Session.State == TranslationState.Completed;
        await _writeClipboard(Session.Text);
        if (!_disposed && Session.Revision == revision) ShowStatus(complete ? "已复制译文。" : "已复制部分译文，内容尚未完整完成。");
    }

    private void ResolveSelection()
    {
        _unconfigured.IsVisible = Model.ItemCount == 0;
        _choices.IsVisible = !_unconfigured.IsVisible;
        _banner.IsVisible = _unconfigured.IsVisible;
        if (Model.SelectedItem is not ModelOption option)
        {
            _resolved = null;
            _destination.Text = _chosen is not null && Model.ItemCount > 0 ? "所选模型已移除，请重新选择。" : "";
            return;
        }
        try
        {
            var (connection, model) = ModelPolicy.Resolve(_snapshot, option.Reference);
            _resolved = model;
            _destination.Text = $"原文将发送至 {new Uri(connection.BaseUrl).Authority}，可能产生 API 费用";
        }
        catch (ModelServiceException error) { _resolved = null; _destination.Text = error.Message; }
    }
    private void OnSessionChanged()
    {
        if (_disposed) return;
        // Coalesce high-frequency streaming tokens (~30 fps) to prevent O(N^2) string/layout churn
        // while still flushing immediately on state transitions (start, complete, stop, error).
        if (Session.IsRunning && _lastRenderedState == TranslationState.Running)
        {
            var now = Environment.TickCount64;
            if (now - _lastStreamRenderTick < 33)
            {
                if (!_streamTimer.IsEnabled) _streamTimer.Start();
                return;
            }
        }
        _streamTimer.Stop();
        Refresh();
    }

    private void Refresh()
    {
        if (_disposed) return;
        _lastRenderedState = Session.State;
        _lastStreamRenderTick = Environment.TickCount64;
        var text = Session.Text;
        if (Result.Text != text) Result.Text = text;
        ShowStatus(Session.State == TranslationState.Idle ? "" : Session.Status);
        _count.Text = $"{Source.Text?.Length ?? 0} / 20000"; _count.FontSize = 10.5;
        _resultLabel.Text = Session.State switch
        { TranslationState.Running => "生成中", TranslationState.Completed => "已完成", TranslationState.Partial or TranslationState.Stopped when text.Length > 0 => "未完成", _ => "待翻译" };
        _resultLabel.FontSize = 11;
        Source.IsReadOnly = Session.IsRunning;
        _swap.IsEnabled = !Session.IsRunning && From.SelectedIndex > 0 && !Equals(From.SelectedItem, Target.SelectedItem);
        From.IsEnabled = Target.IsEnabled = _paste.IsEnabled = _clear.IsEnabled = !Session.IsRunning;
        Model.IsEnabled = !Session.IsRunning && Model.ItemCount > 0;
        _translate.Classes.Set("accent", !_unconfigured.IsVisible);
        _shelf.IsVisible = _copy.IsVisible = text.Length > 0;
        _shelf.IsEnabled = _copy.IsEnabled = !Session.IsRunning && text.Length > 0;
        _translate.IsEnabled = Session.IsRunning || (_resolved is not null && !string.IsNullOrWhiteSpace(Source.Text));
        _translate.Content = Session.IsRunning ? "停止生成" : text.Length > 0 ? "重新翻译" : "翻译";
        AutomationProperties.SetName(_translate, Session.IsRunning ? "停止翻译" : "开始翻译");
    }
    private void Reflow()
    {
        var narrow = Bounds.Width < 480;
        _editors.ColumnDefinitions[1].Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetColumn(_resultPane, narrow ? 0 : 1); Grid.SetRow(_resultPane, narrow ? 1 : 0);
        Source.Height = Result.Height = narrow ? 140 : 190;
        Model.Width = Bounds.Width < 420 ? 110 : 136;
        var actions = _footer.Children[1];
        Grid.SetColumn(actions, narrow ? 0 : 1); Grid.SetRow(actions, narrow ? 1 : 0);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
    }
    private void ShowStatus(string message) { _status.Text = message; _status.IsVisible = message.Length > 0; }
    private async void Run(Func<Task> operation)
    {
        try { await operation(); }
        catch (ArgumentException error) { ShowStatus(error.Message); }
        catch (Exception error)
        {
            Platform.AppLog.Write("TranslationPage operation failed: " + error);
            ShowStatus("操作未完成，请检查模型配置或系统剪贴板后重试。");
        }
    }
    internal void Leave() { ++_openRevision; _streamTimer.Stop(); Session.Stop(); }
    public void Dispose() { Leave(); _disposed = true; Session.Dispose(); Source.Text = ""; Result.Text = ""; }
    private static TextBox Editor(string name, string placeholder)
    {
        var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, FontSize = 13, LineHeight = 23, Padding = new Thickness(10), MinWidth = 0, Height = 190, BorderThickness = new Thickness(0), Watermark = placeholder };
        AutomationProperties.SetName(editor, name); return editor;
    }
    private static Border Pane(string label, Control editor, Control trailing)
    {
        var title = new Grid { ColumnDefinitions = new("*,Auto"), Margin = new Thickness(10, 8, 10, 0), Children = { Ui.Description(label), Ui.Column(trailing, 1) } };
        return new Border { Background = DesignTokens.Paint(DesignTokens.Surface), BorderBrush = DesignTokens.Paint(DesignTokens.Border), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), ClipToBounds = true,
            Child = new StackPanel { Children = { title, editor } } };
    }
    private static TextBlock ModelLabel(string? text) => new() { Text = text, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis };
    private sealed record ModelOption(ModelReference Reference, string MenuLabel) { public override string ToString() => Reference.ModelId; }
}
