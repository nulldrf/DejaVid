using DejaVid.Core.Models;
using DejaVid.Core.Scanning;

namespace DejaVid.Core.Matching;

public sealed class DuplicateMatcher
{
    public IReadOnlyList<DuplicateGroup> Match(IReadOnlyList<VideoFile> videos, ScanOptions options)
    {
        var n = videos.Count;
        if (n < 2)
        {
            return Array.Empty<DuplicateGroup>();
        }

        var dsu = new DisjointSet(n);
        var pairMatches = new List<(int A, int B, MatchKind Kind, double Similarity)>();

        // Stage 1: Exact matches (size + full SHA-256)
        if (options.EnableExactMatch)
        {
            var exactBuckets = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var i = 0; i < n; i++)
            {
                var hash = videos[i].FullHash;
                if (hash is null || hash.Length == 0) continue;

                var key = $"{videos[i].FileSize}:{Convert.ToHexString(hash)}";
                if (!exactBuckets.TryGetValue(key, out var list))
                {
                    list = new List<int>();
                    exactBuckets[key] = list;
                }
                list.Add(i);
            }

            foreach (var list in exactBuckets.Values)
            {
                if (list.Count < 2) continue;
                var anchor = list[0];
                for (var k = 1; k < list.Count; k++)
                {
                    dsu.Union(anchor, list[k]);
                    pairMatches.Add((anchor, list[k], MatchKind.Exact, 1.0));
                }
            }
        }

        // Stage 2+: Visual, Mirrored, Trimmed, and Audio comparisons
        var runVisual = options.EnableVisualMatch || options.EnableMirroredCheck || options.EnableTrimmedClipMatch;
        var runAudio = options.EnableAudioFingerprint;
        var threshold = Math.Clamp(options.SimilarityThreshold, 0.50, 1.00);
        var requireDurationBucket = !options.EnableTrimmedClipMatch && options.TimeRange.Mode == TimeRangeMode.Full;

        if (runVisual || runAudio)
        {
            for (var i = 0; i < n; i++)
            {
                var a = videos[i];
                for (var j = i + 1; j < n; j++)
                {
                    if (dsu.Find(i) == dsu.Find(j))
                    {
                        continue; // Already grouped (e.g., exact duplicate)
                    }

                    var b = videos[j];
                    var bestKind = (MatchKind?)null;
                    var bestSim = 0.0;

                    if (runVisual && a.FrameHashes.Length > 0 && b.FrameHashes.Length > 0)
                    {
                        var withinDuration = !requireDurationBucket ||
                            Math.Abs(a.DurationSec - b.DurationSec) <= options.DurationToleranceSeconds;

                        if (withinDuration)
                        {
                            if (options.EnableVisualMatch)
                            {
                                var sim = PerceptualHasher.CompareSequences(a.FrameHashes, b.FrameHashes);
                                if (sim >= threshold && sim > bestSim)
                                {
                                    bestSim = sim;
                                    bestKind = MatchKind.Visual;
                                }
                            }

                            if (options.EnableMirroredCheck && b.FlipHashes.Length > 0)
                            {
                                var simFlip = PerceptualHasher.CompareSequences(a.FrameHashes, b.FlipHashes);
                                if (simFlip >= threshold && simFlip > bestSim)
                                {
                                    bestSim = simFlip;
                                    bestKind = MatchKind.VisualMirrored;
                                }
                            }
                        }

                        if (options.EnableTrimmedClipMatch)
                        {
                            var simTrim = PerceptualHasher.CompareSubsequence(a.FrameHashes, b.FrameHashes);
                            if (simTrim >= threshold && simTrim > bestSim)
                            {
                                bestSim = simTrim;
                                bestKind = MatchKind.Trimmed;
                            }

                            if (options.EnableMirroredCheck && b.FlipHashes.Length > 0)
                            {
                                var simTrimFlip = PerceptualHasher.CompareSubsequence(a.FrameHashes, b.FlipHashes);
                                if (simTrimFlip >= threshold && simTrimFlip > bestSim)
                                {
                                    bestSim = simTrimFlip;
                                    bestKind = MatchKind.Trimmed;
                                }
                            }
                        }
                    }

                    if (bestKind is null && runAudio && a.AudioFingerprint.Length > 0 && b.AudioFingerprint.Length > 0)
                    {
                        var audioSim = AudioFingerprinter.CompareFingerprints(a.AudioFingerprint, b.AudioFingerprint);
                        if (audioSim >= threshold && audioSim > bestSim)
                        {
                            bestSim = audioSim;
                            bestKind = MatchKind.Audio;
                        }
                    }

                    if (bestKind is not null)
                    {
                        dsu.Union(i, j);
                        pairMatches.Add((i, j, bestKind.Value, bestSim));
                    }
                }
            }
        }

        // Collect connected components with >= 2 videos
        var components = new Dictionary<int, List<int>>();
        for (var i = 0; i < n; i++)
        {
            var root = dsu.Find(i);
            if (!components.TryGetValue(root, out var list))
            {
                list = new List<int>();
                components[root] = list;
            }
            list.Add(i);
        }

        var groups = new List<DuplicateGroup>();
        var nextId = 1;

        foreach (var (root, indices) in components)
        {
            if (indices.Count < 2)
            {
                continue;
            }

            var groupPairs = pairMatches
                .Where(p => dsu.Find(p.A) == root)
                .ToList();

            var kind = DetermineGroupKind(groupPairs);
            var similarity = groupPairs.Count > 0 ? groupPairs.Average(p => p.Similarity) : 1.0;

            var group = new DuplicateGroup
            {
                GroupId = nextId++,
                MatchKind = kind,
                Similarity = Math.Round(similarity, 4),
                Items = indices.Select(idx => new DuplicateItem { Video = videos[idx] }).ToList()
            };

            KeepRecommender.ApplyRecommendations(group, options.KeepPriority);
            groups.Add(group);
        }

        // Sort largest recoverable space first
        groups.Sort((a, b) => b.RecoverableBytes.CompareTo(a.RecoverableBytes));
        return groups;
    }

    private static MatchKind DetermineGroupKind(List<(int A, int B, MatchKind Kind, double Similarity)> pairs)
    {
        if (pairs.Count == 0) return MatchKind.Visual;
        if (pairs.All(p => p.Kind == MatchKind.Exact)) return MatchKind.Exact;
        if (pairs.Any(p => p.Kind == MatchKind.VisualMirrored)) return MatchKind.VisualMirrored;
        if (pairs.Any(p => p.Kind == MatchKind.Trimmed)) return MatchKind.Trimmed;
        if (pairs.Any(p => p.Kind == MatchKind.Audio) && !pairs.Any(p => p.Kind == MatchKind.Visual)) return MatchKind.Audio;
        return MatchKind.Visual;
    }

    private sealed class DisjointSet
    {
        private readonly int[] _parent;
        private readonly int[] _rank;

        public DisjointSet(int size)
        {
            _parent = new int[size];
            _rank = new int[size];
            for (var i = 0; i < size; i++) _parent[i] = i;
        }

        public int Find(int x)
        {
            while (_parent[x] != x)
            {
                _parent[x] = _parent[_parent[x]];
                x = _parent[x];
            }
            return x;
        }

        public void Union(int a, int b)
        {
            var ra = Find(a);
            var rb = Find(b);
            if (ra == rb) return;

            if (_rank[ra] < _rank[rb])
            {
                _parent[ra] = rb;
            }
            else if (_rank[ra] > _rank[rb])
            {
                _parent[rb] = ra;
            }
            else
            {
                _parent[rb] = ra;
                _rank[ra]++;
            }
        }
    }
}
