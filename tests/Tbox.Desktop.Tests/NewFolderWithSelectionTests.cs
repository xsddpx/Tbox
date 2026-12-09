using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless.XUnit;
using Avalonia.Themes.Fluent;
using Avalonia.VisualTree;
using Tbox.Core;
using Tbox.Desktop.Models;
using Tbox.Desktop.Platform;
using Tbox.Desktop.Views;
using Xunit;

namespace Tbox.Desktop.Tests;

public sealed class NewFolderWithSelectionTests
{
    [AvaloniaFact]
    public async Task FoldersPageShowsAndTogglesNewFolderWithSelectionOnlyWhenSupported()
    {
        if (!Application.Current!.Styles.OfType<FluentTheme>().Any())
            Application.Current.Styles.Add(DesignTokens.CreateTheme());

        var settingsPath = Path.Combine(Path.GetTempPath(), $"tbox-settings-{Guid.NewGuid():N}.json");
        try
        {
            using var unsupportedController = new DesktopController(
                new TestPlatform(supportsNewFolder: false),
                new ClassicDesktopStyleApplicationLifetime(),
                settingsPath);
            var unsupportedWindow = unsupportedController.Main = new MainWindow(unsupportedController);
            await unsupportedController.InitializeAsync([]);
            unsupportedWindow.Show();
            try
            {
                unsupportedWindow.Navigate(MainPage.Folders);
                unsupportedWindow.UpdateLayout();
                Assert.DoesNotContain(
                    unsupportedWindow.CurrentPageView.GetVisualDescendants().OfType<ToggleSwitch>(),
                    t => AutomationProperties.GetName(t) == "用所选项目新建文件夹");
            }
            finally
            {
                unsupportedWindow.Close();
            }

            using var supportedController = new DesktopController(
                new TestPlatform(supportsNewFolder: true),
                new ClassicDesktopStyleApplicationLifetime(),
                settingsPath);
            var supportedWindow = supportedController.Main = new MainWindow(supportedController);
            await supportedController.InitializeAsync([]);
            supportedWindow.Show();
            try
            {
                supportedWindow.Navigate(MainPage.Folders);
                supportedWindow.UpdateLayout();
                var toggle = Assert.Single(
                    supportedWindow.CurrentPageView.GetVisualDescendants().OfType<ToggleSwitch>(),
                    t => AutomationProperties.GetName(t) == "用所选项目新建文件夹");
                Assert.True(toggle.IsChecked);

                await supportedController.SetNewFolderWithSelectionAsync(false);
                supportedWindow.Refresh();
                Assert.False(toggle.IsChecked);
                Assert.False(supportedController.Settings.NewFolderWithSelectionEnabled);
            }
            finally
            {
                supportedWindow.Close();
            }
        }
        finally
        {
            if (File.Exists(settingsPath)) File.Delete(settingsPath);
        }
    }

    private sealed class TestPlatform(bool supportsNewFolder) : IPlatformServices
    {
        public bool HasScreenPermission => true;
        public bool SupportsNewFolderWithSelection => supportsNewFolder;
        public bool RequestScreenPermission() => true;
        public void OpenScreenPermissionSettings() { }
        public Task<IReadOnlyList<CapturedDisplay>> CaptureAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CapturedDisplay>>([]);
        public Task<CapturedPixels> CaptureRegionAsync(DesktopPlacement region, CancellationToken cancellationToken) =>
            Task.FromResult(new CapturedPixels([], 0, 0));
        public Task<RecognitionResult> RecognizeAsync(byte[] png, CancellationToken cancellationToken) =>
            Task.FromResult(new RecognitionResult("", []));
        public bool RegisterHotkey(HotkeyBinding binding, Action<HotkeyAction> onPressed) => true;
        public void UnregisterHotkey(HotkeyAction action) { }
        public void PlaceWindow(nint handle, DesktopPlacement placement, bool overlay) { }
        public void MoveToPointer(nint handle) { }
        public DesktopPlacement GetWindowPlacement(nint handle) => new(0, 0, 800, 600);
        public DesktopPlacement GetWorkArea(nint handle) => new(0, 0, 1920, 1080);
        public DesktopPlacement GetWorkAreaFor(DesktopPlacement region) => new(0, 0, 1920, 1080);
        public double DesktopUnitsPerDip(nint handle) => 1.0;
        public DesktopPoint GetPointerPosition() => new(0, 0);
        public ICaptureTargetSource CreateCaptureTargets() => new NoopCaptureTargets();
        public void PrepareCaptureOverlay(nint handle, bool clickThrough) { }
        public IRegionRecorder CreateRecorder(RecordingArea area, bool systemAudio, bool cursor, int framesPerSecond) =>
            throw new NotSupportedException();
        public IFolderNavigation CreateFolderNavigation() => new NoopFolderNavigation();
        public IStartupRegistration CreateStartupRegistration() => new NoopStartupRegistration();
        public IKeepAwake CreateKeepAwake(string stateDirectory) => new NoopKeepAwake();
        public void Dispose() { }

        private sealed class NoopCaptureTargets : ICaptureTargetSource
        {
            public bool EnableElementDetection() => false;
            public CaptureTargetBounds? FindTarget(CaptureDetectionMode mode, DesktopPoint point) => null;
        }

        private sealed class NoopFolderNavigation : IFolderNavigation
        {
            public string CurrentDirectory => "";
            public bool HasPermission => true;
            public bool RequestPermission() => true;
            public void Start() { }
            public void Stop() { }
            public Task<FolderNavigationResult> JumpAsync(Shortcut shortcut, CancellationToken cancellationToken) =>
                Task.FromResult(new FolderNavigationResult(false));
            public Task<FolderDialogTarget?> FindDialogAsync(long? retainedTarget, nint activeBar, CancellationToken cancellationToken) =>
                Task.FromResult<FolderDialogTarget?>(null);
            public Task<IReadOnlyList<string>> GetOpenFoldersAsync(CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<string>>([]);
            public Task<IReadOnlyList<string>> SearchFoldersAsync(string query, CancellationToken cancellationToken) =>
                Task.FromResult<IReadOnlyList<string>>([]);
            public Task<bool> RestoreDialogAsync(long target, nint activeBar, CancellationToken cancellationToken) =>
                Task.FromResult(false);
            public Task<FolderNavigationResult> JumpToAsync(long target, nint activeBar, string path, Shortcut? shortcut, CancellationToken cancellationToken) =>
                Task.FromResult(new FolderNavigationResult(false));
            public void Dispose() { }
        }

        private sealed class NoopStartupRegistration : IStartupRegistration
        {
            public Task<StartupState> ReadAsync() => Task.FromResult(new StartupState(false));
            public Task<StartupState> SetEnabledAsync(bool enabled) => Task.FromResult(new StartupState(enabled));
        }

        private sealed class NoopKeepAwake : IKeepAwake
        {
            public bool HasLid => false;
            public Task<KeepAwakeResult> ApplyAsync(KeepAwakeRequest request) =>
                Task.FromResult(new KeepAwakeResult(request));
            public void Dispose() { }
        }
    }
}
