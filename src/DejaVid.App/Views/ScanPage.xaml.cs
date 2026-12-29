using DejaVid.App.ViewModels;
using Microsoft.UI.Xaml.Controls;

namespace DejaVid.App.Views;

public sealed partial class ScanPage : Page
{
    public MainViewModel ViewModel => App.ViewModel;

    public ScanPage()
    {
        InitializeComponent();
    }
}
