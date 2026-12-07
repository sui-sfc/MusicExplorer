using System.Collections.ObjectModel;
using System.Windows.Input;
using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.Converters;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

public sealed class QualityDupRowViewModel : ViewModelBase
{
    private bool _isSelected;
    public QualityDuplicateItem Item { get; }
    public string GroupTitle { get; }
    public string Artist { get; }
    public string Album { get; }
    public bool IsAlternateGroup { get; }

    public QualityDupRowViewModel(QualityDuplicateGroup group, QualityDuplicateItem item, bool isAlternateGroup = false)
    {
        GroupTitle = group.GroupTitle;
        Artist = group.Artist;
        Album = item.Track.Album;
        IsAlternateGroup = isAlternateGroup;
        Item = item;
        _isSelected = item.RecommendedPrune;
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string FormatSpec => $"{Item.Track.Format} ({Item.Track.Spec})";
    public string QualityBadge => AudioFormats.QualityDisplayName(Item.Track.QualityTier);
    public string FileSizeText => FileSizeConverter.Format(Item.Track.Asset.FileSize);
    public string ActionReason => Item.ActionReason;
    public bool IsRecommendedPrune => Item.RecommendedPrune;
    public bool IsHighestQuality => Item.IsHighestQuality;
    public string CurrentPath => Item.Track.CurrentPath;
    public string StatusColor => Item.IsHighestQuality ? "#15803D" : Item.RecommendedPrune ? "#DC2626" : "#0284C7";
}

public sealed class IntegrityRowViewModel
{
    public AlbumIntegrityIssue Issue { get; }
    public IntegrityRowViewModel(AlbumIntegrityIssue issue) => Issue = issue;

    public string AlbumName => Issue.AlbumName;
    public int TrackCount => Issue.TrackCount;
    public string ProblemSummary => Issue.ProblemSummary;
    public string AlbumDirectory => Issue.AlbumDirectory;
    public string CategoryBadge =>
        Issue.HasMissingTracks ? "欠番あり"
        : Issue.HasBrokenCue ? "CUE切れ"
        : "ジャケ問題";
    public string CategoryColor =>
        Issue.HasMissingTracks ? "#DC2626"
        : Issue.HasBrokenCue ? "#EA580C"
        : "#D97706";
}

public sealed class SeriesGroupingRowViewModel : ViewModelBase
{
    private bool _isSelected;
    private string _targetSeries;

    public SeriesGroupingSuggestion Suggestion { get; }

    public SeriesGroupingRowViewModel(SeriesGroupingSuggestion suggestion)
    {
        Suggestion = suggestion;
        _targetSeries = suggestion.SuggestedSeries;
        _isSelected = suggestion.CurrentGrouping == "(未設定)" && !string.IsNullOrWhiteSpace(suggestion.SuggestedSeries);
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string TargetSeries { get => _targetSeries; set => SetField(ref _targetSeries, value); }
    public string AlbumName => Suggestion.AlbumName;
    public int TrackCount => Suggestion.TrackCount;
    public string CurrentGrouping => Suggestion.CurrentGrouping;
}

public sealed class MojibakeRowViewModel : ViewModelBase
{
    private bool _isSelected = true;
    public MojibakeCandidate Candidate { get; }

    public MojibakeRowViewModel(MojibakeCandidate candidate) => Candidate = candidate;

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string FileName => Candidate.Track.FileName;
    public string DiffSummary => Candidate.DiffSummary;
    public string CurrentPath => Candidate.Track.CurrentPath;
}

public sealed class ReplayGainRowViewModel : ViewModelBase
{
    private bool _isSelected;
    public LibraryTrack Track { get; }

    public ReplayGainRowViewModel(LibraryTrack track)
    {
        Track = track;
        _isSelected = string.IsNullOrWhiteSpace(track.Asset.Metadata?.ReplayGainTrackGain);
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Album => Track.Album;
    public string Format => Track.Format;
    public string TrackGain => Track.Asset.Metadata?.ReplayGainTrackGain ?? "(未計算)";
    public string AlbumGain => Track.Asset.Metadata?.ReplayGainAlbumGain ?? "(未計算)";
}

/// <summary>
/// 「健康診断・音質」タブの ViewModel。
/// 1) 音質違い重複（足切り整理：ロッシーのみ足切りで CD &amp; ハイレゾ両方残す等）
/// 2) アルバム完全性チェック（トラック欠番・低解像度/プログレッシブジャケ・CUE 参照切れ）
/// 3) 作品名・シリーズ (Grouping) 一括整理
/// 4) 文字化けタグ (Shift-JIS / UTF-8) 一括修復
/// 5) ReplayGain (EBU R128) 一括解析＆タグ書き込み
/// </summary>
public sealed class LibraryHealthViewModel : ViewModelBase
{
    private readonly LibraryService _libraryService;
    private readonly LibraryHealthService _healthService;
    private readonly MetadataEnrichmentService _enrichmentService;
    private readonly IMetadataExtractor _metadataExtractor;
    private readonly ReplayGainAnalyzer _replayGainAnalyzer;
    private readonly Func<string> _getTrashDirectory;
    private readonly Func<Task> _reloadLibraryCallback;
    private readonly Action<IReadOnlyList<LogEntry>> _appendLogs;
    private readonly Action<string?, double, double, bool>? _reportActivity;
    private readonly Func<bool>? _canStartExclusive;
    private readonly Action? _notifyTagHistoryChanged;
    private readonly UserPreferences? _preferences;

    private IReadOnlyList<LibraryTrack> _allTracks = [];
    private Dictionary<string, LibraryTrack> _trackByPath = new(PathUtil.Comparer);
    private CancellationTokenSource? _cts;
    private bool _loaded;
    private int _busyCount;
    private string _statusText = "タブを開くとライブラリ全体の健康診断（音質違い重複・完全性・文字化け・ReplayGain）を実行します。";

    // --- 1. 音質違い重複 ---
    private string _prunePolicyLabel = "ロッシーのみ足切り（CD と ハイレゾ/DSD は両方残す）";
    private int _maxPruneBitrateKbps = 256;
    private int _qualityDupGroupCount, _qualityPruneCount;

    // --- 2. アルバム完全性 ---
    private int _minCoverResolutionPx = 500;
    private int _missingTrackAlbums, _artworkProblemAlbums, _brokenCueAlbums;

    // --- 3. 作品・シリーズ ---
    private bool _onlyMissingSeries = true;

    // --- 5. ReplayGain ---
    private bool _onlyMissingReplayGain = true;

    public event EventHandler? BusyChanged;
    public event EventHandler<IReadOnlyList<string>>? TracksTagsEdited;

    public LibraryHealthViewModel(
        LibraryService libraryService,
        LibraryHealthService healthService,
        MetadataEnrichmentService enrichmentService,
        IMetadataExtractor metadataExtractor,
        ReplayGainAnalyzer replayGainAnalyzer,
        Func<string> getTrashDirectory,
        Func<Task> reloadLibraryCallback,
        Action<IReadOnlyList<LogEntry>> appendLogs,
        Action<string?, double, double, bool>? reportActivity = null,
        Func<bool>? canStartExclusive = null,
        Action? notifyTagHistoryChanged = null,
        UserPreferences? preferences = null)
    {
        _libraryService = libraryService;
        _healthService = healthService;
        _enrichmentService = enrichmentService;
        _metadataExtractor = metadataExtractor;
        _replayGainAnalyzer = replayGainAnalyzer;
        _getTrashDirectory = getTrashDirectory;
        _reloadLibraryCallback = reloadLibraryCallback;
        _appendLogs = appendLogs;
        _reportActivity = reportActivity;
        _canStartExclusive = canStartExclusive;
        _notifyTagHistoryChanged = notifyTagHistoryChanged;
        _preferences = preferences;

        ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => !IsBusy);
        StopCommand = new RelayCommand(Stop, () => IsBusy);

        RecycleQualityDupsCommand = new AsyncRelayCommand(() => PruneQualityDuplicatesAsync(useTrashFolder: false), () => !IsBusy && QualityDupRows.Any(r => r.IsSelected));
        MoveQualityDupsToTrashCommand = new AsyncRelayCommand(() => PruneQualityDuplicatesAsync(useTrashFolder: true), () => !IsBusy && QualityDupRows.Any(r => r.IsSelected));
        SelectRecommendedPruneCommand = new RelayCommand(() => { foreach (var r in QualityDupRows) r.IsSelected = r.IsRecommendedPrune; CommandManager.InvalidateRequerySuggested(); });
        ClearQualityDupSelectionCommand = new RelayCommand(() => { foreach (var r in QualityDupRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });

        OpenIntegrityFolderCommand = new RelayCommand(p => { if (p is IntegrityRowViewModel r) Shell.OpenFolder(r.AlbumDirectory); });

        ApplySeriesCommand = new AsyncRelayCommand(ApplySeriesAsync, () => !IsBusy && SeriesRows.Any(r => r.IsSelected));
        SelectAllSeriesCommand = new RelayCommand(() => { foreach (var r in SeriesRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearSeriesCommand = new RelayCommand(() => { foreach (var r in SeriesRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });

        FixMojibakeCommand = new AsyncRelayCommand(FixMojibakeAsync, () => !IsBusy && MojibakeRows.Any(r => r.IsSelected));

        AnalyzeReplayGainCommand = new AsyncRelayCommand(AnalyzeReplayGainAsync, () => !IsBusy && ReplayGainRows.Any(r => r.IsSelected));
        SelectAllReplayGainCommand = new RelayCommand(() => { foreach (var r in ReplayGainRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearReplayGainCommand = new RelayCommand(() => { foreach (var r in ReplayGainRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });
    }

    public ObservableCollection<QualityDupRowViewModel> QualityDupRows { get; } = [];
    public ObservableCollection<IntegrityRowViewModel> IntegrityRows { get; } = [];
    public ObservableCollection<SeriesGroupingRowViewModel> SeriesRows { get; } = [];
    public ObservableCollection<MojibakeRowViewModel> MojibakeRows { get; } = [];
    public ObservableCollection<ReplayGainRowViewModel> ReplayGainRows { get; } = [];

    public IReadOnlyList<string> PrunePolicyOptions { get; } =
    [
        "ロッシーのみ足切り（CD と ハイレゾ/DSD は両方残す）",
        "指定ビットレート以下のロッシーのみ足切り",
        "最上位音質 1 曲だけ残す（CD もハイレゾがあれば足切り）",
    ];

    public IReadOnlyList<int> BitrateThresholds { get; } = [128, 192, 256, 320];
    public IReadOnlyList<int> CoverResolutionThresholds { get; } = [300, 500, 800, 1000];

    public bool IsBusy => _busyCount > 0;
    public bool IsIdle => !IsBusy;
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }

    private void BeginBusy()
    {
        if (++_busyCount == 1)
        {
            OnPropertiesChanged(nameof(IsBusy), nameof(IsIdle));
            BusyChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void EndBusy()
    {
        if (_busyCount > 0 && --_busyCount == 0)
        {
            _reportActivity?.Invoke(null, 0, 0, false);
            OnPropertiesChanged(nameof(IsBusy), nameof(IsIdle));
            BusyChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void Stop() => _cts?.Cancel();

    private CancellationTokenSource ReplaceCts()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        return _cts;
    }

    private void ReleaseCts()
    {
        _cts?.Dispose();
        _cts = null;
    }

    public string PrunePolicyLabel
    {
        get => _prunePolicyLabel;
        set { if (SetField(ref _prunePolicyLabel, value)) RefreshQualityDuplicates(); }
    }
    public int MaxPruneBitrateKbps
    {
        get => _maxPruneBitrateKbps;
        set { if (SetField(ref _maxPruneBitrateKbps, value)) RefreshQualityDuplicates(); }
    }
    public int QualityDupGroupCount { get => _qualityDupGroupCount; private set => SetField(ref _qualityDupGroupCount, value); }
    public int QualityPruneCount    { get => _qualityPruneCount;    private set => SetField(ref _qualityPruneCount, value); }

    public int MinCoverResolutionPx
    {
        get => _minCoverResolutionPx;
        set { if (SetField(ref _minCoverResolutionPx, value)) _ = RefreshIntegrityAsync(); }
    }
    public int MissingTrackAlbums   { get => _missingTrackAlbums;   private set => SetField(ref _missingTrackAlbums, value); }
    public int ArtworkProblemAlbums { get => _artworkProblemAlbums; private set => SetField(ref _artworkProblemAlbums, value); }
    public int BrokenCueAlbums      { get => _brokenCueAlbums;      private set => SetField(ref _brokenCueAlbums, value); }

    public bool OnlyMissingSeries
    {
        get => _onlyMissingSeries;
        set { if (SetField(ref _onlyMissingSeries, value)) RefreshSeries(); }
    }

    public bool OnlyMissingReplayGain
    {
        get => _onlyMissingReplayGain;
        set { if (SetField(ref _onlyMissingReplayGain, value)) RefreshReplayGainList(); }
    }

    public ICommand ReloadCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand RecycleQualityDupsCommand { get; }
    public ICommand MoveQualityDupsToTrashCommand { get; }
    public ICommand SelectRecommendedPruneCommand { get; }
    public ICommand ClearQualityDupSelectionCommand { get; }
    public ICommand OpenIntegrityFolderCommand { get; }
    public ICommand ApplySeriesCommand { get; }
    public ICommand SelectAllSeriesCommand { get; }
    public ICommand ClearSeriesCommand { get; }
    public ICommand FixMojibakeCommand { get; }
    public ICommand AnalyzeReplayGainCommand { get; }
    public ICommand SelectAllReplayGainCommand { get; }
    public ICommand ClearReplayGainCommand { get; }

    public void MarkDirty() => _loaded = false;

    public async Task EnsureLoadedAsync()
    {
        if (!_loaded && !IsBusy)
            await ReloadAsync();
    }

    public async Task ReloadAsync()
    {
        BeginBusy();
        var cts = ReplaceCts();
        StatusText = "ライブラリ全体の健康診断を実行中...";
        _reportActivity?.Invoke(StatusText, 0, 0, true);
        try
        {
            _allTracks = await _libraryService.LoadAsync(cts.Token);
            _trackByPath = _allTracks
                .GroupBy(t => t.CurrentPath, PathUtil.Comparer)
                .ToDictionary(g => g.Key, g => g.First(), PathUtil.Comparer);

            RefreshQualityDuplicates();
            await RefreshIntegrityAsync(cts.Token);
            RefreshSeries();
            RefreshMojibake();
            RefreshReplayGainList();
            _loaded = true;

            StatusText = $"診断完了: 音質違い重複 {QualityDupGroupCount:N0} グループ (足切り候補 {QualityPruneCount:N0} 曲) · 完全性問題 {IntegrityRows.Count:N0} アルバム · 文字化け {MojibakeRows.Count:N0} 曲 · ReplayGain未計算 {ReplayGainRows.Count:N0} 曲";
        }
        catch (OperationCanceledException)
        {
            StatusText = "健康診断を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"診断エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private QualityPrunePolicy CurrentPrunePolicy() => PrunePolicyLabel switch
    {
        var s when s.Contains("ビットレート") => QualityPrunePolicy.LowBitrateLossyOnly,
        var s when s.Contains("最上位音質")   => QualityPrunePolicy.KeepHighestOnly,
        _                                    => QualityPrunePolicy.LossyOnlyKeepCdAndHiRes,
    };

    private void RefreshQualityDuplicates()
    {
        QualityDupRows.Clear();
        var groups = _healthService.DetectQualityDuplicates(_allTracks, CurrentPrunePolicy(), MaxPruneBitrateKbps);
        QualityDupGroupCount = groups.Count;
        QualityPruneCount = groups.Sum(g => g.PruneCandidateCount);

        for (int gi = 0; gi < groups.Count; gi++)
        {
            var g = groups[gi];
            bool alt = gi % 2 == 1;
            foreach (var item in g.Items)
                QualityDupRows.Add(new QualityDupRowViewModel(g, item, alt));
        }
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task RefreshIntegrityAsync(CancellationToken ct = default)
    {
        var issues = await Task.Run(() => _healthService.AnalyzeAlbumIntegrity(_allTracks, _metadataExtractor, MinCoverResolutionPx), ct);
        IntegrityRows.Clear();
        foreach (var i in issues) IntegrityRows.Add(new IntegrityRowViewModel(i));
        MissingTrackAlbums   = issues.Count(i => i.HasMissingTracks);
        ArtworkProblemAlbums = issues.Count(i => i.HasArtworkProblem);
        BrokenCueAlbums      = issues.Count(i => i.HasBrokenCue);
    }

    private void RefreshSeries()
    {
        SeriesRows.Clear();
        var suggestions = _healthService.AnalyzeSeriesGrouping(_allTracks, onlyMissing: OnlyMissingSeries);
        foreach (var s in suggestions) SeriesRows.Add(new SeriesGroupingRowViewModel(s));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshMojibake()
    {
        MojibakeRows.Clear();
        var candidates = _healthService.DetectMojibake(_allTracks);
        foreach (var c in candidates) MojibakeRows.Add(new MojibakeRowViewModel(c));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RefreshReplayGainList()
    {
        ReplayGainRows.Clear();
        var tracks = _allTracks
            .Where(t => t.Exists && (!OnlyMissingReplayGain || string.IsNullOrWhiteSpace(t.Asset.Metadata?.ReplayGainTrackGain)))
            .OrderBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
            .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? 0);
        foreach (var t in tracks) ReplayGainRows.Add(new ReplayGainRowViewModel(t));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task PruneQualityDuplicatesAsync(bool useTrashFolder)
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var targets = QualityDupRows.Where(r => r.IsSelected && File.Exists(r.CurrentPath)).ToList();
        if (targets.Count == 0) return;

        string? trashDir = null;
        if (useTrashFolder)
        {
            trashDir = _getTrashDirectory();
            if (string.IsNullOrWhiteSpace(trashDir))
                trashDir = Dialogs.PickFolder("足切りした曲の退避フォルダを選択", null);
            if (string.IsNullOrWhiteSpace(trashDir)) return;
        }

        var actionDesc = useTrashFolder ? $"退避フォルダ ({trashDir}) へ移動" : "Windows のごみ箱へ送る";
        var totalSize = FileSizeConverter.Format(targets.Sum(r => r.Item.Track.Asset.FileSize));
        if ((_preferences?.ConfirmBeforeDestructiveOperation ?? true) && !Dialogs.Confirm(
            $"チェックした {targets.Count:N0} 曲（計 {totalSize}）を {actionDesc} してもよろしいですか？\n" +
            "※ 上位音質のファイルはそのまま残ります。",
            "音質足切り整理の確認", warning: true))
            return;

        BeginBusy();
        var cts = ReplaceCts();
        int done = 0, failed = 0;
        var fileOp = new FileOperator();
        var logs = new List<LogEntry>();

        try
        {
            for (int i = 0; i < targets.Count; i++)
            {
                cts.Token.ThrowIfCancellationRequested();
                var r = targets[i];
                var msg = $"音質足切り処理中... {i + 1:N0}/{targets.Count:N0} ({Path.GetFileName(r.CurrentPath)})";
                StatusText = msg;
                _reportActivity?.Invoke(msg, i, targets.Count, false);
                try
                {
                    if (useTrashFolder && trashDir != null)
                    {
                        await fileOp.MoveToTrashAsync(r.CurrentPath, trashDir, cts.Token);
                        logs.Add(LogEntry.Ok($"退避: {r.CurrentPath} → {trashDir}"));
                    }
                    else
                    {
                        Shell.SendToRecycleBin(r.CurrentPath);
                        logs.Add(LogEntry.Ok($"ごみ箱へ移動: {r.CurrentPath}"));
                    }
                    done++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    logs.Add(LogEntry.Error($"処理失敗: {r.CurrentPath} - {ex.Message}"));
                }
            }
            _appendLogs(logs);
            await ReloadAsync();
            await _reloadLibraryCallback();
            StatusText = $"音質足切り完了: {done:N0} 曲を処理 / 失敗 {failed:N0} 曲";
        }
        catch (OperationCanceledException)
        {
            if (logs.Count > 0) _appendLogs(logs);
            StatusText = $"音質足切りを中断しました（処理済み {done:N0} 曲）。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private async Task ApplySeriesAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selected = SeriesRows.Where(r => r.IsSelected && !string.IsNullOrWhiteSpace(r.TargetSeries)).ToList();
        if (selected.Count == 0) return;

        var targets = new List<(TrackAsset Asset, string CurrentPath, TagPatch Patch)>();
        foreach (var row in selected)
        {
            var series = row.TargetSeries.Trim();
            foreach (var path in row.Suggestion.TrackPaths)
            {
                if (_trackByPath.TryGetValue(path, out var lt))
                    targets.Add((lt.Asset, lt.CurrentPath, new TagPatch { Grouping = series }));
            }
        }
        if (targets.Count == 0) return;

        if ((_preferences?.ConfirmBeforeHealthWrite ?? true) && !Dialogs.Confirm(
            $"{selected.Count:N0} アルバム（計 {targets.Count:N0} 曲）に作品・シリーズ名（Grouping タグ）を一括書き込みしますか？\n※ 変更前のタグは保存されるため Undo で元に戻せます。",
            "作品・シリーズ一括書き込みの確認"))
            return;

        var editedPaths = targets.Select(t => t.CurrentPath).ToList();
        BeginBusy();
        var cts = ReplaceCts();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                var msg = $"作品・シリーズ書き込み中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                StatusText = msg;
                _reportActivity?.Invoke(msg, p.Done, p.Total, p.Total <= 0);
            });
            var res = await _enrichmentService.ApplyPatchesAsync(
                targets, $"作品・シリーズ付与 ({selected.Count} アルバム)", onlyFillEmpty: false, progress: prog, cancellationToken: cts.Token);
            AppendPatchLogs(res);
            _notifyTagHistoryChanged?.Invoke();
            await ReloadAsync();
            await _reloadLibraryCallback();
            if (res.UpdatedTracks > 0) TracksTagsEdited?.Invoke(this, editedPaths);
            StatusText = res.Messages.FirstOrDefault() ?? "作品・シリーズを書き込みました。";
        }
        catch (OperationCanceledException)
        {
            StatusText = "作品・シリーズ書き込みを中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"作品・シリーズ書き込みエラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private async Task FixMojibakeAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selected = MojibakeRows.Where(r => r.IsSelected).ToList();
        if (selected.Count == 0) return;

        if ((_preferences?.ConfirmBeforeHealthWrite ?? true) && !Dialogs.Confirm(
            $"チェックした {selected.Count:N0} 曲の文字化けタグを修復しますか？\n※ 変更前のタグは保存されるため Undo で元に戻せます。",
            "文字化け修復の確認"))
            return;

        BeginBusy();
        var cts = ReplaceCts();
        try
        {
            var targets = selected
                .Select(r => (r.Candidate.Track.Asset, r.Candidate.Track.CurrentPath, r.Candidate.FixedPatch))
                .ToList();
            var editedPaths = targets.Select(t => t.CurrentPath).ToList();
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                var msg = $"文字化けタグ修復中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                StatusText = msg;
                _reportActivity?.Invoke(msg, p.Done, p.Total, p.Total <= 0);
            });
            var res = await _enrichmentService.ApplyPatchesAsync(
                targets, $"文字化けタグ修復 ({targets.Count} 曲)", onlyFillEmpty: false, progress: prog, cancellationToken: cts.Token);
            AppendPatchLogs(res);
            _notifyTagHistoryChanged?.Invoke();
            await ReloadAsync();
            await _reloadLibraryCallback();
            if (res.UpdatedTracks > 0) TracksTagsEdited?.Invoke(this, editedPaths);
            StatusText = res.Messages.FirstOrDefault() ?? "文字化けタグを修復しました。";
        }
        catch (OperationCanceledException)
        {
            StatusText = "文字化け修復を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"文字化け修復エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private async Task AnalyzeReplayGainAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selected = ReplayGainRows.Where(r => r.IsSelected).Select(r => r.Track).ToList();
        if (selected.Count == 0) return;

        if ((_preferences?.ConfirmBeforeHealthWrite ?? true) && !Dialogs.Confirm(
            $"チェックした {selected.Count:N0} 曲の ReplayGain（EBU R128: トラック＆アルバム音量）を解析し、タグへ書き込みますか？\n※ 音声データ自体は一切劣化しません（タグ変更は Undo 可能）。",
            "ReplayGain 解析の確認"))
            return;

        var editedPaths = selected.Select(t => t.CurrentPath).ToList();
        BeginBusy();
        var cts = ReplaceCts();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                var msg = $"ReplayGain 解析中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                StatusText = msg;
                _reportActivity?.Invoke(msg, p.Done, p.Total, p.Total <= 0);
            });

            var res = await _enrichmentService.AnalyzeAndApplyReplayGainAsync(
                selected, _replayGainAnalyzer, onlyMissingReplayGain: OnlyMissingReplayGain, progress: prog, cancellationToken: cts.Token);
            AppendPatchLogs(res);
            _notifyTagHistoryChanged?.Invoke();
            await ReloadAsync();
            await _reloadLibraryCallback();
            if (res.UpdatedTracks > 0) TracksTagsEdited?.Invoke(this, editedPaths);
            StatusText = res.Messages.FirstOrDefault() ?? "ReplayGain 解析が完了しました。";
        }
        catch (OperationCanceledException)
        {
            StatusText = "ReplayGain 解析を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"ReplayGain 解析エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private void AppendPatchLogs(TagApplyResult res)
    {
        var entries = new List<LogEntry>();
        for (int i = 0; i < res.Messages.Count; i++)
        {
            var msg = res.Messages[i];
            if (i == 0)
                entries.Add(res.FailedTracks > 0 ? LogEntry.Warn(msg) : LogEntry.Ok(msg));
            else if (msg.Contains("失敗") || msg.Contains("エラー"))
                entries.Add(LogEntry.Error(msg));
            else
                entries.Add(LogEntry.Warn(msg));
        }
        if (entries.Count > 0) _appendLogs(entries);
    }
}
