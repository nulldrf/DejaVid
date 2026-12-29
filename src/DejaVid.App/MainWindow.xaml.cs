using DejaVid.App.Services;
using DejaVid.App.Views;
using DejaVid.Core.Storage;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Graphics;
using WinRT.Interop;

namespace DejaVid.App;

public sealed partial class MainWindow : Window
{
    private bool _isApplyingSavedBounds;
    private readonly TrayAndTaskbarProgressService? _trayProgress;

    public MainWindow()
    {
        InitializeComponent();

        // Dedicated Fluent Title Bar keeps native Minimize/Maximize/Close buttons always visible and unobstructed
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        ConfigureWindowAndRestoreState();

        var hwnd = WindowNative.GetWindowHandle(this);
        if (hwnd != nint.Zero && DispatcherQueue is not null)
        {
            _trayProgress = new TrayAndTaskbarProgressService(hwnd, DispatcherQueue);
        }

        NavView.IsPaneOpen = App.ViewModel.IsNavPaneOpen;
        NavigateTo("setup");

        Closed += MainWindow_Closed;
    }

    public void UpdateScanIndicator(TrayScanVisualState state, double percent, string? detail = null) =>
        _trayProgress?.UpdateProgress(state, percent, detail);

    private void ConfigureWindowAndRestoreState()
    {
        var appWindow = AppWindow;
        if (appWindow is null) return;

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "dejavid.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        if (appWindow.Presenter is OverlappedPresenter minPresenter)
        {
            minPresenter.PreferredMinimumWidth = SettingsStore.MinWindowWidth;
            minPresenter.PreferredMinimumHeight = SettingsStore.MinWindowHeight;
        }

        _isApplyingSavedBounds = true;
        try
        {
            var vm = App.ViewModel;
            var targetWidth = Math.Max(SettingsStore.MinWindowWidth, vm.WindowWidth);
            var targetHeight = Math.Max(SettingsStore.MinWindowHeight, vm.WindowHeight);

            // Clamp restored window to the active monitor's WorkArea so the title bar and Close button are never off-screen
            var desiredRect = new RectInt32(
                vm.WindowX ?? 0,
                vm.WindowY ?? 0,
                targetWidth,
                targetHeight);

            var displayArea = (vm.WindowX.HasValue && vm.WindowY.HasValue)
                ? DisplayArea.GetFromRect(desiredRect, DisplayAreaFallback.Primary)
                : DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary);

            var workArea = displayArea.WorkArea;
            var clampedWidth = Math.Clamp(targetWidth, Math.Min(SettingsStore.MinWindowWidth, workArea.Width), workArea.Width);
            var clampedHeight = Math.Clamp(targetHeight, Math.Min(SettingsStore.MinWindowHeight, workArea.Height), workArea.Height);

            int finalX;
            int finalY;
            if (vm.WindowX.HasValue && vm.WindowY.HasValue)
            {
                finalX = Math.Clamp(vm.WindowX.Value, workArea.X, Math.Max(workArea.X, workArea.X + workArea.Width - clampedWidth));
                finalY = Math.Clamp(vm.WindowY.Value, workArea.Y, Math.Max(workArea.Y, workArea.Y + workArea.Height - clampedHeight));
            }
            else
            {
                finalX = workArea.X + Math.Max(0, (workArea.Width - clampedWidth) / 2);
                finalY = workArea.Y + Math.Max(0, (workArea.Height - clampedHeight) / 2);
            }

            appWindow.MoveAndResize(new RectInt32(finalX, finalY, clampedWidth, clampedHeight));

            if (vm.IsWindowMaximized && appWindow.Presenter is OverlappedPresenter maxPresenter)
            {
                maxPresenter.Maximize();
            }
        }
        finally
        {
            _isApplyingSavedBounds = false;
        }

        appWindow.Changed += AppWindow_Changed;
    }

    private void AppWindow_Changed(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (_isApplyingSavedBounds) return;
        if (!args.DidSizeChange && !args.DidPositionChange && !args.DidPresenterChange) return;

        var vm = App.ViewModel;
        if (sender.Presenter is OverlappedPresenter presenter)
        {
            if (presenter.State == OverlappedPresenterState.Minimized)
            {
                return;
            }

            vm.IsWindowMaximized = presenter.State == OverlappedPresenterState.Maximized;
            if (presenter.State == OverlappedPresenterState.Restored)
            {
                var w = sender.Size.Width;
                var h = sender.Size.Height;
                if (w < SettingsStore.MinWindowWidth || h < SettingsStore.MinWindowHeight)
                {
                    _isApplyingSavedBounds = true;
                    try
                    {
                        var clampedW = Math.Max(SettingsStore.MinWindowWidth, w);
                        var clampedH = Math.Max(SettingsStore.MinWindowHeight, h);
                        sender.Resize(new SizeInt32(clampedW, clampedH));
                        w = clampedW;
                        h = clampedH;
                    }
                    finally
                    {
                        _isApplyingSavedBounds = false;
                    }
                }

                vm.WindowWidth = w;
                vm.WindowHeight = h;
                vm.WindowX = sender.Position.X;
                vm.WindowY = sender.Position.Y;
            }
        }
    }

    private void NavView_PaneStateChanged(NavigationView sender, object args)
    {
        App.ViewModel.IsNavPaneOpen = sender.IsPaneOpen;
    }

    private void MainWindow_Closed(object sender, WindowEventArgs args)
    {
        _trayProgress?.Dispose();
        // Always flush remembered window size, position, maximized state, sidebar state, and UI settings
        App.ViewModel.SaveSettingsSync();
    }

    public void NavigateTo(string tag)
    {
        var targetPage = tag switch
        {
            "setup" => typeof(SetupPage),
            "scan" => typeof(ScanPage),
            "results" => typeof(ResultsPage),
            "settings" => typeof(SettingsPage),
            _ => typeof(SetupPage)
        };

        if (ContentFrame.CurrentSourcePageType != targetPage)
        {
            ContentFrame.Navigate(targetPage);
        }

        if (tag == "settings")
        {
            NavView.SelectedItem = NavView.SettingsItem;
        }
        else
        {
            foreach (var item in NavView.MenuItems)
            {
                if (item is NavigationViewItem navItem && string.Equals(navItem.Tag as string, tag, StringComparison.Ordinal))
                {
                    NavView.SelectedItem = navItem;
                    break;
                }
            }
        }
    }

    private void NavView_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.IsSettingsSelected)
        {
            NavigateTo("settings");
            return;
        }

        if (args.SelectedItemContainer?.Tag is string tag)
        {
            NavigateTo(tag);
        }
    }
}
