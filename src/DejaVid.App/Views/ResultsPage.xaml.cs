using DejaVid.App.Services;
using DejaVid.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace DejaVid.App.Views;

public sealed partial class ResultsPage : Page
{
    public MainViewModel ViewModel => App.ViewModel;

    public ResultsPage()
    {
        InitializeComponent();
    }

    private void FilterChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string tag })
        {
            ViewModel.ApplyFilter(tag);
        }
    }

    private async void CompareGroup_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: DejaVid.Core.Models.DuplicateGroup group } && group.Items.Count >= 2)
        {
            var left = group.Items[0].Video;
            var right = group.Items[1].Video;
            if (!File.Exists(left.Path) || !File.Exists(right.Path))
            {
                ViewModel.StatusBanner = "One of the files is no longer on disk.";
                return;
            }

            var dialog = new SideBySidePreviewDialog(left, right, XamlRoot);
            await dialog.ShowAsync();
        }
    }

    private void OpenFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path })
        {
            WindowsShellService.OpenWithDefaultApp(path);
        }
    }

    private void RevealFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string path })
        {
            WindowsShellService.RevealInExplorer(path);
        }
    }

    private async void MoveToRecycleBin_Click(object sender, RoutedEventArgs e)
    {
        var (count, bytes) = ViewModel.GetSelectedRemovalStats();
        if (count == 0)
        {
            ViewModel.StatusBanner = "No duplicate files are selected for removal.";
            return;
        }

        var dialog = new ContentDialog
        {
            Title = "Move duplicates to Recycle Bin?",
            Content = $"This will move {count} file(s) ({MainViewModel.FormatSize(bytes)}) to the Windows Recycle Bin. You can restore them from the Recycle Bin anytime.",
            PrimaryButtonText = "Move to Recycle Bin",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ExecuteRecycleBinRemoval();
        }
    }

    private async void MoveToQuarantine_Click(object sender, RoutedEventArgs e)
    {
        if (App.MainWindowInstance is null) return;

        var (count, bytes) = ViewModel.GetSelectedRemovalStats();
        if (count == 0)
        {
            ViewModel.StatusBanner = "No duplicate files are selected to move.";
            return;
        }

        var picker = new FolderPicker();
        picker.FileTypeFilter.Add("*");
        var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        InitializeWithWindow.Initialize(picker, hwnd);

        var folder = await picker.PickSingleFolderAsync();
        if (folder is null) return;

        var dialog = new ContentDialog
        {
            Title = "Move duplicates to Quarantine folder?",
            Content = $"Move {count} file(s) ({MainViewModel.FormatSize(bytes)}) into:\n{folder.Path}",
            PrimaryButtonText = "Move Files",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot
        };

        if (await dialog.ShowAsync() == ContentDialogResult.Primary)
        {
            ViewModel.ExecuteQuarantineMove(folder.Path);
        }
    }

    private async void ExportCsv_Click(object sender, RoutedEventArgs e) => await ExportAsync(asCsv: true);

    private async void ExportJson_Click(object sender, RoutedEventArgs e) => await ExportAsync(asCsv: false);

    private async Task ExportAsync(bool asCsv)
    {
        if (App.MainWindowInstance is null || ViewModel.LastResult is null) return;

        var picker = new FileSavePicker
        {
            SuggestedFileName = "dejavid_report"
        };
        if (asCsv)
        {
            picker.FileTypeChoices.Add("CSV Report", new[] { ".csv" });
        }
        else
        {
            picker.FileTypeChoices.Add("JSON Report", new[] { ".json" });
        }

        var hwnd = WindowNative.GetWindowHandle(App.MainWindowInstance);
        InitializeWithWindow.Initialize(picker, hwnd);

        var file = await picker.PickSaveFileAsync();
        if (file is not null)
        {
            await ViewModel.ExportReportAsync(file.Path, asCsv);
        }
    }
}
