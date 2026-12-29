using DejaVid.App.ViewModels;
using Microsoft.UI.Xaml;

namespace DejaVid.App;

public partial class App : Application
{
    public static MainViewModel ViewModel { get; } = new();
    public static MainWindow? MainWindowInstance { get; private set; }

    public App()
    {
        InitializeComponent();
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        ViewModel.LoadSettingsSync();
        MainWindowInstance = new MainWindow();
        MainWindowInstance.Activate();
        await ViewModel.RefreshCacheStatsAsync();
    }
}
