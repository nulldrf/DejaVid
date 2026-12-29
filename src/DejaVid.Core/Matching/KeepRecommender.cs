using DejaVid.Core.Models;

namespace DejaVid.Core.Matching;

public static class KeepRecommender
{
    public static double ScoreVideo(VideoFile video, KeepPriority priority) => priority switch
    {
        KeepPriority.HighestQuality => ComputeQualityScore(video),
        KeepPriority.LargestFile => video.FileSize,
        KeepPriority.NewestModified => video.LastWriteUtcTicks,
        KeepPriority.OldestModified => -video.LastWriteUtcTicks,
        _ => ComputeQualityScore(video)
    };

    public static void ApplyRecommendations(DuplicateGroup group, KeepPriority priority)
    {
        if (group.Items.Count == 0)
        {
            return;
        }

        foreach (var item in group.Items)
        {
            item.QualityScore = ScoreVideo(item.Video, priority);
            item.IsRecommendedKeep = false;
            item.IsSelectedForRemoval = false;
        }

        // Order best copy first: highest score, then larger file, then shorter path, then deterministic alphabetical
        group.Items.Sort((a, b) =>
        {
            var scoreCmp = b.QualityScore.CompareTo(a.QualityScore);
            if (scoreCmp != 0) return scoreCmp;

            var sizeCmp = b.Video.FileSize.CompareTo(a.Video.FileSize);
            if (sizeCmp != 0) return sizeCmp;

            var pathLenCmp = a.Video.Path.Length.CompareTo(b.Video.Path.Length);
            if (pathLenCmp != 0) return pathLenCmp;

            return StringComparer.OrdinalIgnoreCase.Compare(a.Video.Path, b.Video.Path);
        });

        group.Items[0].IsRecommendedKeep = true;
        group.Items[0].IsSelectedForRemoval = false;

        for (var i = 1; i < group.Items.Count; i++)
        {
            group.Items[i].IsRecommendedKeep = false;
            group.Items[i].IsSelectedForRemoval = true;
        }
    }

    private static double ComputeQualityScore(VideoFile video)
    {
        // Primary: pixel resolution (e.g., 4K = 8.29M, 1080p = 2.07M, 540p = 0.52M)
        var pixelScore = video.PixelCount * 1000.0;

        // Secondary: codec-adjusted bitrate
        var codecMultiplier = GetCodecEfficiencyMultiplier(video.Codec);
        var effectiveBitrate = video.BitrateBps > 0
            ? video.BitrateBps * codecMultiplier
            : (video.DurationSec > 0 ? (video.FileSize * 8.0 / video.DurationSec) * codecMultiplier : 0);

        // Tertiary: frame rate
        var fpsBonus = video.Fps * 5000.0;

        return pixelScore + (effectiveBitrate / 100.0) + fpsBonus;
    }

    private static double GetCodecEfficiencyMultiplier(string? codec)
    {
        if (string.IsNullOrWhiteSpace(codec))
        {
            return 1.0;
        }

        var c = codec.Trim().ToUpperInvariant();
        return c switch
        {
            "AV1" or "AV01" => 1.35,
            "HEVC" or "H265" or "H.265" or "X265" => 1.25,
            "VP9" => 1.20,
            "H264" or "AVC" or "AVC1" or "H.264" => 1.00,
            "MPEG4" or "MPEG2VIDEO" or "MSMPEG4V3" or "WMV3" => 0.80,
            _ => 0.95
        };
    }
}
