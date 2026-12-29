using System.Globalization;
using System.Text;
using System.Text.Json;
using DejaVid.Core.Models;

namespace DejaVid.Core.Export;

public static class ReportExporter
{
    public static async Task ExportJsonAsync(ScanResult result, string outputPath, CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            generatedUtc = DateTime.UtcNow,
            totalVideosScanned = result.TotalVideosScanned,
            cacheHits = result.CacheHits,
            totalRecoverableBytes = result.TotalRecoverableBytes,
            elapsedSeconds = Math.Round(result.Elapsed.TotalSeconds, 2),
            groups = result.Groups.Select(g => new
            {
                groupId = g.GroupId,
                matchKind = g.MatchKind.ToString(),
                similarity = g.Similarity,
                recoverableBytes = g.RecoverableBytes,
                items = g.Items.Select(i => new
                {
                    path = i.Video.Path,
                    fileSize = i.Video.FileSize,
                    resolution = i.Video.ResolutionLabel,
                    codec = i.Video.Codec,
                    fps = i.Video.Fps,
                    durationSec = Math.Round(i.Video.DurationSec, 2),
                    bitrateBps = i.Video.BitrateBps,
                    isRecommendedKeep = i.IsRecommendedKeep,
                    isSelectedForRemoval = i.IsSelectedForRemoval
                })
            })
        };

        var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(outputPath, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }

    public static async Task ExportCsvAsync(ScanResult result, string outputPath, CancellationToken cancellationToken = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine("GroupId,MatchKind,Similarity,RecommendedKeep,SelectedForRemoval,Resolution,Codec,FPS,DurationSec,FileSizeBytes,Path");

        foreach (var group in result.Groups)
        {
            foreach (var item in group.Items)
            {
                var v = item.Video;
                sb.Append(group.GroupId).Append(',')
                  .Append(group.MatchKind).Append(',')
                  .Append(group.Similarity.ToString("0.0000", CultureInfo.InvariantCulture)).Append(',')
                  .Append(item.IsRecommendedKeep).Append(',')
                  .Append(item.IsSelectedForRemoval).Append(',')
                  .Append(EscapeCsv(v.ResolutionLabel)).Append(',')
                  .Append(EscapeCsv(v.Codec)).Append(',')
                  .Append(v.Fps.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                  .Append(v.DurationSec.ToString("0.##", CultureInfo.InvariantCulture)).Append(',')
                  .Append(v.FileSize).Append(',')
                  .Append(EscapeCsv(v.Path)).AppendLine();
            }
        }

        await File.WriteAllTextAsync(outputPath, sb.ToString(), Encoding.UTF8, cancellationToken).ConfigureAwait(false);
    }

    private static string EscapeCsv(string? value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
        {
            return $"\"{value.Replace("\"", "\"\"")}\"";
        }
        return value;
    }
}
