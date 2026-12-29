using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace DejaVid.Core.Models;

public enum MatchKind
{
    Exact = 0,
    Visual = 1,
    VisualMirrored = 2,
    Trimmed = 3,
    Audio = 4
}

public sealed class DuplicateItem : INotifyPropertyChanged
{
    private bool _isRecommendedKeep;
    private bool _isSelectedForRemoval;

    public required VideoFile Video { get; init; }

    public bool IsRecommendedKeep
    {
        get => _isRecommendedKeep;
        set
        {
            if (_isRecommendedKeep != value)
            {
                _isRecommendedKeep = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(KeepBadgeLabel));
            }
        }
    }

    public bool IsSelectedForRemoval
    {
        get => _isSelectedForRemoval;
        set
        {
            if (_isSelectedForRemoval != value)
            {
                _isSelectedForRemoval = value;
                OnPropertyChanged();
            }
        }
    }

    public double QualityScore { get; set; }

    public string KeepBadgeLabel => IsRecommendedKeep ? "Recommended Keep" : string.Empty;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public sealed class DuplicateGroup
{
    public int GroupId { get; init; }
    public MatchKind MatchKind { get; init; }
    public double Similarity { get; init; }
    public List<DuplicateItem> Items { get; init; } = new();

    public long RecoverableBytes => Items
        .Where(i => !i.IsRecommendedKeep)
        .Sum(i => i.Video.FileSize);

    public long SelectedRemovalBytes => Items
        .Where(i => i.IsSelectedForRemoval)
        .Sum(i => i.Video.FileSize);

    public string MatchBadge => MatchKind switch
    {
        MatchKind.Exact => "100% Match • Exact",
        MatchKind.Visual => $"{Math.Round(Similarity * 100):0}% Match • Visual",
        MatchKind.VisualMirrored => $"{Math.Round(Similarity * 100):0}% Match • Visual (Mirrored)",
        MatchKind.Trimmed => $"{Math.Round(Similarity * 100):0}% Match • Trimmed Clip",
        MatchKind.Audio => $"{Math.Round(Similarity * 100):0}% Match • Audio",
        _ => $"{Math.Round(Similarity * 100):0}% Match"
    };

    public string ItemCountLabel => $"{Items.Count} files";
}
