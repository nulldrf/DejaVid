using DejaVid.Core.Models;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace DejaVid.App.Views;

/// <summary>
/// In-app synchronized side-by-side video comparison dialog using native WinUI 3 MediaPlayerElement.
/// Releases both MediaPlayer instances immediately on close so files are never locked before cleanup.
/// </summary>
public sealed class SideBySidePreviewDialog : ContentDialog
{
    private readonly MediaPlayer _leftPlayer = new();
    private readonly MediaPlayer _rightPlayer = new();

    public SideBySidePreviewDialog(VideoFile left, VideoFile right, XamlRoot xamlRoot)
    {
        XamlRoot = xamlRoot;
        Title = "Side-by-Side Comparison";
        CloseButtonText = "Close";
        DefaultButton = ContentDialogButton.Close;

        _leftPlayer.Source = MediaSource.CreateFromUri(new Uri(left.Path));
        _rightPlayer.Source = MediaSource.CreateFromUri(new Uri(right.Path));

        var leftPane = BuildVideoPane(left, _leftPlayer, "Copy A (Recommended Keep)");
        var rightPane = BuildVideoPane(right, _rightPlayer, "Copy B (Duplicate)");

        var availableWidth = xamlRoot.Size.Width > 0 ? Math.Clamp(xamlRoot.Size.Width - 120, 520, 920) : 720;
        var compareGrid = new Grid { ColumnSpacing = 12, Width = availableWidth };
        compareGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        compareGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(leftPane, 0);
        Grid.SetColumn(rightPane, 1);
        compareGrid.Children.Add(leftPane);
        compareGrid.Children.Add(rightPane);

        var playBothBtn = new Button { Content = "Play Both" };
        playBothBtn.Click += (_, _) =>
        {
            _leftPlayer.Play();
            _rightPlayer.Play();
        };

        var pauseBothBtn = new Button { Content = "Pause Both" };
        pauseBothBtn.Click += (_, _) =>
        {
            _leftPlayer.Pause();
            _rightPlayer.Pause();
        };

        var restartBtn = new Button { Content = "Restart Both" };
        restartBtn.Click += (_, _) =>
        {
            _leftPlayer.PlaybackSession.Position = TimeSpan.Zero;
            _rightPlayer.PlaybackSession.Position = TimeSpan.Zero;
            _leftPlayer.Play();
            _rightPlayer.Play();
        };

        var controls = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        controls.Children.Add(playBothBtn);
        controls.Children.Add(pauseBothBtn);
        controls.Children.Add(restartBtn);

        var root = new StackPanel { Spacing = 12 };
        root.Children.Add(compareGrid);
        root.Children.Add(controls);

        Content = root;

        Closed += (_, _) =>
        {
            _leftPlayer.Pause();
            _rightPlayer.Pause();
            _leftPlayer.Source = null;
            _rightPlayer.Source = null;
            _leftPlayer.Dispose();
            _rightPlayer.Dispose();
        };
    }

    private static StackPanel BuildVideoPane(VideoFile video, MediaPlayer player, string roleLabel)
    {
        var element = new MediaPlayerElement
        {
            AreTransportControlsEnabled = true,
            AutoPlay = false,
            Height = 240
        };
        element.SetMediaPlayer(player);

        var panel = new StackPanel { Spacing = 6 };
        panel.Children.Add(new TextBlock
        {
            Text = $"{roleLabel}: {video.FileName}",
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(new TextBlock
        {
            Text = $"{video.ResolutionLabel} • {video.Codec} • {video.FpsLabel} • {video.DurationLabel} • {video.FileSizeLabel}",
            FontSize = 12,
            Opacity = 0.75,
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        panel.Children.Add(element);
        return panel;
    }
}
