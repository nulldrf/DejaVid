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
        if (App.MainWindowInstance is null) return;

        var picker = new FileOpenPicker();
        picker.FileTypeFilter.Add(".exe");
        var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSingleFileAsync();
        if (file is not null)
        {
            ViewModel.CustomFfmpegFullPath = file.Path;
            ViewModel.RefreshToolStatus();
            await ViewModel.SaveSettingsAsync();
        }
    }
}
