using System.Collections.ObjectModel;
using System.Windows.Input;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

public sealed class AlbumPickItem
{
    public string AlbumDirectory { get; init; } = string.Empty;
    public string AlbumName      { get; init; } = string.Empty;
    public string ArtistHint     { get; init; } = string.Empty;
    public string CatalogHint    { get; init; } = string.Empty;
    public IReadOnlyList<LibraryTrack> Tracks { get; init; } = [];
    public int MissingCreditTracks { get; init; }

    public string DisplayName => MissingCreditTracks > 0
        ? $"{AlbumName} ({Tracks.Count}曲 · クレジット未入力 {MissingCreditTracks})"
        : $"{AlbumName} ({Tracks.Count}曲)";

    public override string ToString() => DisplayName;
}

public sealed class CreditPreviewRowViewModel : ViewModelBase
{
    private bool _isSelected;
    public CreditMatchPreview Preview { get; }

    public CreditPreviewRowViewModel(CreditMatchPreview preview)
    {
        Preview = preview;
        _isSelected = preview.HasChanges;
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string TrackNo => Preview.LocalTrack.Asset.Metadata?.TrackNumber is > 0
        ? $"{Preview.LocalTrack.Asset.Metadata.DiscNumber ?? 1}-{Preview.LocalTrack.Asset.Metadata.TrackNumber:D2}"
        : "-";
    public string LocalTitle     => Preview.LocalTrack.Title;
    public string CurrentCredits => FormatCredits(Preview.LocalTrack.Asset.Metadata?.Composer, Preview.LocalTrack.Asset.Metadata?.Arranger, Preview.LocalTrack.Asset.Metadata?.Lyricist);
    public string ProposedCredits => FormatCredits(Preview.ProposedPatch.Composer, Preview.ProposedPatch.Arranger, Preview.ProposedPatch.Lyricist);
    public string ChangesSummary => Preview.ChangesSummary;
    public bool HasChanges       => Preview.HasChanges;

    private static string FormatCredits(string? c, string? a, string? l)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(c)) parts.Add($"作:{c}");
        if (!string.IsNullOrWhiteSpace(a)) parts.Add($"編:{a}");
        if (!string.IsNullOrWhiteSpace(l)) parts.Add($"詞:{l}");
        return parts.Count > 0 ? string.Join(" / ", parts) : "—";
    }
}

public sealed class SpellingVariantRowViewModel : ViewModelBase
{
    private bool _isSelected = true;
    private string _targetValue;

    public SpellingVariantGroup Group { get; }

    public SpellingVariantRowViewModel(SpellingVariantGroup group)
    {
        Group = group;
        _targetValue = group.SuggestedTarget;
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string TargetValue { get => _targetValue; set => SetField(ref _targetValue, value); }
    public string Reason => Group.Reason;
    public int TotalTrackCount => Group.TotalTrackCount;
    public string VariantsSummary => string.Join("  /  ", Group.Variants.Select(v => $"{v.RawValue} ({v.TrackCount})"));
}

public sealed class AlbumArtistIssueRowViewModel : ViewModelBase
{
    private bool _isSelected;
    private string _targetAlbumArtist;

    public AlbumArtistIssue Issue { get; }

    public AlbumArtistIssueRowViewModel(AlbumArtistIssue issue)
    {
        Issue = issue;
        _targetAlbumArtist = issue.SuggestedAlbumArtist;
        _isSelected = issue.IssueKind is AlbumArtistIssueKind.SplitAcrossTracks or AlbumArtistIssueKind.Missing;
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string TargetAlbumArtist { get => _targetAlbumArtist; set => SetField(ref _targetAlbumArtist, value); }
    public string AlbumName => Issue.AlbumName;
    public int TrackCount => Issue.TrackCount;
    public string CurrentSummary => Issue.CurrentSummary;
    public IReadOnlyList<string> Candidates => Issue.Candidates;

    public string IssueBadge => Issue.IssueKind switch
    {
        AlbumArtistIssueKind.SplitAcrossTracks => "分裂危険",
        AlbumArtistIssueKind.VariousArtists    => "Various",
        AlbumArtistIssueKind.Missing           => "未設定",
        _                                      => "正常",
    };

    public string IssueColor => Issue.IssueKind switch
    {
        AlbumArtistIssueKind.SplitAcrossTracks => "#DC2626",
        AlbumArtistIssueKind.VariousArtists    => "#D97706",
        AlbumArtistIssueKind.Missing           => "#7C3AED",
        _                                      => "#15803D",
    };
}

public sealed class LyricsDownloadRowViewModel : ViewModelBase
{
    private bool _isSelected;
    private string _resultMessage = string.Empty;

    public LibraryTrack Track { get; }

    public LyricsDownloadRowViewModel(LibraryTrack track)
    {
        Track = track;
        _isSelected = !track.HasAnyLyrics;
    }

    public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
    public string ResultMessage { get => _resultMessage; set => SetField(ref _resultMessage, value); }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Album => Track.Album;
    public string CurrentState => Track.LyricsFilePath != null
        ? $"外部 ({Path.GetFileName(Track.LyricsFilePath)})"
        : Track.Asset.Metadata?.HasEmbeddedLyrics == true
            ? (Track.Asset.Metadata.HasSyncedLyrics ? "埋込同期歌詞" : "埋込歌詞")
            : "歌詞なし";
    public bool HasAnyLyrics => Track.HasAnyLyrics;
}

/// <summary>
/// 「タグ整備・歌詞取得」タブの ViewModel。
/// 1) クレジット取得（MusicBrainz / VocaDB / テキスト貼り付け）
/// 2) 表記揺れ統一（スペース有無・キャラ名/CV）
/// 3) AlbumArtist 整理（分裂解消・Various 撲滅）
/// 4) 歌詞自動ダウンロード（LRCLIB）
/// </summary>
public sealed class TagManagerViewModel : ViewModelBase
{
    private readonly LibraryService _libraryService;
    private readonly TagCleanupService _cleanupService;
    private readonly MetadataEnrichmentService _enrichmentService;
    private readonly TagHistoryRepository _tagHistory;
    private readonly MusicBrainzClient _musicBrainz;
    private readonly VocaDbClient _vocaDb;
    private readonly LrclibClient _lrclib;
    private readonly Func<Task> _reloadLibraryCallback;
    private readonly Action<IReadOnlyList<LogEntry>> _appendLogs;
    private readonly Action<string?, double, double, bool>? _reportActivity;
    private readonly Func<bool>? _canStartExclusive;

    private IReadOnlyList<LibraryTrack> _allTracks = [];
    private Dictionary<string, LibraryTrack> _trackByPath = new(PathUtil.Comparer);
    private CancellationTokenSource? _cts;
    private bool _loaded;
    private int _busyCount;
    private bool _suppressCandidateAutoLoad;
    private string _statusText = "タブを開くとライブラリを読み込み、表記揺れ・AlbumArtist・歌詞不足を診断します。";

    // --- サブタブ 1: クレジット取得 ---
    private AlbumPickItem? _selectedAlbum;
    private string _searchAlbum = string.Empty;
    private string _searchArtist = string.Empty;
    private string _searchCatalog = string.Empty;
    private string _pastedCreditsText = string.Empty;
    private OnlineReleaseCandidate? _selectedCandidate;
    private OnlineReleaseCandidate? _activeReleaseDetail;
    private bool _onlyFillEmpty = true;
    private bool _includeTitleAndArtist;
    private bool _includeAlbumArtist;
    private bool _downloadCoverArt = true;

    // --- サブタブ 2: 表記揺れ ---
    private string _selectedVariantFieldLabel = "アーティスト (Artist)";
    private string _selectedVariantStrategyLabel = "日本語スペース除去（例: 神前 暁 → 神前暁）";
    private bool _saveToMappingsJson = true;

    // --- サブタブ 3: AlbumArtist ---
    private bool _showOkAlbums;
    private int _splitAlbumCount, _missingAlbumCount, _variousAlbumCount;

    // --- サブタブ 4: 歌詞ダウンロード ---
    private bool _onlyMissingLyrics = true;
    private string _lyricsSearch = string.Empty;
    private bool _preferSyncedLrc = true;
    private bool _embedDownloadedLyrics;

    public event EventHandler? BusyChanged;
    public event EventHandler? TagHistoryChanged;

    public TagManagerViewModel(
        LibraryService libraryService,
        TagCleanupService cleanupService,
        MetadataEnrichmentService enrichmentService,
        TagHistoryRepository tagHistory,
        MusicBrainzClient musicBrainz,
        VocaDbClient vocaDb,
        LrclibClient lrclib,
        Func<Task> reloadLibraryCallback,
        Action<IReadOnlyList<LogEntry>> appendLogs,
        Action<string?, double, double, bool>? reportActivity = null,
        Func<bool>? canStartExclusive = null)
    {
        _libraryService = libraryService;
        _cleanupService = cleanupService;
        _enrichmentService = enrichmentService;
        _tagHistory = tagHistory;
        _musicBrainz = musicBrainz;
        _vocaDb = vocaDb;
        _lrclib = lrclib;
        _reloadLibraryCallback = reloadLibraryCallback;
        _appendLogs = appendLogs;
        _reportActivity = reportActivity;
        _canStartExclusive = canStartExclusive;

        ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => !IsBusy);
        StopCommand = new RelayCommand(Stop, () => IsBusy);
        UndoLastTagBatchCommand = new AsyncRelayCommand(UndoLastTagBatchAsync, () => !IsBusy && CanUndoTagEdit);

        SearchMusicBrainzCommand = new AsyncRelayCommand(() => SearchOnlineAsync(_musicBrainz, "MusicBrainz"), () => !IsBusy && SelectedAlbum != null);
        SearchVocaDbCommand      = new AsyncRelayCommand(() => SearchOnlineAsync(_vocaDb, "VocaDB"), () => !IsBusy && SelectedAlbum != null);
        ParsePastedCreditsCommand = new RelayCommand(ParsePastedCredits, () => !IsBusy && SelectedAlbum != null && !string.IsNullOrWhiteSpace(PastedCreditsText));
        ApplyCreditsCommand       = new AsyncRelayCommand(ApplyCreditsAsync, () => !IsBusy && CreditPreviews.Any(r => r.IsSelected && r.HasChanges));

        DetectVariantsCommand    = new RelayCommand(RefreshVariants, () => !IsBusy);
        ApplyVariantsCommand     = new AsyncRelayCommand(ApplyVariantsAsync, () => !IsBusy && VariantRows.Any(r => r.IsSelected));
        SelectAllVariantsCommand = new RelayCommand(() => { foreach (var r in VariantRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearVariantsCommand     = new RelayCommand(() => { foreach (var r in VariantRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });

        ApplyAlbumArtistsCommand     = new AsyncRelayCommand(ApplyAlbumArtistsAsync, () => !IsBusy && AlbumArtistRows.Any(r => r.IsSelected));
        SelectAllAlbumArtistsCommand = new RelayCommand(() => { foreach (var r in AlbumArtistRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearAlbumArtistsCommand     = new RelayCommand(() => { foreach (var r in AlbumArtistRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });

        DownloadLyricsCommand    = new AsyncRelayCommand(DownloadLyricsAsync, () => !IsBusy && LyricsRows.Any(r => r.IsSelected));
        SelectAllLyricsCommand   = new RelayCommand(() => { foreach (var r in LyricsRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearLyricsCommand       = new RelayCommand(() => { foreach (var r in LyricsRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });
    }

    public ObservableCollection<AlbumPickItem> Albums { get; } = [];
    public ObservableCollection<OnlineReleaseCandidate> ReleaseCandidates { get; } = [];
    public ObservableCollection<CreditPreviewRowViewModel> CreditPreviews { get; } = [];
    public ObservableCollection<SpellingVariantRowViewModel> VariantRows { get; } = [];
    public ObservableCollection<AlbumArtistIssueRowViewModel> AlbumArtistRows { get; } = [];
    public ObservableCollection<LyricsDownloadRowViewModel> LyricsRows { get; } = [];

    public IReadOnlyList<string> VariantFieldOptions { get; } =
    [
        "アーティスト (Artist)",
        "アルバムアーティスト (AlbumArtist)",
        "作曲家 (Composer)",
        "編曲家 (Arranger)",
        "作詞家 (Lyricist)",
    ];

    public IReadOnlyList<string> VariantStrategyOptions { get; } =
    [
        "日本語スペース除去（例: 神前 暁 → 神前暁）",
        "CV.声優名に統一（例: キャラ (CV.早見沙織) → 早見沙織）",
        "「キャラ名 (CV.声優名)」書式に統一",
        "キャラ名に統一（例: 雪ノ下雪乃 (CV.早見沙織) → 雪ノ下雪乃）",
        "最頻表記に統一",
    ];

    public bool IsBusy => _busyCount > 0;
    public bool IsIdle => !IsBusy;
    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public bool CanUndoTagEdit => _tagHistory.GetLatestUndoableBatchId() != null;

    public void NotifyTagHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndoTagEdit));
        TagHistoryChanged?.Invoke(this, EventArgs.Empty);
        CommandManager.InvalidateRequerySuggested();
    }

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

    // --- サブタブ 1 プロパティ ---
    public AlbumPickItem? SelectedAlbum
    {
        get => _selectedAlbum;
        set
        {
            if (SetField(ref _selectedAlbum, value))
            {
                if (value != null)
                {
                    SearchAlbum = value.AlbumName;
                    SearchArtist = value.ArtistHint;
                    SearchCatalog = value.CatalogHint;
                }
                ReleaseCandidates.Clear();
                CreditPreviews.Clear();
                _activeReleaseDetail = null;
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    public string SearchAlbum { get => _searchAlbum; set => SetField(ref _searchAlbum, value); }
    public string SearchArtist { get => _searchArtist; set => SetField(ref _searchArtist, value); }
    public string SearchCatalog { get => _searchCatalog; set => SetField(ref _searchCatalog, value); }
    public string PastedCreditsText { get => _pastedCreditsText; set { if (SetField(ref _pastedCreditsText, value)) CommandManager.InvalidateRequerySuggested(); } }

    public OnlineReleaseCandidate? SelectedCandidate
    {
        get => _selectedCandidate;
        set
        {
            if (SetField(ref _selectedCandidate, value) && value != null && !_suppressCandidateAutoLoad)
                _ = LoadCandidateDetailAsync(value);
        }
    }

    public bool OnlyFillEmpty { get => _onlyFillEmpty; set { if (SetField(ref _onlyFillEmpty, value)) RebuildCreditPreview(); } }
    public bool IncludeTitleAndArtist { get => _includeTitleAndArtist; set { if (SetField(ref _includeTitleAndArtist, value)) RebuildCreditPreview(); } }
    public bool IncludeAlbumArtist { get => _includeAlbumArtist; set { if (SetField(ref _includeAlbumArtist, value)) RebuildCreditPreview(); } }
    public bool DownloadCoverArt { get => _downloadCoverArt; set => SetField(ref _downloadCoverArt, value); }

    // --- サブタブ 2 プロパティ ---
    public string SelectedVariantFieldLabel
    {
        get => _selectedVariantFieldLabel;
        set { if (SetField(ref _selectedVariantFieldLabel, value)) RefreshVariants(); }
    }

    public string SelectedVariantStrategyLabel
    {
        get => _selectedVariantStrategyLabel;
        set { if (SetField(ref _selectedVariantStrategyLabel, value)) RefreshVariants(); }
    }

    public bool SaveToMappingsJson { get => _saveToMappingsJson; set => SetField(ref _saveToMappingsJson, value); }

    // --- サブタブ 3 プロパティ ---
    public bool ShowOkAlbums
    {
        get => _showOkAlbums;
        set { if (SetField(ref _showOkAlbums, value)) RefreshAlbumArtists(); }
    }
    public int SplitAlbumCount   { get => _splitAlbumCount;   private set => SetField(ref _splitAlbumCount, value); }
    public int MissingAlbumCount { get => _missingAlbumCount; private set => SetField(ref _missingAlbumCount, value); }
    public int VariousAlbumCount { get => _variousAlbumCount; private set => SetField(ref _variousAlbumCount, value); }

    // --- サブタブ 4 プロパティ ---
    public bool OnlyMissingLyrics
    {
        get => _onlyMissingLyrics;
        set { if (SetField(ref _onlyMissingLyrics, value)) RefreshLyricsList(); }
    }
    public string LyricsSearch
    {
        get => _lyricsSearch;
        set { if (SetField(ref _lyricsSearch, value)) RefreshLyricsList(); }
    }
    public bool PreferSyncedLrc { get => _preferSyncedLrc; set => SetField(ref _preferSyncedLrc, value); }
    public bool EmbedDownloadedLyrics { get => _embedDownloadedLyrics; set => SetField(ref _embedDownloadedLyrics, value); }

    // コマンド
    public ICommand ReloadCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand UndoLastTagBatchCommand { get; }
    public ICommand SearchMusicBrainzCommand { get; }
    public ICommand SearchVocaDbCommand { get; }
    public ICommand ParsePastedCreditsCommand { get; }
    public ICommand ApplyCreditsCommand { get; }
    public ICommand DetectVariantsCommand { get; }
    public ICommand ApplyVariantsCommand { get; }
    public ICommand SelectAllVariantsCommand { get; }
    public ICommand ClearVariantsCommand { get; }
    public ICommand ApplyAlbumArtistsCommand { get; }
    public ICommand SelectAllAlbumArtistsCommand { get; }
    public ICommand ClearAlbumArtistsCommand { get; }
    public ICommand DownloadLyricsCommand { get; }
    public ICommand SelectAllLyricsCommand { get; }
    public ICommand ClearLyricsCommand { get; }

    /// <summary>ライブラリでタグを書き換えたので、次に開いたときに読み直す</summary>
    public void MarkDirty() => _loaded = false;

    /// <summary>ライブラリで選んだ曲のアルバムを選んだ状態にする（「タグ整備で開く」）</summary>
    public async Task FocusTracksAsync(IReadOnlyList<LibraryTrack> tracks)
    {
        if (tracks.Count == 0) return;
        await EnsureLoadedAsync();
        var dirs = tracks.Select(t => Path.GetDirectoryName(t.CurrentPath) ?? "").ToHashSet(PathUtil.Comparer);
        var match = Albums.FirstOrDefault(a => dirs.Contains(a.AlbumDirectory));
        if (match != null)
        {
            SelectedAlbum = match;
            StatusText = $"ライブラリから開きました: {match.AlbumName}";
        }
        else
        {
            StatusText = "選んだ曲のアルバムが見つかりませんでした（ライブラリを再読込・再診断してください）";
        }
    }

    private Task? _initialLoad;

    /// <summary>まだ読み込んでいなければ読み込む（読み込み中なら、その完了を待つ）</summary>
    public Task EnsureLoadedAsync()
    {
        if (_initialLoad is { IsCompleted: false }) return _initialLoad;
        if (_loaded || IsBusy) return Task.CompletedTask;
        _initialLoad = LoadOnceAsync();
        return _initialLoad;

        async Task LoadOnceAsync()
        {
            try { await ReloadAsync(); }
            finally { _initialLoad = null; }
        }
    }

    public async Task ReloadAsync()
    {
        BeginBusy();
        StatusText = "ライブラリを読み込んで診断中...";
        _reportActivity?.Invoke("タグ整備データを読み込み中...", 0, 1, true);
        try
        {
            _allTracks = await _libraryService.LoadAsync();
            _trackByPath = _allTracks
                .GroupBy(t => t.CurrentPath, PathUtil.Comparer)
                .ToDictionary(g => g.Key, g => g.First(), PathUtil.Comparer);

            RebuildAlbumList();
            RefreshVariants();
            RefreshAlbumArtists();
            RefreshLyricsList();
            _loaded = true;

            int missingLyrics = _allTracks.Count(t => t.Exists && !t.HasAnyLyrics);
            StatusText = $"読み込み完了: {_allTracks.Count(t => t.Exists):N0} 曲 · アルバム {Albums.Count:N0} 件 · 表記揺れ {VariantRows.Count:N0} 件 · AlbumArtist 要確認 {SplitAlbumCount + MissingAlbumCount + VariousAlbumCount:N0} 件 · 歌詞なし {missingLyrics:N0} 曲";
            NotifyTagHistoryChanged();
        }
        catch (Exception ex)
        {
            StatusText = $"読み込みエラー: {ex.Message}";
        }
        finally
        {
            EndBusy();
        }
    }

    private void RebuildAlbumList()
    {
        var prevDir = SelectedAlbum?.AlbumDirectory;
        Albums.Clear();

        var groups = _allTracks
            .Where(t => t.Exists)
            .GroupBy(t => Path.GetDirectoryName(t.CurrentPath) ?? string.Empty, PathUtil.Comparer)
            .Select(g =>
            {
                var list = g.ToList();
                var alb = list.Select(t => t.Asset.Metadata?.Album).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
                          ?? Path.GetFileName(g.Key);
                var art = list.Select(t => t.Asset.Metadata?.AlbumArtist ?? t.Asset.Metadata?.Artist)
                              .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a) && !TagCleanupService.IsVariousMarker(a)) ?? string.Empty;
                var cat = list.Select(t => t.Asset.Metadata?.CatalogNumber).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? string.Empty;
                int missingCredits = list.Count(t => string.IsNullOrWhiteSpace(t.Asset.Metadata?.Composer)
                                                  && string.IsNullOrWhiteSpace(t.Asset.Metadata?.Arranger));
                return new AlbumPickItem
                {
                    AlbumDirectory      = g.Key,
                    AlbumName           = alb ?? "(不明)",
                    ArtistHint          = art,
                    CatalogHint         = cat,
                    Tracks              = list,
                    MissingCreditTracks = missingCredits,
                };
            })
            .OrderByDescending(a => a.MissingCreditTracks > 0)
            .ThenBy(a => a.AlbumName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var a in groups) Albums.Add(a);
        SelectedAlbum = (prevDir != null ? Albums.FirstOrDefault(a => PathUtil.PathEquals(a.AlbumDirectory, prevDir)) : null)
                        ?? Albums.FirstOrDefault();
    }

    // ==================== 1. クレジット取得 ====================

    private async Task SearchOnlineAsync(IMusicMetadataClient client, string sourceName)
    {
        if (SelectedAlbum == null) return;
        var cts = ReplaceCts();
        BeginBusy();
        StatusText = $"{sourceName} で「{SearchAlbum}」を検索中...";
        _reportActivity?.Invoke(StatusText, 0, 1, true);
        ReleaseCandidates.Clear();
        CreditPreviews.Clear();
        _activeReleaseDetail = null;

        try
        {
            var found = await client.SearchReleasesAsync(
                SearchAlbum, SearchArtist, SearchCatalog, SelectedAlbum.Tracks.Count, cts.Token);
            foreach (var c in found) ReleaseCandidates.Add(c);

            if (ReleaseCandidates.Count > 0)
            {
                StatusText = $"{sourceName}: {ReleaseCandidates.Count} 件の候補が見つかりました。先頭候補の詳細を読み込み中...";
                _suppressCandidateAutoLoad = true;
                try { SelectedCandidate = ReleaseCandidates[0]; }
                finally { _suppressCandidateAutoLoad = false; }
                await LoadCandidateDetailAsync(ReleaseCandidates[0]);
            }
            else
            {
                StatusText = $"{sourceName} で候補が見つかりませんでした。検索語を短くするか、別ソース／テキスト貼り付けをお試しください。";
            }
        }
        catch (OperationCanceledException)
        {
            StatusText = "検索を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"{sourceName} 検索エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private async Task LoadCandidateDetailAsync(OnlineReleaseCandidate candidate)
    {
        if (candidate.Source == CreditLookupSource.PastedText)
        {
            _activeReleaseDetail = candidate;
            RebuildCreditPreview();
            return;
        }

        var cts = ReplaceCts();
        BeginBusy();
        StatusText = $"{candidate.Source} から各トラックの作曲・編曲・作詞クレジットを取得中...";
        _reportActivity?.Invoke(StatusText, 0, 1, true);
        try
        {
            IMusicMetadataClient client = candidate.Source == CreditLookupSource.VocaDb ? _vocaDb : _musicBrainz;
            var detail = await client.FetchReleaseDetailAsync(candidate.ExternalId, cts.Token);
            _activeReleaseDetail = detail ?? candidate;
            RebuildCreditPreview();
            var withChanges = CreditPreviews.Count(p => p.HasChanges);
            StatusText = $"詳細取得完了（{_activeReleaseDetail.Tracks.Count} 曲）: {withChanges} 曲に補完可能なクレジットがあります。";
        }
        catch (OperationCanceledException)
        {
            StatusText = "取得を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"詳細取得エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private void ParsePastedCredits()
    {
        if (SelectedAlbum == null || string.IsNullOrWhiteSpace(PastedCreditsText)) return;
        var parsed = CreditTextParser.Parse(PastedCreditsText, SelectedAlbum.AlbumName);
        _activeReleaseDetail = parsed;
        RebuildCreditPreview();
        var withChanges = CreditPreviews.Count(p => p.HasChanges);
        StatusText = $"テキスト解析完了: {parsed.Tracks.Count} トラック分のクレジットを抽出し、{withChanges} 曲に差分があります。";
    }

    private void RebuildCreditPreview()
    {
        CreditPreviews.Clear();
        if (SelectedAlbum == null || _activeReleaseDetail == null) return;

        var previews = MetadataEnrichmentService.BuildCreditPreview(
            SelectedAlbum.Tracks,
            _activeReleaseDetail,
            onlyFillEmpty: OnlyFillEmpty,
            includeTitleAndArtist: IncludeTitleAndArtist,
            includeAlbumArtist: IncludeAlbumArtist);

        foreach (var p in previews)
            CreditPreviews.Add(new CreditPreviewRowViewModel(p));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyCreditsAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var targets = CreditPreviews
            .Where(r => r.IsSelected && r.HasChanges)
            .Select(r => (r.Preview.LocalTrack.Asset, r.Preview.LocalTrack.CurrentPath, r.Preview.ProposedPatch))
            .ToList();
        if (targets.Count == 0 || SelectedAlbum == null) return;

        if (!Dialogs.Confirm(
            $"アルバム「{SelectedAlbum.AlbumName}」の {targets.Count:N0} 曲にクレジットタグを書き込みます。\n" +
            $"モード: {(OnlyFillEmpty ? "空欄のみ補完（既存タグを保持）" : "取得値で上書き許可")}\n" +
            "※ 変更前のタグは保存されるため、直前の変更は「元に戻す」で復元できます。",
            "クレジット書き込みの確認"))
            return;

        var cts = ReplaceCts();
        BeginBusy();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                StatusText = $"タグ書き込み中... {p.Done}/{p.Total} ({p.FileName})";
                _reportActivity?.Invoke(StatusText, p.Done, p.Total, p.Total <= 0);
            });

            var res = await _enrichmentService.ApplyPatchesAsync(
                targets,
                $"クレジット補完 ({SelectedAlbum.AlbumName})",
                onlyFillEmpty: OnlyFillEmpty,
                progress: prog,
                cancellationToken: cts.Token);

            // ジャケット取得（外部カバーが無い場合のみ保存）
            string? savedCover = null;
            if (DownloadCoverArt && !string.IsNullOrWhiteSpace(_activeReleaseDetail?.CoverArtUrl))
            {
                bool hasExtCover = SelectedAlbum.Tracks.Any(t => t.CoverImagePath != null);
                if (!hasExtCover)
                {
                    IMusicMetadataClient client = _activeReleaseDetail.Source == CreditLookupSource.VocaDb ? _vocaDb : _musicBrainz;
                    var imgBytes = await client.DownloadCoverArtAsync(_activeReleaseDetail.CoverArtUrl, cts.Token);
                    if (imgBytes != null)
                        savedCover = await _enrichmentService.SaveAlbumCoverArtAsync(SelectedAlbum.AlbumDirectory, imgBytes, "cover", cts.Token);
                }
            }

            AppendPatchLogs(res);
            NotifyTagHistoryChanged();
            await ReloadAsync();
            await _reloadLibraryCallback();
            var head = res.Messages.FirstOrDefault() ?? "クレジット書き込み完了";
            StatusText = head + (savedCover != null ? $" ／ ジャケット保存: {Path.GetFileName(savedCover)}" : "");
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            StatusText = "クレジット書き込みを中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"書き込みエラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    // ==================== 2. 表記揺れ統一 ====================

    private TagFieldKind CurrentVariantField() => SelectedVariantFieldLabel switch
    {
        var s when s.Contains("AlbumArtist") => TagFieldKind.AlbumArtist,
        var s when s.Contains("Composer")    => TagFieldKind.Composer,
        var s when s.Contains("Arranger")    => TagFieldKind.Arranger,
        var s when s.Contains("Lyricist")    => TagFieldKind.Lyricist,
        _                                    => TagFieldKind.Artist,
    };

    private SpellingUnifyStrategy CurrentVariantStrategy() => SelectedVariantStrategyLabel switch
    {
        var s when s.Contains("書式")         => SpellingUnifyStrategy.StandardizeCvFormat,
        var s when s.Contains("声優名に統一") => SpellingUnifyStrategy.PreferVoiceActor,
        var s when s.Contains("キャラ名に統一") => SpellingUnifyStrategy.PreferCharacterName,
        var s when s.Contains("最頻")         => SpellingUnifyStrategy.MostFrequent,
        _                                     => SpellingUnifyStrategy.RemoveJapaneseSpaces,
    };

    private void RefreshVariants()
    {
        VariantRows.Clear();
        var groups = _cleanupService.DetectSpellingVariants(_allTracks, CurrentVariantField(), CurrentVariantStrategy());
        foreach (var g in groups) VariantRows.Add(new SpellingVariantRowViewModel(g));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyVariantsAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selected = VariantRows.Where(r => r.IsSelected && !string.IsNullOrWhiteSpace(r.TargetValue)).ToList();
        if (selected.Count == 0) return;

        var field = CurrentVariantField();
        var targets = new List<(TrackAsset Asset, string CurrentPath, TagPatch Patch)>();
        var mappingPairs = new List<(string From, string To)>();

        foreach (var row in selected)
        {
            var dest = row.TargetValue.Trim();
            foreach (var v in row.Group.Variants)
            {
                if (string.Equals(v.RawValue, dest, StringComparison.Ordinal)) continue;
                mappingPairs.Add((v.RawValue, dest));
                foreach (var path in v.FilePaths)
                {
                    if (!_trackByPath.TryGetValue(path, out var lt)) continue;
                    targets.Add((lt.Asset, lt.CurrentPath, BuildSingleFieldPatch(field, dest)));
                }
            }
        }

        if (targets.Count == 0)
        {
            StatusText = "変更が必要なトラックがありませんでした。";
            return;
        }

        if (!Dialogs.Confirm(
            $"{selected.Count:N0} グループの表記揺れ（計 {targets.Count:N0} 曲の {field} タグ）を一括統一します。\n" +
            (SaveToMappingsJson && field is TagFieldKind.Artist or TagFieldKind.AlbumArtist
                ? "※ 同じ置換ルールを mappings.json にも保存します。\n" : "") +
            "※ 変更前のタグは保存されるため「元に戻す」で復元できます。",
            "表記揺れ一括統一の確認"))
            return;

        var cts = ReplaceCts();
        BeginBusy();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                StatusText = $"表記揺れを統一中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                _reportActivity?.Invoke(StatusText, p.Done, p.Total, p.Total <= 0);
            });

            var res = await _enrichmentService.ApplyPatchesAsync(
                targets,
                $"表記揺れ統一 ({field})",
                onlyFillEmpty: false,
                progress: prog,
                cancellationToken: cts.Token);

            int addedMappings = 0;
            if (SaveToMappingsJson && field is TagFieldKind.Artist or TagFieldKind.AlbumArtist)
                addedMappings = MetadataEnrichmentService.AppendToMappingsFile(MappingConfig.DefaultPath, field, mappingPairs);

            AppendPatchLogs(res);
            NotifyTagHistoryChanged();
            await ReloadAsync();
            await _reloadLibraryCallback();
            var head = res.Messages.FirstOrDefault() ?? "表記揺れを統一しました";
            StatusText = head + (addedMappings > 0 ? $" ／ mappings.json に {addedMappings} ルール追記" : "");
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            StatusText = "表記揺れ統一を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"表記揺れ統一エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    // ==================== 3. AlbumArtist 整理 ====================

    private void RefreshAlbumArtists()
    {
        AlbumArtistRows.Clear();
        var allIssues = _cleanupService.AnalyzeAlbumArtists(_allTracks, includeOk: ShowOkAlbums);
        SplitAlbumCount   = allIssues.Count(i => i.IssueKind == AlbumArtistIssueKind.SplitAcrossTracks);
        MissingAlbumCount = allIssues.Count(i => i.IssueKind == AlbumArtistIssueKind.Missing);
        VariousAlbumCount = allIssues.Count(i => i.IssueKind == AlbumArtistIssueKind.VariousArtists);

        foreach (var issue in allIssues)
            AlbumArtistRows.Add(new AlbumArtistIssueRowViewModel(issue));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyAlbumArtistsAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selected = AlbumArtistRows.Where(r => r.IsSelected && !string.IsNullOrWhiteSpace(r.TargetAlbumArtist)).ToList();
        if (selected.Count == 0) return;

        var targets = new List<(TrackAsset Asset, string CurrentPath, TagPatch Patch)>();
        foreach (var row in selected)
        {
            var dest = row.TargetAlbumArtist.Trim();
            foreach (var path in row.Issue.TrackPaths)
            {
                if (!_trackByPath.TryGetValue(path, out var lt)) continue;
                targets.Add((lt.Asset, lt.CurrentPath, new TagPatch { AlbumArtist = dest }));
            }
        }

        if (targets.Count == 0) return;

        if (!Dialogs.Confirm(
            $"{selected.Count:N0} アルバム（計 {targets.Count:N0} 曲）の AlbumArtist タグを一括統一します。\n" +
            "※ アルバム内の分裂表示や Various Artists 乱立を解消します（変更前は Undo 可能）。",
            "AlbumArtist 一括整理の確認"))
            return;

        var cts = ReplaceCts();
        BeginBusy();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                StatusText = $"AlbumArtist を整理中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                _reportActivity?.Invoke(StatusText, p.Done, p.Total, p.Total <= 0);
            });

            var res = await _enrichmentService.ApplyPatchesAsync(
                targets,
                $"AlbumArtist 一括整理 ({selected.Count} アルバム)",
                onlyFillEmpty: false,
                progress: prog,
                cancellationToken: cts.Token);

            AppendPatchLogs(res);
            NotifyTagHistoryChanged();
            await ReloadAsync();
            await _reloadLibraryCallback();
            StatusText = res.Messages.FirstOrDefault() ?? "AlbumArtist を整理しました";
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            StatusText = "AlbumArtist 整理を中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"AlbumArtist 整理エラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    // ==================== 4. 歌詞自動ダウンロード ====================

    private void RefreshLyricsList()
    {
        LyricsRows.Clear();
        var term = string.IsNullOrWhiteSpace(LyricsSearch) ? null : LyricsSearch.Trim();

        var q = _allTracks.Where(t =>
            t.Exists
            && (!OnlyMissingLyrics || !t.HasAnyLyrics)
            && (term == null
                || t.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Artist.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Album.Contains(term, StringComparison.OrdinalIgnoreCase)));

        foreach (var t in q.OrderBy(x => x.Album, StringComparer.OrdinalIgnoreCase)
                           .ThenBy(x => x.Asset.Metadata?.TrackNumber ?? 0))
            LyricsRows.Add(new LyricsDownloadRowViewModel(t));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task DownloadLyricsAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selectedRows = LyricsRows.Where(r => r.IsSelected).ToList();
        if (selectedRows.Count == 0) return;

        if (!Dialogs.Confirm(
            $"選択した {selectedRows.Count:N0} 曲の歌詞を LRCLIB から自動ダウンロードします。\n" +
            $"保存形式: {(PreferSyncedLrc ? "同期歌詞 (.lrc) 優先、なければ .txt" : "テキスト歌詞 (.txt)")}（既存ファイルは上書きしません）" +
            (EmbedDownloadedLyrics ? "\n※ 音声ファイルへの埋め込みも行います。" : ""),
            "歌詞自動ダウンロードの確認"))
            return;

        var cts = ReplaceCts();
        BeginBusy();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                StatusText = $"歌詞ダウンロード中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                _reportActivity?.Invoke(StatusText, p.Done, p.Total, p.Total <= 0);
            });

            var res = await _enrichmentService.DownloadLyricsBatchAsync(
                selectedRows.Select(r => r.Track).ToList(),
                _lrclib,
                skipIfAlreadyHasLyrics: OnlyMissingLyrics,
                preferSyncedLrc: PreferSyncedLrc,
                alsoEmbedInAudioFile: EmbedDownloadedLyrics,
                progress: prog,
                cancellationToken: cts.Token);

            var byPath = res.Items.ToDictionary(i => i.AudioPath, i => i, PathUtil.Comparer);
            foreach (var row in selectedRows)
            {
                if (byPath.TryGetValue(row.Track.CurrentPath, out var item))
                    row.ResultMessage = item.Message;
            }

            var summary = $"歌詞ダウンロード完了: 同期(.lrc) {res.DownloadedSynced:N0} / テキスト(.txt) {res.DownloadedPlain:N0} / 未発見 {res.NotFound:N0} / スキップ {res.Skipped:N0} / エラー {res.Failed:N0}";
            _appendLogs([res.Failed > 0 ? LogEntry.Warn(summary) : LogEntry.Ok(summary)]);
            NotifyTagHistoryChanged();
            await _reloadLibraryCallback();
            StatusText = summary;
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            StatusText = "歌詞ダウンロードを中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"歌詞ダウンロードエラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    // ==================== Undo ====================

    public async Task UndoLastTagBatchAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        if (!CanUndoTagEdit)
        {
            StatusText = "元に戻せるタグ変更はありません。";
            return;
        }
        if (!Dialogs.Confirm("直前に行ったタグの一括変更を元に戻しますか？", "タグ変更の取り消し"))
            return;

        var cts = ReplaceCts();
        BeginBusy();
        StatusText = "直前のタグ変更を元に戻しています...";
        _reportActivity?.Invoke(StatusText, 0, 1, true);
        try
        {
            var res = await _enrichmentService.UndoLastTagBatchAsync(cts.Token);
            AppendPatchLogs(res.Messages, res.FailedTracks, defaultAsInfo: true);
            NotifyTagHistoryChanged();
            await ReloadAsync();
            await _reloadLibraryCallback();
            StatusText = res.Messages.FirstOrDefault() ?? "タグ変更を元に戻しました";
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            StatusText = "タグ変更の取り消しを中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"取り消しエラー: {ex.Message}";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private void AppendPatchLogs(TagApplyResult res, bool defaultAsInfo = false) =>
        AppendPatchLogs(res.Messages, res.FailedTracks, defaultAsInfo);

    private void AppendPatchLogs(IReadOnlyList<string> messages, int failedTracks, bool defaultAsInfo = false)
    {
        var entries = new List<LogEntry>(messages.Count);
        for (int i = 0; i < messages.Count; i++)
        {
            var msg = messages[i];
            if (i == 0)
            {
                entries.Add(failedTracks > 0
                    ? LogEntry.Warn(msg)
                    : defaultAsInfo ? LogEntry.Info(msg) : LogEntry.Ok(msg));
            }
            else if (msg.Contains("失敗") || msg.Contains("エラー"))
            {
                entries.Add(LogEntry.Error(msg));
            }
            else
            {
                entries.Add(defaultAsInfo ? LogEntry.Info(msg) : LogEntry.Ok(msg));
            }
        }
        if (entries.Count > 0) _appendLogs(entries);
    }

    private static TagPatch BuildSingleFieldPatch(TagFieldKind field, string value) => field switch
    {
        TagFieldKind.Artist      => new TagPatch { Artist = value },
        TagFieldKind.AlbumArtist => new TagPatch { AlbumArtist = value },
        TagFieldKind.Composer    => new TagPatch { Composer = value },
        TagFieldKind.Arranger    => new TagPatch { Arranger = value },
        TagFieldKind.Lyricist    => new TagPatch { Lyricist = value },
        _                        => new TagPatch(),
    };
}
