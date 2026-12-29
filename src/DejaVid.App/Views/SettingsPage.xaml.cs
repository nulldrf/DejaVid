using DejaVid.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DejaVid.App.Views;

public sealed partial class SettingsPage : Page
{
    public MainViewModel ViewModel => App.ViewModel;

    public SettingsPage()
    {
        InitializeComponent();
        ActualThemeChanged += (_, _) => UpdateAboutLogo();
        Loaded += async (_, _) =>
        {
            UpdateAboutLogo();
            ViewModel.RefreshToolStatus();
            await ViewModel.RefreshCacheStatsAsync();
        };
    }

    private void UpdateAboutLogo()
    {
        var assetName = ActualTheme == ElementTheme.Dark
            ? "dejavid-logo-dark.png"
            : "dejavid-logo-light.png";
        AboutLogoImage.Source = new BitmapImage(new Uri($"ms-appx:///Assets/{assetName}"));
    }

    private async void BrowseFfmpegFull_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickExeAsync();
        if (path is not null)
        {
            ViewModel.CustomFfmpegFullPath = path;
            ViewModel.RefreshToolStatus();
            await ViewModel.SaveSettingsAsync();
        }
    }

    private async void BrowseFpcalc_Click(object sender, RoutedEventArgs e)
    {
        var path = await PickExeAsync();
        if (path is not null)
        {
            ViewModel.CustomFpcalcPath = path;
            ViewModel.RefreshToolStatus();
            await ViewModel.SaveSettingsAsync();
        }
    }

    private async void ResetDefaults_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "Reset advanced settings?",
            Content = "This restores worker threads, matching/sampling values, exclusions, and thumbnail generation to their default settings. Your scan folders and tool paths are kept.",
            PrimaryButtonText = "Reset Defaults",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ResetAdvancedDefaults();
        }
    }

    private static async Task<string?> PickExeAsync()
    {
        if (App.MainWindowInstance is null) return null;

        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        return file?.Path;
    }
}
