using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DejaVid.App.Services;
using DejaVid.Core;
using DejaVid.Core.Export;
using DejaVid.Core.Models;
using DejaVid.Core.Scanning;
using DejaVid.Core.Storage;

namespace DejaVid.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly DejaVidScanner _scanner = new();
    private CancellationTokenSource? _scanCts;
    private PauseController? _pauseController;
    private readonly List<DuplicateGroup> _allGroups = new();

    public string AppDataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DejaVid");

    public string CacheDbPath => Path.Combine(AppDataDir, "dejavid_cache.db");
    public string ThumbnailCacheDir => Path.Combine(AppDataDir, "thumbs");
    public string SettingsPath => Path.Combine(AppDataDir, "settings.json");

    // --- Setup properties ---
    public ObservableCollection<string> Folders { get; } = new();

    [ObservableProperty] private bool includeSubfolders = true;
    [ObservableProperty] private bool enableExactMatch = true;
    [ObservableProperty] private bool enableVisualMatch = true;
    [ObservableProperty] private bool enableMirroredCheck = false;
    [ObservableProperty] private bool enableWatermarkTolerant = false;
    [ObservableProperty] private bool enableTrimmedClipMatch = false;
    [ObservableProperty] private bool enableAudioFingerprint = false;

    [ObservableProperty] private double similarityThresholdPercent = 92;
    [ObservableProperty] private int selectedTimeRangeIndex = 0; // 0=Full, 1=StartAfter, 2=CustomRange
    [ObservableProperty] private string startTimeText = "01:00";
    [ObservableProperty] private string endTimeText = "03:00";
    [ObservableProperty] private int selectedShortBehaviorIndex = 0; // 0=FallbackToFull, 1=Skip
    [ObservableProperty] private int selectedDecodeModeIndex = 0; // 0=Auto, 1=CpuOnly, 2=GpuPreferred
    [ObservableProperty] private int selectedKeepPriorityIndex = 0;

    // --- Scanning properties ---
    public ObservableCollection<string> ActivityLog { get; } = new();
    [ObservableProperty] private bool isScanning;
    [ObservableProperty] private bool isPaused;
    [ObservableProperty] private double scanProgressPercent;
    [ObservableProperty] private string scanStageLabel = "Idle";
    [ObservableProperty] private string currentFile = string.Empty;
    [ObservableProperty] private int indexedCount;
    [ObservableProperty] private int cacheHitsCount;
    [ObservableProperty] private int groupsFoundCount;
    [ObservableProperty] private string recoverableSpaceLabel = "0 MB";
    [ObservableProperty] private string etaLabel = string.Empty;

    // --- Results properties ---
    public ObservableCollection<DuplicateGroup> FilteredGroups { get; } = new();
    [ObservableProperty] private string activeFilterTag = "all";
    [ObservableProperty] private string selectedSummaryLabel = "0 files • 0 MB selected";
    [ObservableProperty] private ScanResult? lastResult;
    [ObservableProperty] private string statusBanner = string.Empty;

    // --- Settings & Remembered Window State properties ---
    [ObservableProperty] private string customFfmpegFullPath = string.Empty;
    [ObservableProperty] private string customFpcalcPath = string.Empty;
    [ObservableProperty] private string lastQuarantineFolder = string.Empty;
    [ObservableProperty] private string lastBrowseFolder = string.Empty;
    [ObservableProperty] private string ffmpegLiteStatus = "Checking...";
    [ObservableProperty] private string ffmpegFullStatus = "Not installed";
    [ObservableProperty] private string fpcalcStatus = "Not installed (optional for Audio Fingerprint)";
    [ObservableProperty] private bool isDownloadingFfmpeg;
    [ObservableProperty] private double ffmpegDownloadProgress;
    [ObservableProperty] private string cacheStatsLabel = "0 videos cached";
    [ObservableProperty] private string thumbnailCacheStatsLabel = "0 thumbnails • 0 MB";

    // --- Advanced Power-User Settings ---
    [ObservableProperty] private double maxConcurrencySetting = 0; // 0 = Auto
    [ObservableProperty] private bool useLowProcessPriority = true;
    [ObservableProperty] private double durationToleranceSeconds = 2.5;
    [ObservableProperty] private double keyframeCount = 5;
    [ObservableProperty] private double trimmedSampleIntervalSeconds = 2.5;
    [ObservableProperty] private double trimmedMaxFrames = 32;
    [ObservableProperty] private double minDurationSeconds = 0;
    [ObservableProperty] private double minFileSizeMb = 0;
    [ObservableProperty] private string excludedFolderNamesText = "_quarantine, $RECYCLE.BIN, System Volume Information";
    [ObservableProperty] private string includedExtensionsText = string.Empty;
    [ObservableProperty] private bool generateThumbnails = true;

    [ObservableProperty] private int windowWidth = 1180;
    [ObservableProperty] private int windowHeight = 780;
    [ObservableProperty] private int? windowX;
    [ObservableProperty] private int? windowY;
    [ObservableProperty] private bool isWindowMaximized = false;
    [ObservableProperty] private bool isNavPaneOpen = true;

    public bool IsStartTimeVisible => SelectedTimeRangeIndex >= 1;
    public bool IsEndTimeVisible => SelectedTimeRangeIndex == 2;
    public bool IsShortBehaviorVisible => SelectedTimeRangeIndex >= 1;

    public string WorkerThreadsLabel => (int)Math.Round(MaxConcurrencySetting) <= 0
        ? $"Auto ({Math.Max(1, Environment.ProcessorCount / 2)} threads)"
        : $"{(int)Math.Round(MaxConcurrencySetting)} thread{((int)Math.Round(MaxConcurrencySetting) == 1 ? "" : "s")}" +
          ((int)Math.Round(MaxConcurrencySetting) <= 2 ? " (HDD-friendly)" : "");

    public string DurationToleranceLabel => $"±{DurationToleranceSeconds:0.0} sec";
    public string KeyframeCountLabel => $"{(int)Math.Round(KeyframeCount)} frames / video";
    public string TrimmedIntervalLabel => $"Every {TrimmedSampleIntervalSeconds:0.0} sec";
    public string TrimmedMaxFramesLabel => $"Max {(int)Math.Round(TrimmedMaxFrames)} frames";
    public string MinDurationLabel => MinDurationSeconds <= 0 ? "Off (scan all durations)" : $"Skip < {(int)Math.Round(MinDurationSeconds)} sec";
    public string MinFileSizeLabel => MinFileSizeMb <= 0 ? "Off (scan all sizes)" : $"Skip < {(int)Math.Round(MinFileSizeMb)} MB";

    private bool _isLoadingSettings;
    private static readonly HashSet<string> PersistedPropertyNames = new(StringComparer.Ordinal)
    {
        nameof(IncludeSubfolders),
        nameof(EnableExactMatch),
        nameof(EnableVisualMatch),
        nameof(EnableMirroredCheck),
        nameof(EnableWatermarkTolerant),
        nameof(EnableTrimmedClipMatch),
        nameof(EnableAudioFingerprint),
        nameof(SimilarityThresholdPercent),
        nameof(SelectedTimeRangeIndex),
        nameof(StartTimeText),
        nameof(EndTimeText),
        nameof(SelectedShortBehaviorIndex),
        nameof(SelectedDecodeModeIndex),
        nameof(SelectedKeepPriorityIndex),
        nameof(CustomFfmpegFullPath),
        nameof(CustomFpcalcPath),
        nameof(LastQuarantineFolder),
        nameof(LastBrowseFolder),
        nameof(MaxConcurrencySetting),
        nameof(UseLowProcessPriority),
        nameof(DurationToleranceSeconds),
        nameof(KeyframeCount),
        nameof(TrimmedSampleIntervalSeconds),
        nameof(TrimmedMaxFrames),
        nameof(MinDurationSeconds),
        nameof(MinFileSizeMb),
        nameof(ExcludedFolderNamesText),
        nameof(IncludedExtensionsText),
        nameof(GenerateThumbnails),
        nameof(IsNavPaneOpen),
        nameof(ActiveFilterTag)
    };

    public MainViewModel()
    {
        PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(SelectedTimeRangeIndex):
                    OnPropertyChanged(nameof(IsStartTimeVisible));
                    OnPropertyChanged(nameof(IsEndTimeVisible));
                    OnPropertyChanged(nameof(IsShortBehaviorVisible));
                    break;
                case nameof(MaxConcurrencySetting):
                    OnPropertyChanged(nameof(WorkerThreadsLabel));
                    break;
                case nameof(DurationToleranceSeconds):
                    OnPropertyChanged(nameof(DurationToleranceLabel));
                    break;
                case nameof(KeyframeCount):
                    OnPropertyChanged(nameof(KeyframeCountLabel));
                    break;
                case nameof(TrimmedSampleIntervalSeconds):
                    OnPropertyChanged(nameof(TrimmedIntervalLabel));
                    break;
                case nameof(TrimmedMaxFrames):
                    OnPropertyChanged(nameof(TrimmedMaxFramesLabel));
                    break;
                case nameof(MinDurationSeconds):
                    OnPropertyChanged(nameof(MinDurationLabel));
                    break;
                case nameof(MinFileSizeMb):
                    OnPropertyChanged(nameof(MinFileSizeLabel));
                    break;
            }

            if (!_isLoadingSettings && e.PropertyName is not null && PersistedPropertyNames.Contains(e.PropertyName))
            {
                _ = SaveSettingsAsync();
            }
        };

        RefreshToolStatus();
    }

    public void LoadSettingsSync()
    {
        var saved = SettingsStore.LoadSync(SettingsPath);
        ApplyLoadedSettings(saved);
    }

    public async Task LoadSettingsAsync()
    {
        var saved = await SettingsStore.LoadAsync(SettingsPath);
        ApplyLoadedSettings(saved);
        await RefreshCacheStatsAsync();
    }

    private void ApplyLoadedSettings(AppSettings saved)
    {
        _isLoadingSettings = true;
        try
        {
            Folders.Clear();
            foreach (var f in saved.Folders.Where(Directory.Exists))
            {
                Folders.Add(f);
            }

            IncludeSubfolders = saved.IncludeSubfolders;
            EnableExactMatch = saved.EnableExactMatch;
            EnableVisualMatch = saved.EnableVisualMatch;
            EnableMirroredCheck = saved.EnableMirroredCheck;
            EnableWatermarkTolerant = saved.EnableWatermarkTolerant;
            EnableTrimmedClipMatch = saved.EnableTrimmedClipMatch;
            EnableAudioFingerprint = saved.EnableAudioFingerprint;
            SimilarityThresholdPercent = Math.Clamp(saved.SimilarityThresholdPercent, 85, 99);
            SelectedTimeRangeIndex = (int)saved.TimeRangeMode;
            StartTimeText = saved.StartTimeText;
            EndTimeText = saved.EndTimeText;
            SelectedShortBehaviorIndex = (int)saved.ShortVideoBehavior;
            SelectedDecodeModeIndex = (int)saved.DecodeMode;
            SelectedKeepPriorityIndex = (int)saved.KeepPriority;
            CustomFfmpegFullPath = saved.CustomFfmpegFullPath;
            CustomFpcalcPath = saved.CustomFpcalcPath;
            LastQuarantineFolder = saved.LastQuarantineFolder;
            LastBrowseFolder = saved.LastBrowseFolder;

            MaxConcurrencySetting = saved.MaxConcurrency;
            UseLowProcessPriority = saved.UseLowProcessPriority;
            DurationToleranceSeconds = saved.DurationToleranceSeconds;
            KeyframeCount = saved.KeyframeCount;
            TrimmedSampleIntervalSeconds = saved.TrimmedSampleIntervalSeconds;
            TrimmedMaxFrames = saved.TrimmedMaxFrames;
            MinDurationSeconds = saved.MinDurationSeconds;
            MinFileSizeMb = saved.MinFileSizeMb;
            ExcludedFolderNamesText = saved.ExcludedFolderNamesText;
            IncludedExtensionsText = saved.IncludedExtensionsText;
            GenerateThumbnails = saved.GenerateThumbnails;

            WindowWidth = saved.WindowWidth;
            WindowHeight = saved.WindowHeight;
            WindowX = saved.WindowX;
            WindowY = saved.WindowY;
            IsWindowMaximized = saved.IsWindowMaximized;
            IsNavPaneOpen = saved.IsNavPaneOpen;
            ActiveFilterTag = string.IsNullOrWhiteSpace(saved.LastActiveFilterTag) ? "all" : saved.LastActiveFilterTag;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        OnPropertyChanged(nameof(IsStartTimeVisible));
        OnPropertyChanged(nameof(IsEndTimeVisible));
        OnPropertyChanged(nameof(IsShortBehaviorVisible));
        OnPropertyChanged(nameof(WorkerThreadsLabel));
        OnPropertyChanged(nameof(DurationToleranceLabel));
        OnPropertyChanged(nameof(KeyframeCountLabel));
        OnPropertyChanged(nameof(TrimmedIntervalLabel));
        OnPropertyChanged(nameof(TrimmedMaxFramesLabel));
        OnPropertyChanged(nameof(MinDurationLabel));
        OnPropertyChanged(nameof(MinFileSizeLabel));
        RefreshToolStatus();
    }

    public void ResetAdvancedDefaults()
    {
        var defaults = new AppSettings();
        _isLoadingSettings = true;
        try
        {
            MaxConcurrencySetting = defaults.MaxConcurrency;
            UseLowProcessPriority = defaults.UseLowProcessPriority;
            DurationToleranceSeconds = defaults.DurationToleranceSeconds;
            KeyframeCount = defaults.KeyframeCount;
            TrimmedSampleIntervalSeconds = defaults.TrimmedSampleIntervalSeconds;
            TrimmedMaxFrames = defaults.TrimmedMaxFrames;
            MinDurationSeconds = defaults.MinDurationSeconds;
            MinFileSizeMb = defaults.MinFileSizeMb;
            ExcludedFolderNamesText = defaults.ExcludedFolderNamesText;
            IncludedExtensionsText = defaults.IncludedExtensionsText;
            GenerateThumbnails = defaults.GenerateThumbnails;
        }
        finally
        {
            _isLoadingSettings = false;
        }

        OnPropertyChanged(nameof(WorkerThreadsLabel));
        OnPropertyChanged(nameof(DurationToleranceLabel));
        OnPropertyChanged(nameof(KeyframeCountLabel));
        OnPropertyChanged(nameof(TrimmedIntervalLabel));
        OnPropertyChanged(nameof(TrimmedMaxFramesLabel));
        OnPropertyChanged(nameof(MinDurationLabel));
        OnPropertyChanged(nameof(MinFileSizeLabel));
        _ = SaveSettingsAsync();
        StatusBanner = "Advanced settings reset to defaults.";
    }

    private AppSettings BuildSettingsSnapshot() => new()
    {
        Folders = Folders.ToList(),
        IncludeSubfolders = IncludeSubfolders,
        EnableExactMatch = EnableExactMatch,
        EnableVisualMatch = EnableVisualMatch,
        EnableMirroredCheck = EnableMirroredCheck,
        EnableWatermarkTolerant = EnableWatermarkTolerant,
        EnableTrimmedClipMatch = EnableTrimmedClipMatch,
        EnableAudioFingerprint = EnableAudioFingerprint,
        SimilarityThresholdPercent = SimilarityThresholdPercent,
        TimeRangeMode = (TimeRangeMode)Math.Clamp(SelectedTimeRangeIndex, 0, 2),
        StartTimeText = StartTimeText,
        EndTimeText = EndTimeText,
        ShortVideoBehavior = (ShortVideoBehavior)Math.Clamp(SelectedShortBehaviorIndex, 0, 1),
        DecodeMode = (DecodeMode)Math.Clamp(SelectedDecodeModeIndex, 0, 2),
        KeepPriority = (KeepPriority)Math.Clamp(SelectedKeepPriorityIndex, 0, 3),
        CustomFfmpegFullPath = CustomFfmpegFullPath,
        CustomFpcalcPath = CustomFpcalcPath,
        LastQuarantineFolder = LastQuarantineFolder,
        LastBrowseFolder = LastBrowseFolder,
        MaxConcurrency = (int)Math.Round(MaxConcurrencySetting),
        UseLowProcessPriority = UseLowProcessPriority,
        DurationToleranceSeconds = Math.Round(DurationToleranceSeconds, 1),
        KeyframeCount = (int)Math.Round(KeyframeCount),
        TrimmedSampleIntervalSeconds = Math.Round(TrimmedSampleIntervalSeconds, 1),
        TrimmedMaxFrames = (int)Math.Round(TrimmedMaxFrames),
        MinDurationSeconds = Math.Round(MinDurationSeconds, 0),
        MinFileSizeMb = Math.Round(MinFileSizeMb, 0),
        ExcludedFolderNamesText = ExcludedFolderNamesText,
        IncludedExtensionsText = IncludedExtensionsText,
        GenerateThumbnails = GenerateThumbnails,
        WindowWidth = WindowWidth,
        WindowHeight = WindowHeight,
        WindowX = WindowX,
        WindowY = WindowY,
        IsWindowMaximized = IsWindowMaximized,
        IsNavPaneOpen = IsNavPaneOpen,
        LastActiveFilterTag = ActiveFilterTag
    };

    public Task SaveSettingsAsync() => SettingsStore.SaveAsync(BuildSettingsSnapshot(), SettingsPath);

    public void SaveSettingsSync() => SettingsStore.SaveSync(BuildSettingsSnapshot(), SettingsPath);

    public void AddFolder(string folderPath) => AddFolders([folderPath]);

    public void AddFolders(IEnumerable<string> folderPaths)
    {
        var added = false;
        foreach (var folderPath in folderPaths)
        {
            if (string.IsNullOrWhiteSpace(folderPath) || !Directory.Exists(folderPath)) continue;
            if (!Folders.Any(f => string.Equals(f, folderPath, StringComparison.OrdinalIgnoreCase)))
            {
                Folders.Add(folderPath);
                added = true;
            }
        }

        if (added)
        {
            _ = SaveSettingsAsync();
        }
    }

    public void RemoveFolder(string folderPath)
    {
        var match = Folders.FirstOrDefault(f => string.Equals(f, folderPath, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            Folders.Remove(match);
            _ = SaveSettingsAsync();
        }
    }

    public void RefreshToolStatus()
    {
        var tools = _scanner.InspectTools(new ScanOptions
        {
            CustomFfmpegFullPath = string.IsNullOrWhiteSpace(CustomFfmpegFullPath) ? null : CustomFfmpegFullPath,
            CustomFpcalcPath = string.IsNullOrWhiteSpace(CustomFpcalcPath) ? null : CustomFpcalcPath
        });

        FfmpegLiteStatus = !string.IsNullOrWhiteSpace(tools.FfmpegLitePath)
            ? $"Active ({Path.GetFileName(tools.FfmpegLitePath)})"
            : "Not found — place ffmpeg.exe in Tools\\ffmpeg-lite";

        FfmpegFullStatus = !string.IsNullOrWhiteSpace(tools.FfmpegFullPath)
            ? $"Installed ({tools.FfmpegFullPath})"
            : "Not installed (optional fallback for rare extensions)";

        FpcalcStatus = !string.IsNullOrWhiteSpace(tools.FpcalcPath)
            ? $"Installed ({tools.FpcalcPath})"
            : "Not installed (optional — required only for Audio Fingerprint mode)";
    }

    public async Task RefreshCacheStatsAsync()
    {
        if (!File.Exists(CacheDbPath))
        {
            CacheStatsLabel = "0 videos cached • 0 MB";
        }
        else
        {
            await using var cache = new FingerprintCache(CacheDbPath);
            var stats = await cache.GetStatsAsync();
            CacheStatsLabel = $"{stats.VideoCount:N0} videos cached • {stats.DatabaseBytes / (1024.0 * 1024.0):0.0} MB";
        }

        RefreshThumbnailCacheStats();
    }

    public void RefreshThumbnailCacheStats()
    {
        if (!Directory.Exists(ThumbnailCacheDir))
        {
            ThumbnailCacheStatsLabel = "0 thumbnails • 0 MB";
            return;
        }

        try
        {
            var files = Directory.GetFiles(ThumbnailCacheDir, "*.jpg");
            long totalBytes = files.Sum(f => new FileInfo(f).Length);
            ThumbnailCacheStatsLabel = $"{files.Length:N0} thumbnail strip{(files.Length == 1 ? "" : "s")} • {totalBytes / (1024.0 * 1024.0):0.0} MB";
        }
        catch
        {
            ThumbnailCacheStatsLabel = "Thumbnail cache unavailable";
        }
    }

    [RelayCommand]
    private async Task ClearCacheAsync()
    {
        if (File.Exists(CacheDbPath))
        {
            await using var cache = new FingerprintCache(CacheDbPath);
            await cache.ClearAsync();
        }
        await RefreshCacheStatsAsync();
        StatusBanner = "Fingerprint cache cleared.";
    }

    [RelayCommand]
    private void ClearThumbnailCache()
    {
        if (Directory.Exists(ThumbnailCacheDir))
        {
            foreach (var file in Directory.GetFiles(ThumbnailCacheDir, "*.jpg"))
            {
                try { File.Delete(file); } catch { }
            }
        }
        RefreshThumbnailCacheStats();
        StatusBanner = "Thumbnail preview cache cleared.";
    }

    [RelayCommand]
    private async Task DownloadFfmpegFullAsync()
    {
        if (IsDownloadingFfmpeg) return;
        IsDownloadingFfmpeg = true;
        FfmpegDownloadProgress = 0;
        FfmpegFullStatus = "Downloading ffmpeg-full...";

        try
        {
            var destDir = Path.Combine(AppDataDir, "Tools", "ffmpeg-full");
            var downloader = new FfmpegDownloader();
            var progress = new Progress<double>(pct =>
            {
                FfmpegDownloadProgress = pct;
                FfmpegFullStatus = pct < 95
                    ? $"Downloading ffmpeg-full... {pct:0}%"
                    : "Extracting ffmpeg.exe...";
            });

            var installedPath = await downloader.DownloadAndExtractAsync(destDir, progressPercent: progress);
            CustomFfmpegFullPath = installedPath;
            RefreshToolStatus();
            await SaveSettingsAsync();
            StatusBanner = "Installed optional ffmpeg-full fallback.";
        }
        catch (Exception ex)
        {
            FfmpegFullStatus = $"Download failed: {ex.Message}";
        }
        finally
        {
            IsDownloadingFfmpeg = false;
        }
    }

    [RelayCommand]
    private async Task StartScanAsync()
    {
        if (IsScanning || Folders.Count == 0)
        {
            StatusBanner = Folders.Count == 0 ? "Add at least one folder to scan." : StatusBanner;
            return;
        }

        await SaveSettingsAsync();

        _scanCts?.Dispose();
        _scanCts = new CancellationTokenSource();
        _pauseController = new PauseController();

        IsScanning = true;
        IsPaused = false;
        ScanProgressPercent = 0;
        _allGroups.Clear();
        FilteredGroups.Clear();
        ActivityLog.Clear();
        App.MainWindowInstance?.NavigateTo("scan");
        App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Indeterminate, 0, "Discovering videos");

        var options = BuildScanOptions();
        var progress = new Progress<ScanProgress>(p =>
        {
            ScanStageLabel = p.Stage switch
            {
                ScanStage.DiscoveringFiles => "Stage 1 of 3 • Discovering videos",
                ScanStage.ExactHashing => "Stage 1 of 3 • Checking exact byte matches",
                ScanStage.ExtractingFingerprints => $"Stage 2 of 3 • Extracting keyframes ({p.StatusNote})",
                ScanStage.Matching => "Stage 3 of 3 • Matching duplicates",
                ScanStage.Completed => "Completed",
                _ => p.Stage.ToString()
            };
            CurrentFile = p.CurrentFile;
            ScanProgressPercent = p.Percent;
            IndexedCount = p.ProcessedCount;
            CacheHitsCount = p.CacheHits;
            GroupsFoundCount = p.GroupsFound;
            RecoverableSpaceLabel = FormatSize(p.RecoverableBytes);
            EtaLabel = p.EstimatedRemaining is { } eta
                ? $"Estimated time remaining: ~{Math.Max(1, (int)eta.TotalSeconds)}s"
                : string.Empty;

            if (p.Stage == ScanStage.Completed)
            {
                App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Idle, 100);
            }
            else if (IsPaused)
            {
                App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Paused, p.Percent, $"{p.ProcessedCount}/{p.TotalCount}");
            }
            else if (p.Stage is ScanStage.DiscoveringFiles or ScanStage.Matching || p.TotalCount <= 0)
            {
                var detail = p.Stage == ScanStage.Matching ? "Matching duplicates" : "Discovering videos";
                App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Indeterminate, p.Percent, detail);
            }
            else
            {
                App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Running, p.Percent, $"{p.ProcessedCount}/{p.TotalCount} videos");
            }

            if (p.LogEntry is { } entry)
            {
                ActivityLog.Insert(0, entry.Formatted);
                while (ActivityLog.Count > 100)
                {
                    ActivityLog.RemoveAt(ActivityLog.Count - 1);
                }
            }
        });

        try
        {
            var result = await _scanner.ScanAsync(options, progress, _pauseController, _scanCts.Token);
            LastResult = result;
            _allGroups.Clear();
            _allGroups.AddRange(result.Groups);
            foreach (var g in _allGroups)
            {
                foreach (var item in g.Items)
                {
                    item.PropertyChanged += (_, _) => UpdateSelectionSummary();
                }
            }

            ApplyFilter(ActiveFilterTag);
            UpdateSelectionSummary();

            GroupsFoundCount = result.Groups.Count;
            RecoverableSpaceLabel = FormatSize(result.TotalRecoverableBytes);
            StatusBanner = $"Scan finished in {result.Elapsed.TotalSeconds:0.0}s — found {result.Groups.Count} group(s).";
            await RefreshCacheStatsAsync();
            App.MainWindowInstance?.NavigateTo("results");
        }
        catch (OperationCanceledException)
        {
            StatusBanner = "Scan canceled.";
            ScanStageLabel = "Canceled";
        }
        finally
        {
            IsScanning = false;
            IsPaused = false;
            App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Idle, 0);
        }
    }

    public void ApplyFilter(string tag)
    {
        ActiveFilterTag = tag;
        FilteredGroups.Clear();

        IEnumerable<DuplicateGroup> query = tag switch
        {
            "exact" => _allGroups.Where(g => g.MatchKind == MatchKind.Exact),
            "visual" => _allGroups.Where(g => g.MatchKind == MatchKind.Visual),
            "mirrored" => _allGroups.Where(g => g.MatchKind == MatchKind.VisualMirrored),
            "trimmed" => _allGroups.Where(g => g.MatchKind == MatchKind.Trimmed),
            "audio" => _allGroups.Where(g => g.MatchKind == MatchKind.Audio),
            _ => _allGroups
        };

        foreach (var g in query)
        {
            FilteredGroups.Add(g);
        }
    }

    public (int FileCount, long TotalBytes) GetSelectedRemovalStats()
    {
        var count = 0;
        long bytes = 0;
        foreach (var g in _allGroups)
        {
            foreach (var item in g.Items)
            {
                if (item.IsSelectedForRemoval)
                {
                    count++;
                    bytes += item.Video.FileSize;
                }
            }
        }
        return (count, bytes);
    }

    public void UpdateSelectionSummary()
    {
        var (count, bytes) = GetSelectedRemovalStats();
        SelectedSummaryLabel = $"{count} file{(count == 1 ? "" : "s")} • {FormatSize(bytes)} selected";
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (!IsScanning || _pauseController is null) return;
        if (_pauseController.IsPaused)
        {
            _pauseController.Resume();
            IsPaused = false;
            App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Running, ScanProgressPercent, $"{IndexedCount} indexed");
        }
        else
        {
            _pauseController.Pause();
            IsPaused = true;
            App.MainWindowInstance?.UpdateScanIndicator(TrayScanVisualState.Paused, ScanProgressPercent, "Paused");
        }
    }

    [RelayCommand]
    private void CancelScan() => _scanCts?.Cancel();

    [RelayCommand]
    private void AutoSelectLowerQuality()
    {
        foreach (var g in _allGroups)
        {
            foreach (var item in g.Items)
            {
                item.IsSelectedForRemoval = !item.IsRecommendedKeep;
            }
        }
        UpdateSelectionSummary();
        StatusBanner = "Selected all non-recommended lower-quality copies for safe removal.";
    }

    public int ExecuteRecycleBinRemoval()
    {
        var removed = 0;
        foreach (var group in _allGroups.ToList())
        {
            foreach (var item in group.Items.Where(i => i.IsSelectedForRemoval).ToList())
            {
                if (WindowsShellService.MoveToRecycleBin(item.Video.Path))
                {
                    group.Items.Remove(item);
                    removed++;
                }
            }
            if (group.Items.Count < 2)
            {
                _allGroups.Remove(group);
            }
        }

        ApplyFilter(ActiveFilterTag);
        UpdateSelectionSummary();
        StatusBanner = $"Moved {removed} file(s) to the Windows Recycle Bin.";
        return removed;
    }

    public int ExecuteQuarantineMove(string quarantineFolder)
    {
        var moved = 0;
        LastQuarantineFolder = quarantineFolder;
        _ = SaveSettingsAsync();

        foreach (var group in _allGroups.ToList())
        {
            foreach (var item in group.Items.Where(i => i.IsSelectedForRemoval).ToList())
            {
                if (File.Exists(item.Video.Path))
                {
                    WindowsShellService.MoveToQuarantine(item.Video.Path, quarantineFolder);
                    group.Items.Remove(item);
                    moved++;
                }
            }
            if (group.Items.Count < 2)
            {
                _allGroups.Remove(group);
            }
        }

        ApplyFilter(ActiveFilterTag);
        UpdateSelectionSummary();
        StatusBanner = $"Moved {moved} file(s) to quarantine folder: {quarantineFolder}";
        return moved;
    }

    public async Task ExportReportAsync(string outputPath, bool asCsv)
    {
        if (LastResult is null) return;
        if (asCsv)
        {
            await ReportExporter.ExportCsvAsync(LastResult, outputPath);
        }
        else
        {
            await ReportExporter.ExportJsonAsync(LastResult, outputPath);
        }
        StatusBanner = $"Exported report to {outputPath}";
    }

    private ScanOptions BuildScanOptions()
    {
        var shortBehavior = SelectedShortBehaviorIndex == 1
            ? ShortVideoBehavior.Skip
            : ShortVideoBehavior.FallbackToFull;

        var timeRange = SelectedTimeRangeIndex switch
        {
            1 => ScanTimeRange.StartAfter(ParseMinuteSecond(StartTimeText, TimeSpan.FromMinutes(1)), shortBehavior),
            2 => BuildCustomRange(shortBehavior),
            _ => ScanTimeRange.Full
        };

        var concurrency = (int)Math.Round(MaxConcurrencySetting);
        var resolvedConcurrency = concurrency > 0
            ? Math.Clamp(concurrency, 1, 16)
            : Math.Max(1, Environment.ProcessorCount / 2);

        return new ScanOptions
        {
            Folders = Folders.ToArray(),
            IncludeSubfolders = IncludeSubfolders,
            EnableExactMatch = EnableExactMatch,
            EnableVisualMatch = EnableVisualMatch,
            EnableMirroredCheck = EnableMirroredCheck,
            EnableWatermarkTolerant = EnableWatermarkTolerant,
            EnableTrimmedClipMatch = EnableTrimmedClipMatch,
            EnableAudioFingerprint = EnableAudioFingerprint,
            SimilarityThreshold = Math.Clamp(SimilarityThresholdPercent / 100.0, 0.85, 0.99),
            DurationToleranceSeconds = Math.Clamp(DurationToleranceSeconds, 0.5, 15.0),
            KeyframeCount = Math.Clamp((int)Math.Round(KeyframeCount), 3, 15),
            TrimmedSampleIntervalSeconds = Math.Clamp(TrimmedSampleIntervalSeconds, 0.5, 10.0),
            TrimmedMaxFrames = Math.Clamp((int)Math.Round(TrimmedMaxFrames), 8, 120),
            TimeRange = timeRange,
            DecodeMode = (DecodeMode)Math.Clamp(SelectedDecodeModeIndex, 0, 2),
            KeepPriority = (KeepPriority)Math.Clamp(SelectedKeepPriorityIndex, 0, 3),
            MaxConcurrency = resolvedConcurrency,
            UseLowProcessPriority = UseLowProcessPriority,
            MinDurationSeconds = Math.Max(0, MinDurationSeconds),
            MinFileSizeBytes = (long)(Math.Max(0, MinFileSizeMb) * 1024 * 1024),
            ExcludedFolderNames = ParseCommaList(ExcludedFolderNamesText),
            IncludedExtensions = ParseCommaList(IncludedExtensionsText),
            GenerateThumbnails = GenerateThumbnails,
            CacheDatabasePath = CacheDbPath,
            ThumbnailCacheDirectory = ThumbnailCacheDir,
            CustomFfmpegFullPath = string.IsNullOrWhiteSpace(CustomFfmpegFullPath) ? null : CustomFfmpegFullPath,
            CustomFpcalcPath = string.IsNullOrWhiteSpace(CustomFpcalcPath) ? null : CustomFpcalcPath
        };
    }

    private static string[] ParseCommaList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return Array.Empty<string>();
        return raw.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private ScanTimeRange BuildCustomRange(ShortVideoBehavior shortBehavior)
    {
        var start = ParseMinuteSecond(StartTimeText, TimeSpan.FromMinutes(1));
        var end = ParseMinuteSecond(EndTimeText, start + TimeSpan.FromMinutes(1));
        if (end <= start)
        {
            end = start + TimeSpan.FromSeconds(30);
        }
        return ScanTimeRange.Custom(start, end, shortBehavior);
    }

    private static TimeSpan ParseMinuteSecond(string? text, TimeSpan fallback)
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        if (TimeSpan.TryParseExact(text.Trim(), new[] { @"mm\:ss", @"m\:ss", @"hh\:mm\:ss", @"h\:mm\:ss" }, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds)
            ? TimeSpan.FromSeconds(Math.Max(0, seconds))
            : fallback;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1024L * 1024 * 1024) return $"{bytes / (1024.0 * 1024 * 1024):0.00} GB";
        return $"{bytes / (1024.0 * 1024):0.0} MB";
    }
}
