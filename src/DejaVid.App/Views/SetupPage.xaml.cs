using DejaVid.App.Services;
using DejaVid.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using WinRT.Interop;

namespace DejaVid.App.Views;

public sealed partial class SetupPage : Page
{
    public MainViewModel ViewModel => App.ViewModel;

    public SetupPage()
    {
        InitializeComponent();
    }

    private void AddFolder_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance is null) return;

        var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        var selected = WindowsShellService.PickFolders(hwnd, ViewModel.LastBrowseFolder, out var lastViewed);

        if (!string.IsNullOrWhiteSpace(lastViewed))
        {
            ViewModel.LastBrowseFolder = lastViewed;
        }

        if (selected.Count > 0)
        {
            ViewModel.AddFolders(selected);
        }
    }

    private void RemoveFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string folderPath })
        {
            ViewModel.RemoveFolder(folderPath);
        }
    }

    private void FoldersCard_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void FoldersCard_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        var items = await e.DataView.GetStorageItemsAsync();
        var droppedFolders = items.OfType<StorageFolder>().Select(f => f.Path).ToList();
        if (droppedFolders.Count > 0)
        {
            ViewModel.AddFolders(droppedFolders);
        }
    }
}
