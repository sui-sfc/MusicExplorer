using System.Collections.ObjectModel;
using System.Windows.Input;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

public enum TagManagerSubTab
{
    TagTable         = 0,
    SpellingVariants = 1,
    AlbumArtists     = 2,
    LyricsDownload   = 3,
}

public enum TagManagerOpenAction
{
    TagTable,
    SearchMusicBrainz,
    SearchVocaDb,
    Lyrics,
}

public sealed class AlbumPickItem
{
    public string AlbumKey       { get; init; } = string.Empty;
    public string AlbumDirectory { get; init; } = string.Empty;
    public string AlbumName      { get; init; } = string.Empty;
    public string ArtistHint     { get; init; } = string.Empty;
    public string CatalogHint    { get; init; } = string.Empty;
    public IReadOnlyList<LibraryTrack> Tracks { get; init; } = [];
    public int MissingCreditTracks { get; init; }
    public int MissingLyricsTracks { get; init; }

    public string DisplayName
    {
        get
        {
            var notes = new List<string>();
            if (MissingCreditTracks > 0) notes.Add($"クレジット未入力 {MissingCreditTracks}");
            if (MissingLyricsTracks > 0) notes.Add($"歌詞なし {MissingLyricsTracks}");
            return notes.Count > 0
                ? $"{AlbumName} ({Tracks.Count}曲 · {string.Join(" · ", notes)})"
                : $"{AlbumName} ({Tracks.Count}曲)";
        }
    }

    public override string ToString() => DisplayName;
}

/// <summary>Mp3tag 風タグテーブルの 1 セル（既存値・取得値・手動編集値を統合管理し色分け表示する）</summary>
public sealed class TagCellViewModel : ViewModelBase
{
    private readonly Action _onChanged;
    private string _existingValue;
    private string? _fetchedValue;
    private string? _sourceLabel;
    private string? _manualValue;
    private bool _hasManualEdit;
    private bool _onlyFillEmpty = true;
    private TagCellEvaluation _eval;

    public TagCellViewModel(string fieldLabel, string? existingValue, Action onChanged)
    {
        FieldLabel = fieldLabel;
        _existingValue = existingValue?.Trim() ?? string.Empty;
        _onChanged = onChanged;
        _eval = TagCellEvaluator.Evaluate(_existingValue, null, null, false, true);

        AcceptFetchedCandidateCommand = new RelayCommand(AcceptFetchedCandidate, () => CanAcceptCandidate);
        RevertCellCommand = new RelayCommand(RevertToExisting, () => CanRevert);
    }

    public string FieldLabel { get; }
    public string ExistingValue => _existingValue;
    public string? FetchedValue => _fetchedValue;
    public TagCellState State => _eval.State;
    public bool WillWrite => _eval.WillWrite;
    public string? PatchValue => _eval.PatchValue;
    public string? PreviousValue => _eval.PreviousValue;
    public string? PendingCandidateValue => _eval.PendingCandidateValue;

    public string DisplayText => string.IsNullOrEmpty(_eval.DisplayValue) ? "—" : _eval.DisplayValue;

    public string EditableValue
    {
        get => _eval.DisplayValue;
        set
        {
            var next = value?.Trim() ?? string.Empty;
            if (string.Equals(next, _eval.DisplayValue, StringComparison.Ordinal)) return;
            _hasManualEdit = true;
            _manualValue = next;
            RecomputeAndNotify();
        }
    }

    public string SubText => _eval.State switch
    {
        TagCellState.FetchedOverwrite when !string.IsNullOrEmpty(_eval.PreviousValue)
            => $"旧: {_eval.PreviousValue}",
        TagCellState.FetchedKeptExisting when !string.IsNullOrEmpty(_eval.PendingCandidateValue)
            => $"候補: {_eval.PendingCandidateValue}",
        TagCellState.Edited when !string.IsNullOrEmpty(_eval.PreviousValue)
            => $"旧: {_eval.PreviousValue}",
        _ => string.Empty,
    };

    public bool HasSubText => !string.IsNullOrEmpty(SubText);

    public string MiniTagText => _eval.State switch
    {
        TagCellState.FetchedNew          => "+取得",
        TagCellState.FetchedOverwrite    => "上書",
        TagCellState.FetchedKeptExisting => "候補",
        TagCellState.Edited              => "編集",
        _ => string.Empty,
    };

    public bool HasMiniTag => !string.IsNullOrEmpty(MiniTagText);
    public bool CanAcceptCandidate => !string.IsNullOrWhiteSpace(_eval.PendingCandidateValue);
    public bool CanRevert => _eval.WillWrite || _hasManualEdit;

    public string ToolTipText
    {
        get
        {
            var src = string.IsNullOrWhiteSpace(_sourceLabel) ? "オンライン取得" : _sourceLabel;
            var cur = string.IsNullOrEmpty(_existingValue) ? "(未登録)" : _existingValue;
            return _eval.State switch
            {
                TagCellState.Empty =>
                    $"{FieldLabel}: 未登録\nダブルクリックで直接入力できます。",
                TagCellState.Existing =>
                    string.IsNullOrWhiteSpace(_fetchedValue)
                        ? $"{FieldLabel}: {cur}（登録済み）\nダブルクリックで編集できます。"
                        : $"{FieldLabel}: {cur}（登録済み・{src} の取得値と一致）",
                TagCellState.FetchedNew =>
                    $"{FieldLabel}【新規取得 · {src}】\n既存: (未登録)\n取得値: {_eval.DisplayValue}\n※ 右クリックで既存に戻す / ダブルクリックで編集",
                TagCellState.FetchedOverwrite =>
                    $"{FieldLabel}【取得値で上書き予定 · {src}】\n既存: {cur}\n取得値: {_eval.DisplayValue}\n※ 右クリックで既存に戻す / ダブルクリックで編集",
                TagCellState.FetchedKeptExisting =>
                    $"{FieldLabel}【既存タグを保持中】\n既存: {cur}\n{src} 候補: {_eval.PendingCandidateValue}\n※ 右クリック「取得候補を採用」でこのセルだけ上書きできます",
                TagCellState.Edited =>
                    $"{FieldLabel}【手動編集】\n既存: {cur}\n変更後: {(string.IsNullOrEmpty(_eval.DisplayValue) ? "(空欄・削除)" : _eval.DisplayValue)}\n※ 右クリックで既存に戻せます",
                _ => FieldLabel,
            };
        }
    }

    public ICommand AcceptFetchedCandidateCommand { get; }
    public ICommand RevertCellCommand { get; }

    public void ApplyFetched(string? fetchedValue, string? sourceLabel, bool onlyFillEmpty, bool resetManualEdit)
    {
        _fetchedValue = string.IsNullOrWhiteSpace(fetchedValue) ? null : fetchedValue.Trim();
        _sourceLabel = sourceLabel;
        _onlyFillEmpty = onlyFillEmpty;
        if (resetManualEdit)
        {
            _hasManualEdit = false;
            _manualValue = null;
        }
        Recompute(notifyParent: false);
    }

    public void AcceptFetchedCandidate()
    {
        var candidate = _eval.PendingCandidateValue ?? _fetchedValue;
        if (string.IsNullOrWhiteSpace(candidate)) return;
        _hasManualEdit = true;
        _manualValue = candidate.Trim();
        RecomputeAndNotify();
    }

    public void RevertToExisting()
    {
        if (!CanRevert) return;
        _hasManualEdit = true;
        _manualValue = _existingValue;
        RecomputeAndNotify();
    }

    private void RecomputeAndNotify()
    {
        Recompute(notifyParent: true);
    }

    private void Recompute(bool notifyParent)
    {
        _eval = TagCellEvaluator.Evaluate(_existingValue, _fetchedValue, _manualValue, _hasManualEdit, _onlyFillEmpty);
        OnPropertiesChanged(
            nameof(State), nameof(WillWrite), nameof(PatchValue), nameof(PreviousValue),
            nameof(PendingCandidateValue), nameof(DisplayText), nameof(EditableValue),
            nameof(SubText), nameof(HasSubText), nameof(MiniTagText), nameof(HasMiniTag),
            nameof(CanAcceptCandidate), nameof(CanRevert), nameof(ToolTipText));
        if (notifyParent) _onChanged();
    }
}

/// <summary>Mp3tag 風タグテーブルの 1 トラック行（既存タグ・オンライン取得タグ・手動編集を 1 行で比較編集）</summary>
public sealed class CreditPreviewRowViewModel : ViewModelBase
{
    private readonly Action? _onSelectionOrEditChanged;
    private bool _isSelected;
    private OnlineReleaseCandidate? _release;
    private OnlineTrackCredit? _matchedCredit;

    public LibraryTrack LocalTrack { get; }

    public CreditPreviewRowViewModel(LibraryTrack localTrack, Action? onSelectionOrEditChanged = null)
    {
        LocalTrack = localTrack;
        _onSelectionOrEditChanged = onSelectionOrEditChanged;

        var m = localTrack.Asset.Metadata;
        TitleCell         = new TagCellViewModel("曲名",                 m?.Title,                              OnAnyCellChanged);
        ArtistCell        = new TagCellViewModel("アーティスト",         m?.Artist,                             OnAnyCellChanged);
        AlbumArtistCell   = new TagCellViewModel("アルバムアーティスト", m?.AlbumArtist,                        OnAnyCellChanged);
        AlbumCell         = new TagCellViewModel("アルバム",             m?.Album,                              OnAnyCellChanged);
        YearCell          = new TagCellViewModel("年",                   m?.Year is > 0 ? m.Year.ToString() : null, OnAnyCellChanged);
        GenreCell         = new TagCellViewModel("ジャンル",             m?.Genre,                              OnAnyCellChanged);
        ComposerCell      = new TagCellViewModel("作曲",                 m?.Composer,                           OnAnyCellChanged);
        ArrangerCell      = new TagCellViewModel("編曲",                 m?.Arranger,                           OnAnyCellChanged);
        LyricistCell      = new TagCellViewModel("作詞",                 m?.Lyricist,                           OnAnyCellChanged);
        ConductorCell     = new TagCellViewModel("指揮",                 m?.Conductor,                          OnAnyCellChanged);
        LabelCell         = new TagCellViewModel("レーベル",             m?.Label,                              OnAnyCellChanged);
        CatalogNumberCell = new TagCellViewModel("品番",                 m?.CatalogNumber,                      OnAnyCellChanged);
        GroupingCell      = new TagCellViewModel("作品/グループ",        m?.Grouping,                           OnAnyCellChanged);

        AllCells =
        [
            TitleCell, ArtistCell, AlbumArtistCell, AlbumCell, YearCell, GenreCell,
            ComposerCell, ArrangerCell, LyricistCell, ConductorCell, LabelCell, CatalogNumberCell, GroupingCell,
        ];
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetField(ref _isSelected, value))
                _onSelectionOrEditChanged?.Invoke();
        }
    }

    public string TrackNo => LocalTrack.Asset.Metadata?.TrackNumber is > 0
        ? $"{LocalTrack.Asset.Metadata.DiscNumber ?? 1}-{LocalTrack.Asset.Metadata.TrackNumber:D2}"
        : "-";
    public string FileName => LocalTrack.FileName;
    public string LocalTitle => LocalTrack.Title;

    public TagCellViewModel TitleCell         { get; }
    public TagCellViewModel ArtistCell        { get; }
    public TagCellViewModel AlbumArtistCell   { get; }
    public TagCellViewModel AlbumCell         { get; }
    public TagCellViewModel YearCell          { get; }
    public TagCellViewModel GenreCell         { get; }
    public TagCellViewModel ComposerCell      { get; }
    public TagCellViewModel ArrangerCell      { get; }
    public TagCellViewModel LyricistCell      { get; }
    public TagCellViewModel ConductorCell     { get; }
    public TagCellViewModel LabelCell         { get; }
    public TagCellViewModel CatalogNumberCell { get; }
    public TagCellViewModel GroupingCell      { get; }

    public IReadOnlyList<TagCellViewModel> AllCells { get; }

    public int NewFieldCount       => AllCells.Count(c => c.State == TagCellState.FetchedNew);
    public int OverwriteFieldCount => AllCells.Count(c => c.State == TagCellState.FetchedOverwrite);
    public int EditedFieldCount    => AllCells.Count(c => c.State == TagCellState.Edited);
    public int KeptCandidateCount  => AllCells.Count(c => c.State == TagCellState.FetchedKeptExisting);
    public bool HasChanges         => AllCells.Any(c => c.WillWrite);

    public TagCellState RowStatusKind =>
        EditedFieldCount > 0    ? TagCellState.Edited
      : OverwriteFieldCount > 0 ? TagCellState.FetchedOverwrite
      : NewFieldCount > 0       ? TagCellState.FetchedNew
      : KeptCandidateCount > 0  ? TagCellState.FetchedKeptExisting
      : TagCellState.Existing;

    public string RowStatusText
    {
        get
        {
            var parts = new List<string>();
            if (NewFieldCount > 0)       parts.Add($"+{NewFieldCount}");
            if (OverwriteFieldCount > 0) parts.Add($"上書{OverwriteFieldCount}");
            if (EditedFieldCount > 0)    parts.Add($"編集{EditedFieldCount}");
            if (parts.Count > 0) return string.Join(" ", parts);
            if (KeptCandidateCount > 0) return $"候補{KeptCandidateCount}";
            return _release != null && _matchedCredit == null ? "未一致" : "既存";
        }
    }

    public string ChangesSummary
    {
        get
        {
            var diffs = new List<string>();
            foreach (var c in AllCells)
            {
                if (!c.WillWrite) continue;
                diffs.Add(string.IsNullOrEmpty(c.ExistingValue)
                    ? $"{c.FieldLabel}: +{c.DisplayText}"
                    : $"{c.FieldLabel}: {c.ExistingValue} → {(string.IsNullOrEmpty(c.PatchValue) ? "(削除)" : c.DisplayText)}");
            }
            return diffs.Count > 0 ? string.Join(" / ", diffs) : "変更なし";
        }
    }

    public void ApplyFetchResult(
        OnlineReleaseCandidate? release,
        OnlineTrackCredit? credit,
        bool onlyFillEmpty,
        bool includeTitleAndArtist,
        bool includeAlbumArtist,
        bool resetManualEdits)
    {
        _release = release;
        _matchedCredit = credit;
        var src = release == null ? null : release.Source switch
        {
            CreditLookupSource.MusicBrainz => "MusicBrainz",
            CreditLookupSource.VocaDb      => "VocaDB",
            CreditLookupSource.PastedText  => "貼付テキスト",
            _ => release.Source.ToString(),
        };

        TitleCell.ApplyFetched(includeTitleAndArtist ? credit?.Title : null, src, onlyFillEmpty, resetManualEdits);
        ArtistCell.ApplyFetched(includeTitleAndArtist ? credit?.Artist : null, src, onlyFillEmpty, resetManualEdits);
        AlbumArtistCell.ApplyFetched(includeAlbumArtist ? release?.AlbumArtist : null, src, onlyFillEmpty, resetManualEdits);
        AlbumCell.ApplyFetched(null, src, onlyFillEmpty, resetManualEdits);
        YearCell.ApplyFetched(release?.Year is > 0 ? release.Year.Value.ToString() : null, src, onlyFillEmpty, resetManualEdits);
        GenreCell.ApplyFetched(null, src, onlyFillEmpty, resetManualEdits);
        ComposerCell.ApplyFetched(credit?.Composer, src, onlyFillEmpty, resetManualEdits);
        ArrangerCell.ApplyFetched(credit?.Arranger, src, onlyFillEmpty, resetManualEdits);
        LyricistCell.ApplyFetched(credit?.Lyricist, src, onlyFillEmpty, resetManualEdits);
        ConductorCell.ApplyFetched(credit?.Conductor, src, onlyFillEmpty, resetManualEdits);
        LabelCell.ApplyFetched(release?.Label, src, onlyFillEmpty, resetManualEdits);
        CatalogNumberCell.ApplyFetched(release?.CatalogNumber, src, onlyFillEmpty, resetManualEdits);
        GroupingCell.ApplyFetched(null, src, onlyFillEmpty, resetManualEdits);

        _isSelected = HasChanges;
        NotifyRowSummaryChanged();
    }

    public TagPatch BuildTagPatch()
    {
        int? yearPatch = null;
        if (YearCell.WillWrite && int.TryParse(YearCell.PatchValue, out var parsedYear) && parsedYear is > 0 and <= 9999)
            yearPatch = parsedYear;

        return new TagPatch
        {
            Title         = TitleCell.WillWrite         ? TitleCell.PatchValue         : null,
            Artist        = ArtistCell.WillWrite        ? ArtistCell.PatchValue        : null,
            AlbumArtist   = AlbumArtistCell.WillWrite   ? AlbumArtistCell.PatchValue   : null,
            Album         = AlbumCell.WillWrite         ? AlbumCell.PatchValue         : null,
            Year          = yearPatch,
            Genre         = GenreCell.WillWrite         ? GenreCell.PatchValue         : null,
            Composer      = ComposerCell.WillWrite      ? ComposerCell.PatchValue      : null,
            Arranger      = ArrangerCell.WillWrite      ? ArrangerCell.PatchValue      : null,
            Lyricist      = LyricistCell.WillWrite      ? LyricistCell.PatchValue      : null,
            Conductor     = ConductorCell.WillWrite     ? ConductorCell.PatchValue     : null,
            Label         = LabelCell.WillWrite         ? LabelCell.PatchValue         : null,
            CatalogNumber = CatalogNumberCell.WillWrite ? CatalogNumberCell.PatchValue : null,
            Grouping      = GroupingCell.WillWrite      ? GroupingCell.PatchValue      : null,
        };
    }

    private void OnAnyCellChanged()
    {
        if (HasChanges && !_isSelected)
            _isSelected = true;
        else if (!HasChanges && _isSelected)
            _isSelected = false;

        NotifyRowSummaryChanged();
        _onSelectionOrEditChanged?.Invoke();
    }

    private void NotifyRowSummaryChanged()
    {
        OnPropertiesChanged(
            nameof(IsSelected), nameof(NewFieldCount), nameof(OverwriteFieldCount),
            nameof(EditedFieldCount), nameof(KeptCandidateCount), nameof(HasChanges),
            nameof(RowStatusKind), nameof(RowStatusText), nameof(ChangesSummary));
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
    private readonly Action? _onSelectionChanged;
    private bool _isSelected;
    private string _resultMessage = string.Empty;

    public LibraryTrack Track { get; }

    public LyricsDownloadRowViewModel(LibraryTrack track, Action? onSelectionChanged = null)
    {
        Track = track;
        _onSelectionChanged = onSelectionChanged;
        _isSelected = !track.HasAnyLyrics && !track.IsOffVocal;
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetField(ref _isSelected, value))
                _onSelectionChanged?.Invoke();
        }
    }
    public string ResultMessage { get => _resultMessage; set => SetField(ref _resultMessage, value); }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public string Album => Track.Album;
    public string CurrentState => Track.LyricsFilePath != null
        ? $"外部 ({Path.GetFileName(Track.LyricsFilePath)})"
        : Track.Asset.Metadata?.HasEmbeddedLyrics == true
            ? (Track.Asset.Metadata.HasSyncedLyrics ? "埋込同期歌詞" : "埋込歌詞")
            : Track.IsOffVocal
                ? "インスト / Off Vocal"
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
    private readonly UserPreferences? _preferences;
    private readonly Action? _openLibraryTabCallback;

    private IReadOnlyList<LibraryTrack> _allTracks = [];
    private Dictionary<string, LibraryTrack> _trackByPath = new(PathUtil.Comparer);
    private CancellationTokenSource? _cts;
    private bool _loaded;
    private int _busyCount;
    private bool _suppressCandidateAutoLoad;
    private int _selectedSubTabIndex;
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
    public event EventHandler<string>? StatusReported;
    public event EventHandler<IReadOnlyList<string>>? TracksTagsEdited;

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
        Func<bool>? canStartExclusive = null,
        UserPreferences? preferences = null,
        Action? openLibraryTabCallback = null)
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
        _preferences = preferences;
        _openLibraryTabCallback = openLibraryTabCallback;

        if (preferences != null)
        {
            _preferSyncedLrc = preferences.LyricsPreferSyncedLrc;
            _embedDownloadedLyrics = preferences.LyricsEmbedInAudioFile;
        }

        BackToLibraryCommand = new RelayCommand(() => _openLibraryTabCallback?.Invoke(), () => _openLibraryTabCallback != null);
        ReloadCommand = new AsyncRelayCommand(ReloadAsync, () => !IsBusy);
        StopCommand = new RelayCommand(Stop, () => IsBusy);
        UndoLastTagBatchCommand = new AsyncRelayCommand(UndoLastTagBatchAsync, () => !IsBusy && CanUndoTagEdit);

        SearchMusicBrainzCommand          = new AsyncRelayCommand(() => SearchOnlineAsync(_musicBrainz, "MusicBrainz"), () => !IsBusy && SelectedAlbum != null);
        SearchVocaDbCommand               = new AsyncRelayCommand(() => SearchOnlineAsync(_vocaDb, "VocaDB"), () => !IsBusy && SelectedAlbum != null);
        DownloadSelectedAlbumLyricsCommand = new AsyncRelayCommand(DownloadSelectedAlbumLyricsAsync, () => !IsBusy && SelectedAlbum != null);
        ParsePastedCreditsCommand         = new RelayCommand(ParsePastedCredits, () => !IsBusy && SelectedAlbum != null && !string.IsNullOrWhiteSpace(PastedCreditsText));
        ClearFetchedCreditsCommand        = new RelayCommand(ClearFetchedCredits, () => !IsBusy && (_activeReleaseDetail != null || CreditPreviews.Any(r => r.HasChanges)));
        SelectChangedCreditsCommand       = new RelayCommand(SelectChangedCredits, () => !IsBusy && CreditPreviews.Any(r => r.HasChanges));
        SelectAllCreditsCommand           = new RelayCommand(() => { foreach (var r in CreditPreviews) r.IsSelected = true; NotifyTableSummaryChanged(); }, () => !IsBusy && CreditPreviews.Count > 0);
        ClearCreditSelectionCommand       = new RelayCommand(() => { foreach (var r in CreditPreviews) r.IsSelected = false; NotifyTableSummaryChanged(); }, () => !IsBusy && CreditPreviews.Count > 0);
        ApplyCreditsCommand               = new AsyncRelayCommand(ApplyCreditsAsync, () => !IsBusy && CreditPreviews.Any(r => r.IsSelected && r.HasChanges));

        DetectVariantsCommand    = new RelayCommand(RefreshVariants, () => !IsBusy);
        ApplyVariantsCommand     = new AsyncRelayCommand(ApplyVariantsAsync, () => !IsBusy && VariantRows.Any(r => r.IsSelected));
        SelectAllVariantsCommand = new RelayCommand(() => { foreach (var r in VariantRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearVariantsCommand     = new RelayCommand(() => { foreach (var r in VariantRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });

        ApplyAlbumArtistsCommand     = new AsyncRelayCommand(ApplyAlbumArtistsAsync, () => !IsBusy && AlbumArtistRows.Any(r => r.IsSelected));
        SelectAllAlbumArtistsCommand = new RelayCommand(() => { foreach (var r in AlbumArtistRows) r.IsSelected = true; CommandManager.InvalidateRequerySuggested(); });
        ClearAlbumArtistsCommand     = new RelayCommand(() => { foreach (var r in AlbumArtistRows) r.IsSelected = false; CommandManager.InvalidateRequerySuggested(); });

        DownloadLyricsCommand    = new AsyncRelayCommand(DownloadLyricsAsync, () => !IsBusy && LyricsRows.Any(r => r.IsSelected));
        SelectAllLyricsCommand   = new RelayCommand(() => { foreach (var r in LyricsRows) r.IsSelected = true; NotifyLyricsSelectionChanged(); });
        ClearLyricsCommand       = new RelayCommand(() => { foreach (var r in LyricsRows) r.IsSelected = false; NotifyLyricsSelectionChanged(); });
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
    public int SelectedSubTabIndex { get => _selectedSubTabIndex; set => SetField(ref _selectedSubTabIndex, value); }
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
                _activeReleaseDetail = null;
                LoadAlbumRowsForSelectedAlbum();
                OnPropertyChanged(nameof(SelectedAlbumLyricsButtonText));
                NotifyTableSummaryChanged();
            }
        }
    }

    public string SelectedAlbumLyricsButtonText => SelectedAlbum switch
    {
        null => "このアルバムの歌詞をDL",
        { MissingLyricsTracks: > 0 } a => $"このアルバムの歌詞をDL（未取得 {a.MissingLyricsTracks} 曲）",
        _ => "このアルバムの歌詞をDL（取得済）",
    };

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

    public bool OnlyFillEmpty { get => _onlyFillEmpty; set { if (SetField(ref _onlyFillEmpty, value)) RebuildCreditPreview(resetManualEdits: false); } }
    public bool IncludeTitleAndArtist { get => _includeTitleAndArtist; set { if (SetField(ref _includeTitleAndArtist, value)) RebuildCreditPreview(resetManualEdits: false); } }
    public bool IncludeAlbumArtist { get => _includeAlbumArtist; set { if (SetField(ref _includeAlbumArtist, value)) RebuildCreditPreview(resetManualEdits: false); } }
    public bool DownloadCoverArt { get => _downloadCoverArt; set => SetField(ref _downloadCoverArt, value); }

    public bool HasFetchedRelease => _activeReleaseDetail != null;

    public string FetchedSourceSummary => _activeReleaseDetail == null
        ? "既存タグを表示中（オンライン検索・テキスト貼付で取得タグを重ねて比較できます）"
        : $"取得タグを重ね表示中: {_activeReleaseDetail.DisplaySummary}";

    public string TableSummaryText
    {
        get
        {
            if (CreditPreviews.Count == 0)
                return "対象アルバムを選ぶと全曲のタグがテーブル表示されます";

            int total = CreditPreviews.Count;
            int writableRows = CreditPreviews.Count(r => r.IsSelected && r.HasChanges);
            int newCells = CreditPreviews.Sum(r => r.NewFieldCount);
            int owCells  = CreditPreviews.Sum(r => r.OverwriteFieldCount);
            int edCells  = CreditPreviews.Sum(r => r.EditedFieldCount);
            int keptCells = CreditPreviews.Sum(r => r.KeptCandidateCount);

            var details = new List<string>();
            if (newCells > 0)  details.Add($"新規 +{newCells}");
            if (owCells > 0)   details.Add($"上書 {owCells}");
            if (edCells > 0)   details.Add($"手動 {edCells}");
            if (keptCells > 0) details.Add($"既存保持候補 {keptCells}");

            return details.Count > 0
                ? $"全 {total} 曲 · 書込対象 {writableRows} 曲（{string.Join(" / ", details)}）"
                : $"全 {total} 曲 · 既存タグを表示中（セルをダブルクリックで直接編集できます）";
        }
    }

    public string ApplyCreditsButtonText
    {
        get
        {
            int count = CreditPreviews.Count(r => r.IsSelected && r.HasChanges);
            return count > 0
                ? $"チェックした {count} 曲へタグを書き込み"
                : "チェックした曲へタグを書き込み";
        }
    }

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
    public bool PreferSyncedLrc
    {
        get => _preferSyncedLrc;
        set
        {
            if (SetField(ref _preferSyncedLrc, value) && _preferences != null)
            {
                _preferences.LyricsPreferSyncedLrc = value;
                _preferences.Save();
            }
        }
    }
    public bool EmbedDownloadedLyrics
    {
        get => _embedDownloadedLyrics;
        set
        {
            if (SetField(ref _embedDownloadedLyrics, value) && _preferences != null)
            {
                _preferences.LyricsEmbedInAudioFile = value;
                _preferences.Save();
            }
        }
    }

    public string DownloadLyricsButtonText
    {
        get
        {
            int count = LyricsRows.Count(r => r.IsSelected);
            return count > 0
                ? $"チェックした {count:N0} 曲の歌詞をダウンロード"
                : "チェックした曲の歌詞をダウンロード";
        }
    }

    // コマンド
    public ICommand BackToLibraryCommand { get; }
    public ICommand ReloadCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand UndoLastTagBatchCommand { get; }
    public ICommand SearchMusicBrainzCommand { get; }
    public ICommand SearchVocaDbCommand { get; }
    public ICommand DownloadSelectedAlbumLyricsCommand { get; }
    public ICommand ParsePastedCreditsCommand { get; }
    public ICommand ClearFetchedCreditsCommand { get; }
    public ICommand SelectChangedCreditsCommand { get; }
    public ICommand SelectAllCreditsCommand { get; }
    public ICommand ClearCreditSelectionCommand { get; }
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

    /// <summary>ライブラリで選んだ曲・アルバムを対象にタグ整備タブを開き、目的のサブタブ／操作へ直行する</summary>
    public async Task FocusTracksAsync(IReadOnlyList<LibraryTrack> tracks, TagManagerOpenAction action = TagManagerOpenAction.TagTable)
    {
        await EnsureLoadedAsync();
        if (tracks.Count == 0)
        {
            SelectedSubTabIndex = action == TagManagerOpenAction.Lyrics
                ? (int)TagManagerSubTab.LyricsDownload
                : (int)TagManagerSubTab.TagTable;
            return;
        }

        var pathSet = tracks.Select(t => t.CurrentPath).ToHashSet(PathUtil.Comparer);
        var albumFolders = tracks.Select(t => LibraryService.AlbumFolderOf(t.CurrentPath)).ToHashSet(PathUtil.Comparer);
        var match = Albums.FirstOrDefault(a => a.Tracks.Any(t => pathSet.Contains(t.CurrentPath)))
                    ?? Albums.FirstOrDefault(a => albumFolders.Contains(a.AlbumDirectory));

        if (action == TagManagerOpenAction.Lyrics)
        {
            SelectedSubTabIndex = (int)TagManagerSubTab.LyricsDownload;
            if (match != null) SelectedAlbum = match;

            if (OnlyMissingLyrics && tracks.All(t => t.HasAnyLyrics))
                OnlyMissingLyrics = false;

            var distinctAlbums = tracks.Select(t => t.Album)
                .Where(a => !string.IsNullOrWhiteSpace(a) && a != "Unknown")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (distinctAlbums.Count == 1)
            {
                LyricsSearch = match?.AlbumName ?? distinctAlbums[0];
            }
            else
            {
                // 複数アルバム選択時は検索欄をクリアし、対象曲を先頭に並べてチェックする
                LyricsSearch = string.Empty;
                RefreshLyricsList();
            }

            var selectedList = new List<LyricsDownloadRowViewModel>();
            var othersList = new List<LyricsDownloadRowViewModel>();
            foreach (var row in LyricsRows)
            {
                bool hit = pathSet.Contains(row.Track.CurrentPath);
                row.IsSelected = hit && (!row.Track.HasAnyLyrics || !OnlyMissingLyrics) && !row.Track.IsOffVocal;
                if (hit) selectedList.Add(row);
                else othersList.Add(row);
            }
            if (distinctAlbums.Count > 1 && selectedList.Count > 0)
            {
                LyricsRows.Clear();
                foreach (var r in selectedList) LyricsRows.Add(r);
                foreach (var r in othersList) LyricsRows.Add(r);
            }
            NotifyLyricsSelectionChanged();

            int checkedCount = LyricsRows.Count(r => r.IsSelected);
            StatusText = distinctAlbums.Count > 1
                ? $"ライブラリから {distinctAlbums.Count:N0} アルバムの歌詞ダウンロードを開きました（対象 {checkedCount:N0} 曲を選択中）"
                : match != null
                    ? $"ライブラリから歌詞ダウンロードを開きました: {match.AlbumName}"
                    : "ライブラリから歌詞ダウンロードを開きました";
            return;
        }

        SelectedSubTabIndex = (int)TagManagerSubTab.TagTable;
        if (match != null)
        {
            SelectedAlbum = match;
            StatusText = $"ライブラリから開きました: {match.AlbumName}";
            if (action == TagManagerOpenAction.SearchMusicBrainz)
                await SearchOnlineAsync(_musicBrainz, "MusicBrainz");
            else if (action == TagManagerOpenAction.SearchVocaDb)
                await SearchOnlineAsync(_vocaDb, "VocaDB");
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

            int missingLyrics = _allTracks.Count(t => t.Exists && !t.HasAnyLyrics && !t.IsOffVocal);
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
        var prevKey = SelectedAlbum?.AlbumKey;
        var prevDir = SelectedAlbum?.AlbumDirectory;
        Albums.Clear();

        // ライブラリタブと同じアルバムまとめ方（Disc 1 / CD2 フォルダ統合）に揃える
        var groups = LibraryService.GroupByAlbum(_allTracks.Where(t => t.Exists))
            .Select(album =>
            {
                var list = album.OrderedTracks;
                var art = list.Select(t => t.Asset.Metadata?.AlbumArtist ?? t.Asset.Metadata?.Artist)
                              .FirstOrDefault(a => !string.IsNullOrWhiteSpace(a) && !TagCleanupService.IsVariousMarker(a)) ?? string.Empty;
                var cat = list.Select(t => t.Asset.Metadata?.CatalogNumber).FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)) ?? string.Empty;
                int missingCredits = list.Count(t => string.IsNullOrWhiteSpace(t.Asset.Metadata?.Composer)
                                                  && string.IsNullOrWhiteSpace(t.Asset.Metadata?.Arranger));
                return new AlbumPickItem
                {
                    AlbumKey            = album.Key,
                    AlbumDirectory      = album.Folder,
                    AlbumName           = string.IsNullOrWhiteSpace(album.Album) ? "(不明)" : album.Album,
                    ArtistHint          = art,
                    CatalogHint         = cat,
                    Tracks              = list,
                    MissingCreditTracks = missingCredits,
                    MissingLyricsTracks = album.MissingLyricsTrackCount,
                };
            })
            .OrderByDescending(a => a.MissingCreditTracks > 0)
            .ThenBy(a => a.AlbumName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var a in groups) Albums.Add(a);
        SelectedAlbum = (prevKey != null ? Albums.FirstOrDefault(a => string.Equals(a.AlbumKey, prevKey, StringComparison.OrdinalIgnoreCase)) : null)
                        ?? (prevDir != null ? Albums.FirstOrDefault(a => PathUtil.PathEquals(a.AlbumDirectory, prevDir)) : null)
                        ?? Albums.FirstOrDefault();
    }

    // ==================== 1. タグ一覧・編集 & クレジット取得 ====================

    private void LoadAlbumRowsForSelectedAlbum()
    {
        CreditPreviews.Clear();
        if (SelectedAlbum == null) return;

        var ordered = SelectedAlbum.Tracks
            .OrderBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
            .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? int.MaxValue)
            .ThenBy(t => t.FileName, StringComparer.OrdinalIgnoreCase);

        foreach (var track in ordered)
            CreditPreviews.Add(new CreditPreviewRowViewModel(track, NotifyTableSummaryChanged));
    }

    private void NotifyTableSummaryChanged()
    {
        OnPropertiesChanged(
            nameof(HasFetchedRelease),
            nameof(FetchedSourceSummary),
            nameof(TableSummaryText),
            nameof(ApplyCreditsButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void ClearFetchedCredits()
    {
        _activeReleaseDetail = null;
        ReleaseCandidates.Clear();
        _suppressCandidateAutoLoad = true;
        try { SelectedCandidate = null; }
        finally { _suppressCandidateAutoLoad = false; }

        LoadAlbumRowsForSelectedAlbum();
        NotifyTableSummaryChanged();
        StatusText = "取得結果および未保存の編集をクリアし、既存タグのみ表示に戻しました。";
    }

    private void SelectChangedCredits()
    {
        foreach (var r in CreditPreviews)
            r.IsSelected = r.HasChanges;
        NotifyTableSummaryChanged();
    }

    private async Task SearchOnlineAsync(IMusicMetadataClient client, string sourceName)
    {
        if (SelectedAlbum == null) return;
        var cts = ReplaceCts();
        BeginBusy();
        StatusText = $"{sourceName} で「{SearchAlbum}」を検索中...";
        _reportActivity?.Invoke(StatusText, 0, 1, true);
        ReleaseCandidates.Clear();
        _activeReleaseDetail = null;
        RebuildCreditPreview(resetManualEdits: false);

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
            RebuildCreditPreview(resetManualEdits: true);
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
            RebuildCreditPreview(resetManualEdits: true);
            var withChanges = CreditPreviews.Count(p => p.HasChanges);
            var withCandidates = CreditPreviews.Count(p => p.KeptCandidateCount > 0);
            StatusText = $"詳細取得完了（{_activeReleaseDetail.Tracks.Count} 曲）: {withChanges} 曲に書き込み可能なタグがあります"
                + (withCandidates > 0 ? $"（ほか {withCandidates} 曲に既存保持中の候補あり）" : "。");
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
        RebuildCreditPreview(resetManualEdits: true);
        var withChanges = CreditPreviews.Count(p => p.HasChanges);
        StatusText = $"テキスト解析完了: {parsed.Tracks.Count} トラック分のクレジットを抽出し、{withChanges} 曲に差分があります。";
    }

    private void RebuildCreditPreview(bool resetManualEdits = false)
    {
        if (SelectedAlbum == null)
        {
            CreditPreviews.Clear();
            NotifyTableSummaryChanged();
            return;
        }

        if (CreditPreviews.Count != SelectedAlbum.Tracks.Count)
            LoadAlbumRowsForSelectedAlbum();

        if (_activeReleaseDetail == null)
        {
            foreach (var row in CreditPreviews)
                row.ApplyFetchResult(null, null, OnlyFillEmpty, IncludeTitleAndArtist, IncludeAlbumArtist, resetManualEdits);
            NotifyTableSummaryChanged();
            return;
        }

        var previews = MetadataEnrichmentService.BuildCreditPreview(
            SelectedAlbum.Tracks,
            _activeReleaseDetail,
            onlyFillEmpty: OnlyFillEmpty,
            includeTitleAndArtist: IncludeTitleAndArtist,
            includeAlbumArtist: IncludeAlbumArtist);

        var matchedByPath = previews.ToDictionary(p => p.LocalTrack.CurrentPath, p => p.MatchedCredit, PathUtil.Comparer);
        foreach (var row in CreditPreviews)
        {
            matchedByPath.TryGetValue(row.LocalTrack.CurrentPath, out var credit);
            row.ApplyFetchResult(_activeReleaseDetail, credit, OnlyFillEmpty, IncludeTitleAndArtist, IncludeAlbumArtist, resetManualEdits);
        }

        NotifyTableSummaryChanged();
    }

    private async Task ApplyCreditsAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selectedRows = CreditPreviews.Where(r => r.IsSelected && r.HasChanges).ToList();
        var targets = selectedRows
            .Select(r => (r.LocalTrack.Asset, r.LocalTrack.CurrentPath, r.BuildTagPatch()))
            .Where(t => t.Item3.HasAnyTagField)
            .ToList();
        if (targets.Count == 0 || SelectedAlbum == null) return;

        int newCnt = selectedRows.Sum(r => r.NewFieldCount);
        int owCnt  = selectedRows.Sum(r => r.OverwriteFieldCount);
        int edCnt  = selectedRows.Sum(r => r.EditedFieldCount);

        if ((_preferences?.ConfirmBeforeTagWrite ?? true) && !Dialogs.Confirm(
            $"アルバム「{SelectedAlbum.AlbumName}」の {targets.Count:N0} 曲へテーブルの変更内容を書き込みます。\n" +
            $"内訳: 新規取得 +{newCnt} 項目 / 上書き {owCnt} 項目 / 手動編集 {edCnt} 項目\n" +
            "※ 変更前のタグは保存されるため、直前の変更は「元に戻す (Undo)」で復元できます。",
            "タグ一括書き込みの確認"))
            return;

        var editedPaths = targets.Select(t => t.CurrentPath).ToList();
        var cts = ReplaceCts();
        BeginBusy();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                StatusText = $"タグ書き込み中... {p.Done}/{p.Total} ({p.FileName})";
                _reportActivity?.Invoke(StatusText, p.Done, p.Total, p.Total <= 0);
            });

            // テーブル上で確定済みの差分フィールドのみを Patch に詰めているため onlyFillEmpty: false で正確に反映
            var res = await _enrichmentService.ApplyPatchesAsync(
                targets,
                $"タグテーブル編集 ({SelectedAlbum.AlbumName})",
                onlyFillEmpty: false,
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
            if (res.UpdatedTracks > 0) TracksTagsEdited?.Invoke(this, editedPaths);
            var head = res.Messages.FirstOrDefault() ?? "タグ書き込み完了";
            StatusText = head + (savedCover != null ? $" ／ ジャケット保存: {Path.GetFileName(savedCover)}" : "");
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            StatusText = "タグ書き込みを中断しました。";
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

        if ((_preferences?.ConfirmBeforeTagWrite ?? true) && !Dialogs.Confirm(
            $"{selected.Count:N0} グループの表記揺れ（計 {targets.Count:N0} 曲の {field} タグ）を一括統一します。\n" +
            (SaveToMappingsJson && field is TagFieldKind.Artist or TagFieldKind.AlbumArtist
                ? "※ 同じ置換ルールを mappings.json にも保存します。\n" : "") +
            "※ 変更前のタグは保存されるため「元に戻す」で復元できます。",
            "表記揺れ一括統一の確認"))
            return;

        var editedPaths = targets.Select(t => t.CurrentPath).ToList();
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
            if (res.UpdatedTracks > 0) TracksTagsEdited?.Invoke(this, editedPaths);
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

        if ((_preferences?.ConfirmBeforeTagWrite ?? true) && !Dialogs.Confirm(
            $"{selected.Count:N0} アルバム（計 {targets.Count:N0} 曲）の AlbumArtist タグを一括統一します。\n" +
            "※ アルバム内の分裂表示や Various Artists 乱立を解消します（変更前は Undo 可能）。",
            "AlbumArtist 一括整理の確認"))
            return;

        var editedPaths = targets.Select(t => t.CurrentPath).ToList();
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
            if (res.UpdatedTracks > 0) TracksTagsEdited?.Invoke(this, editedPaths);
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

    private void NotifyLyricsSelectionChanged()
    {
        OnPropertyChanged(nameof(DownloadLyricsButtonText));
        CommandManager.InvalidateRequerySuggested();
    }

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
            LyricsRows.Add(new LyricsDownloadRowViewModel(t, NotifyLyricsSelectionChanged));
        NotifyLyricsSelectionChanged();
    }

    private async Task DownloadSelectedAlbumLyricsAsync()
    {
        if (SelectedAlbum == null) return;
        var summary = await DownloadLyricsForTracksAsync(
            SelectedAlbum.Tracks,
            sourceDescription: SelectedAlbum.AlbumName,
            skipExisting: true,
            confirm: false);
        if (summary != null && _loaded)
            await ReloadAsync();
    }

    /// <summary>
    /// ライブラリ（アルバム一覧・右ペイン）やタグ整備タブから指定曲・アルバムの歌詞を LRCLIB より直接ダウンロードする。
    /// </summary>
    public async Task<string?> DownloadLyricsForTracksAsync(
        IReadOnlyList<LibraryTrack> rawTracks,
        string? sourceDescription = null,
        bool skipExisting = true,
        bool confirm = false)
    {
        if (IsBusy) return null;
        if (_canStartExclusive != null && !_canStartExclusive()) return null;

        var existing = rawTracks.Where(t => t.Exists).ToList();
        if (existing.Count == 0)
        {
            const string msg = "歌詞をダウンロードできるファイルが見つかりませんでした。";
            StatusText = msg;
            StatusReported?.Invoke(this, msg);
            return msg;
        }

        var targets = existing
            .Where(t => !t.IsOffVocal && (!skipExisting || !t.HasAnyLyrics))
            .ToList();

        if (targets.Count == 0)
        {
            var msg = existing.All(t => t.IsOffVocal)
                ? "対象はインスト / Off Vocal 曲のみのため歌詞ダウンロードをスキップしました。"
                : string.IsNullOrWhiteSpace(sourceDescription)
                    ? "対象曲はすでにすべて歌詞があります。"
                    : $"「{sourceDescription}」はすでにすべてのボーカル曲に歌詞があります。";
            StatusText = msg;
            StatusReported?.Invoke(this, msg);
            return msg;
        }

        var prefix = string.IsNullOrWhiteSpace(sourceDescription) ? "" : $"「{sourceDescription}」の";
        bool askLyrics = (confirm && (_preferences?.ConfirmBeforeLyricsDownload ?? true))
            || (EmbedDownloadedLyrics && (_preferences?.ConfirmBeforeTagWrite ?? true));
        if (askLyrics)
        {
            if (!Dialogs.Confirm(
                $"{prefix}未取得 {targets.Count:N0} 曲の歌詞を LRCLIB から自動ダウンロードします。\n" +
                $"保存形式: {(PreferSyncedLrc ? "同期歌詞 (.lrc) 優先、なければ .txt" : "テキスト歌詞 (.txt)")}（既存ファイルは上書きしません）" +
                (EmbedDownloadedLyrics ? "\n※ 音声ファイルへの埋め込みも行います（Undo 対応）。" : ""),
                "歌詞自動ダウンロードの確認"))
                return null;
        }

        var cts = ReplaceCts();
        BeginBusy();
        try
        {
            var prog = new Progress<(int Done, int Total, string FileName)>(p =>
            {
                StatusText = $"{prefix}歌詞ダウンロード中... {p.Done:N0}/{p.Total:N0} ({p.FileName})";
                _reportActivity?.Invoke(StatusText, p.Done, p.Total, p.Total <= 0);
            });

            var res = await _enrichmentService.DownloadLyricsBatchAsync(
                targets,
                _lrclib,
                skipIfAlreadyHasLyrics: skipExisting,
                preferSyncedLrc: PreferSyncedLrc,
                alsoEmbedInAudioFile: EmbedDownloadedLyrics,
                progress: prog,
                cancellationToken: cts.Token);

            var summary = $"{prefix}歌詞ダウンロード完了: 同期(.lrc) {res.DownloadedSynced:N0} / テキスト(.txt) {res.DownloadedPlain:N0} / 未発見 {res.NotFound:N0}"
                + (res.Skipped > 0 ? $" / スキップ {res.Skipped:N0}" : "")
                + (res.Failed > 0 ? $" / エラー {res.Failed:N0}" : "");

            _appendLogs([res.Failed > 0 ? LogEntry.Warn(summary) : LogEntry.Ok(summary)]);
            NotifyTagHistoryChanged();
            MarkDirty();
            await _reloadLibraryCallback();
            if (EmbedDownloadedLyrics && (res.DownloadedSynced + res.DownloadedPlain) > 0)
            {
                var embeddedPaths = res.Items.Where(i => i.Success).Select(i => i.AudioPath).ToList();
                if (embeddedPaths.Count > 0) TracksTagsEdited?.Invoke(this, embeddedPaths);
            }
            StatusText = summary;
            StatusReported?.Invoke(this, summary);
            return summary;
        }
        catch (OperationCanceledException)
        {
            NotifyTagHistoryChanged();
            const string msg = "歌詞ダウンロードを中断しました。";
            StatusText = msg;
            StatusReported?.Invoke(this, msg);
            return msg;
        }
        catch (Exception ex)
        {
            var msg = $"歌詞ダウンロードエラー: {ex.Message}";
            StatusText = msg;
            StatusReported?.Invoke(this, msg);
            return msg;
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private async Task DownloadLyricsAsync()
    {
        if (_canStartExclusive != null && !_canStartExclusive()) return;
        var selectedRows = LyricsRows.Where(r => r.IsSelected).ToList();
        if (selectedRows.Count == 0) return;

        bool ask = (_preferences?.ConfirmBeforeLyricsDownload ?? true)
            || (EmbedDownloadedLyrics && (_preferences?.ConfirmBeforeTagWrite ?? true));
        if (ask && !Dialogs.Confirm(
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
            if (EmbedDownloadedLyrics && (res.DownloadedSynced + res.DownloadedPlain) > 0)
            {
                var embeddedPaths = res.Items.Where(i => i.Success).Select(i => i.AudioPath).ToList();
                if (embeddedPaths.Count > 0) TracksTagsEdited?.Invoke(this, embeddedPaths);
            }
            StatusText = summary;
            StatusReported?.Invoke(this, summary);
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
        if ((_preferences?.ConfirmBeforeTagWrite ?? true) && !Dialogs.Confirm("直前に行ったタグの一括変更を元に戻しますか？", "タグ変更の取り消し"))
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
            if (res.RestoredTracks > 0) TracksTagsEdited?.Invoke(this, []);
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
