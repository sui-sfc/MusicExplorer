using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.Converters;
using MusicExplorer.Presentation.Services;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Presentation.ViewModels;

public sealed record FacetChoice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>ライブラリグリッドの 1 枚（楽曲カード）</summary>
public sealed class LibraryItemViewModel : ViewModelBase
{
    private readonly Func<int> _decodeWidth;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;
    private bool _isSelected;
    private Domain.Entities.DevicePresence _devicePresence;

    /// <summary>曲（アルバム表示ではジャケット・代表に使う曲）</summary>
    public LibraryTrack Track { get; }

    /// <summary>アルバム表示のときのアルバム（曲表示では null）</summary>
    public LibraryAlbum? Album { get; }
    public bool IsAlbum => Album != null;

    public LibraryItemViewModel(LibraryTrack track, Func<int> decodeWidth, Domain.Entities.DevicePresence? devicePresence = null)
    {
        Track = track;
        _decodeWidth = decodeWidth;
        _devicePresence = devicePresence ?? Domain.Entities.DevicePresence.Empty;
    }

    public LibraryItemViewModel(LibraryAlbum album, Func<int> decodeWidth, Domain.Entities.DevicePresence? devicePresence = null)
        : this(album.Representative, decodeWidth, devicePresence)
    {
        Album = album;
    }

    /// <summary>この項目の曲（アルバムなら収録曲すべて）</summary>
    public IReadOnlyList<LibraryTrack> Tracks => Album?.OrderedTracks ?? [Track];

    public Domain.Entities.DevicePresence DevicePresence => _devicePresence;
    public DeviceSyncStatus DeviceSyncStatus => _devicePresence.SyncStatus;
    public bool IsTransferredOnDevice => _devicePresence.IsTransferred;
    public bool IsNeedsUpdateOnDevice => _devicePresence.NeedsUpdate;
    public bool IsPartiallyTransferredOnDevice => _devicePresence.IsPartiallyTransferred;
    public bool IsDuplicatedOnDevice => _devicePresence.IsDuplicatedAcrossStorages;
    public string DeviceBadgeText => _devicePresence.BadgeText;

    public string Title => Album?.Album ?? Track.Title;
    public string FileName => Track.FileName;
    public string CurrentPath => Track.CurrentPath;
    public bool Exists => Album?.AnyExists ?? Track.Exists;
    public AudioQualityTier QualityTier => Album?.BestQuality ?? Track.QualityTier;

    public string QualityBadge
    {
        get
        {
            var t = Album?.Tracks.OrderBy(x => x.QualityTier).First() ?? Track;
            return t.QualityTier switch
            {
                AudioQualityTier.Dsd      => t.Spec,
                AudioQualityTier.HiRes    => $"HI-RES {t.Format}",
                AudioQualityTier.Lossless => t.Format,
                _                         => t.Format,
            };
        }
    }

    public int LyricsCount => Album != null ? Album.LyricsTrackCount : (Track.HasAnyLyrics ? 1 : 0);
    public int VocalTrackCount => Album != null ? Album.VocalTrackCount : (Track.Exists && !Track.IsOffVocal ? 1 : 0);
    public int MissingLyricsCount => Album != null ? Album.MissingLyricsTrackCount : (Track.Exists && !Track.HasAnyLyrics && !Track.IsOffVocal ? 1 : 0);
    public bool HasMissingLyricsForDownload => MissingLyricsCount > 0;
    public bool HasAllVocalLyrics => Album != null ? Album.HasAllVocalLyrics : (Track.Exists && !Track.IsOffVocal && Track.HasAnyLyrics);

    public string LyricsDownloadTooltip => Album != null
        ? $"このアルバムの未取得 {MissingLyricsCount:N0} 曲の歌詞を LRCLIB から直接ダウンロード"
        : "この曲の歌詞を LRCLIB から直接ダウンロード";

    public string Caption => Album != null
        ? Album.AlbumArtist + (Album.Year is > 0 ? $" · {Album.Year}" : "")
        : $"{Track.AlbumArtist} — {Track.Album}";

    public string SubCaption
    {
        get
        {
            if (Album != null)
            {
                var baseText = $"{Album.Tracks.Count:N0} 曲 · {AudioFormats.FormatTotalDuration(Album.TotalSeconds)}";
                if (Album.LyricsTrackCount > 0)
                    return $"{baseText} · 歌詞 {Album.LyricsTrackCount:N0}/{Album.Tracks.Count:N0}";
                if (Album.MissingLyricsTrackCount > 0)
                    return $"{baseText} · 歌詞なし";
                return baseText;
            }
            var badges = new List<string> { Track.Spec };
            if (Track.HasSyncedLyrics) badges.Add("LRC");
            else if (Track.HasAnyLyrics) badges.Add("歌詞");
            if (Track.HasCueSheet) badges.Add("CUE");
            return string.Join(" · ", badges);
        }
    }

    public string Stars => Album == null && Track.Rating > 0 ? new string('★', Track.Rating) : string.Empty;

    public string Tooltip => Album != null
        ? $"{Album.Album}\n{Album.AlbumArtist}\n{Album.Tracks.Count:N0} 曲 · 歌詞 {Album.LyricsTrackCount:N0}/{Album.Tracks.Count:N0}（ダブルクリックで再生・Ctrl/Shift クリックで複数選択・右クリックで操作）"
        + (IsTransferredOnDevice ? $"\nプレイヤー: {_devicePresence.DetailText}" : "")
        + $"\n{Album.Folder}"
        : $"{Track.Title}\n{Track.AlbumArtist} / {Track.Album}\n{Track.Format} {Track.Spec}"
        + (Track.HasSyncedLyrics ? " · 同期歌詞" : Track.HasAnyLyrics ? " · 歌詞あり" : " · 歌詞なし")
        + (IsTransferredOnDevice ? $"\nプレイヤー: {_devicePresence.DetailText}" : "")
        + $"\n{Track.CurrentPath}";

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested)
            {
                _thumbnailRequested = true;
                _ = LoadThumbnailAsync();
            }
            return _thumbnail;
        }
        private set => SetField(ref _thumbnail, value);
    }

    private async Task LoadThumbnailAsync()
    {
        if (!Track.Exists) return;
        var img = await ArtworkLoader.LoadAsync(Track.CurrentPath, Track.CoverImagePath, _decodeWidth());
        if (img != null) Thumbnail = img;
    }
}

/// <summary>ライブラリの「タグ編集」の 1 項目（複数曲を選んだときに値が違えば空欄で「複数の値」と表示）</summary>
public sealed class TagEditField : ViewModelBase
{
    private string _value;

    public TagEditField(string key, string label, string? original, bool isMixed, bool isEnabled = true)
    {
        Key = key;
        Label = label;
        Original = original ?? "";
        IsMixed = isMixed;
        IsEnabled = isEnabled;
        _value = Original;
    }

    public string Key { get; }
    public string Label { get; }
    public string Original { get; }
    public bool IsMixed { get; }
    public bool IsEnabled { get; }
    public string Placeholder => IsMixed ? "（複数の値。入力するとすべてに設定）" : "";

    public string Value
    {
        get => _value;
        set
        {
            if (SetField(ref _value, value))
            {
                OnPropertyChanged(nameof(IsChanged));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// <summary>変更あり（複数の値で空欄のままなら変更なし）</summary>
    public bool IsChanged => IsEnabled && !string.Equals(_value.Trim(), Original.Trim(), StringComparison.Ordinal)
                             && !(IsMixed && string.IsNullOrWhiteSpace(_value));

    public void Revert() => Value = Original;
}

/// <summary>右ペイン「収録曲リスト」の 1 曲（チェック選択・単曲フォーカス・DAP 転送バッジ表示対応）</summary>
public sealed class AlbumTrackRowViewModel : ViewModelBase
{
    private readonly Action _onCheckedChanged;
    private bool _isChecked;

    public AlbumTrackRowViewModel(
        LibraryTrack track,
        Domain.Entities.DevicePresence devicePresence,
        bool isMultiDisc,
        Action onCheckedChanged)
    {
        Track = track;
        DevicePresence = devicePresence;
        _onCheckedChanged = onCheckedChanged;
        var m = track.Asset.Metadata;
        TrackNo = m?.TrackNumber is > 0
            ? (isMultiDisc && m.DiscNumber is > 0 ? $"{m.DiscNumber}-{m.TrackNumber:D2}" : $"{m.TrackNumber:D2}")
            : "--";
    }

    public LibraryTrack Track { get; }
    public Domain.Entities.DevicePresence DevicePresence { get; }
    public string TrackNo { get; }
    public string Title => Track.Title;
    public string Artist => Track.Artist;
    public bool Exists => Track.Exists;
    public bool HasLyrics => Track.HasAnyLyrics;
    public bool HasSyncedLyrics => Track.HasSyncedLyrics;
    public bool IsMissingVocalLyrics => Track.Exists && !Track.HasAnyLyrics && !Track.IsOffVocal;
    public string LyricsBadgeText => Track.HasSyncedLyrics ? "LRC" : Track.HasAnyLyrics ? "歌詞" : string.Empty;
    public string DurationText => (Track.Asset.Metadata?.DurationSeconds ?? 0) > 0
        ? AudioFormats.FormatDuration(Track.Asset.Metadata!.DurationSeconds)
        : "";
    public string SpecText => $"{Track.Format} · {Track.Spec}";
    public DeviceSyncStatus DeviceSyncStatus => DevicePresence.SyncStatus;
    public bool IsTransferredOnDevice => DevicePresence.IsTransferred;
    public bool IsNeedsUpdateOnDevice => DevicePresence.NeedsUpdate;
    public bool IsDuplicatedOnDevice => DevicePresence.IsDuplicatedAcrossStorages;
    public string DeviceBadgeText => DevicePresence.BadgeText;

    public string Tooltip =>
        $"{TrackNo}  {Track.Title}\n{Track.Artist} / {Track.Album}\n{Track.Format} {Track.Spec}"
        + (Track.HasSyncedLyrics ? " · 同期歌詞" : Track.HasAnyLyrics ? " · 歌詞あり" : Track.IsOffVocal ? " · Off Vocal / Inst" : " · 歌詞なし")
        + (IsTransferredOnDevice ? $"\nプレイヤー: {DevicePresence.DetailText}" : "")
        + $"\n{Track.CurrentPath}";

    public bool IsChecked
    {
        get => _isChecked;
        set
        {
            if (SetField(ref _isChecked, value))
                _onCheckedChanged();
        }
    }

    internal void SetCheckedSilent(bool value) => SetField(ref _isChecked, value, nameof(IsChecked));
}

/// <summary>「ライブラリ」タブの ViewModel</summary>
public sealed class LibraryViewModel : ViewModelBase
{
    private readonly LibraryService _service;
    private readonly Infrastructure.UserPreferences? _prefs;
    private MetadataEnrichmentService? _enrichment;
    private Func<IReadOnlyList<string>, Task>? _afterTagsSaved;
    private PlayerViewModel? _player;
    private TagManagerViewModel? _tagManager;
    private Func<Task>? _importFolderCallback;
    private Action? _openOrganizeTabCallback;
    private Action? _openPlayerTabCallback;
    private Action? _openTagManagerTabCallback;
    private Func<Task>? _undoTagEditCallback;
    private Func<bool>? _canUndoTagEdit;

    private IReadOnlyList<LibraryTrack> _all = [];
    private List<LibraryItemViewModel> _filtered = [];
    private List<LibraryItemViewModel> _filteredTracks = [];
    private bool _albumView;
    private int _detailTabIndex;
    private bool _isSavingTags;
    private IReadOnlyList<LibraryTrack> _editTargets = [];
    private bool _loaded;
    private bool _isLoading;
    private bool _suppressApply;
    private double _availableWidth = 760;
    private double _thumbnailSize = 155;
    private int _columns = 4;

    private FacetChoice<string?>? _artist;
    private FacetChoice<string?>? _album;
    private FacetChoice<string?>? _genre;
    private FacetChoice<string?>? _series;
    private FacetChoice<AudioQualityTier?>? _quality;
    private FacetChoice<string?>? _format;
    private FacetChoice<int>? _rating;
    private LibrarySort _sort = LibrarySort.ArtistAlbumTrack;
    private string _yearFromText = string.Empty;
    private string _yearToText = string.Empty;
    private string _search = string.Empty;
    private bool _onlyWithLyrics;
    private bool _onlyWithoutLyrics;
    private bool _onlyWithoutArtwork;
    private bool _hideOffVocal;
    private bool _includeDuplicates;
    private bool _includeMissing;
    private string _deviceFilter = "プレイヤー: すべて";
    private Domain.Entities.PlayerComparisonSummary? _deviceSummary;

    private LibraryItemViewModel? _selected;
    private LibraryItemViewModel? _selectionAnchor;
    private AlbumTrackRowViewModel? _activeAlbumTrack;
    private ImageSource? _preview;
    private IReadOnlyList<KeyValuePair<string, string>> _selectedDetails = [];
    private string _selectedLyrics = string.Empty;
    private string _selectedLyricsSource = string.Empty;
    private string _status = "フォルダを読み込むか整理を実行すると、ここに音楽ライブラリが表示されます";
    private CancellationTokenSource? _previewCts;

    public LibraryViewModel(LibraryService service, Infrastructure.UserPreferences? preferences = null)
    {
        _service = service;
        _prefs = preferences;
        _albumView = preferences?.LibraryAlbumView ?? true;

        EditTagsCommand = new RelayCommand(p =>
        {
            if (p is LibraryItemViewModel i && !i.IsSelected) SelectSingleInternal(i, promptUnsaved: true);
            DetailTabIndex = 2;
        }, p => GetContextTracks(p).Count > 0 && CanEditTags);
        SaveTagsCommand       = new AsyncRelayCommand(SaveTagsAsync, () => CanEditTags && !_isSavingTags && EditFields.Any(f => f.IsChanged));
        RevertTagEditsCommand = new RelayCommand(() => { foreach (var f in EditFields) f.Revert(); }, () => EditFields.Any(f => f.IsChanged));
        OpenInTagManagerCommand = new RelayCommand(
            p => RequestOpenInTagManager(GetContextTracks(p), TagManagerOpenAction.TagTable),
            p => GetContextTracks(p).Count > 0);
        SearchMusicBrainzInTagManagerCommand = new RelayCommand(
            p => RequestOpenInTagManager(GetContextTracks(p), TagManagerOpenAction.SearchMusicBrainz),
            p => GetContextTracks(p).Count > 0 && _tagManager is { IsBusy: false });
        SearchVocaDbInTagManagerCommand = new RelayCommand(
            p => RequestOpenInTagManager(GetContextTracks(p), TagManagerOpenAction.SearchVocaDb),
            p => GetContextTracks(p).Count > 0 && _tagManager is { IsBusy: false });
        OpenInLyricsDownloaderCommand = new RelayCommand(
            p => RequestOpenInTagManager(GetContextTracks(p), TagManagerOpenAction.Lyrics),
            p => GetContextTracks(p).Count > 0);

        ImportFolderCommand       = new AsyncRelayCommand(() => _importFolderCallback?.Invoke() ?? Task.CompletedTask, () => _importFolderCallback != null);
        OpenOrganizeTabCommand    = new RelayCommand(() => _openOrganizeTabCallback?.Invoke(), () => _openOrganizeTabCallback != null);
        OpenPlayerTabCommand      = new RelayCommand(() => _openPlayerTabCallback?.Invoke(), () => _openPlayerTabCallback != null);
        OpenTagManagerTabCommand  = new RelayCommand(OpenTagManagerFromHub, () => _openTagManagerTabCallback != null || OpenInTagManagerRequested != null);
        RefreshPlayersCommand     = new AsyncRelayCommand(() => _player?.RefreshDevicesAsync(notify: false, autoScanIfConnected: true) ?? Task.CompletedTask, () => _player is { IsBusy: false });
        ScanPlayersCommand        = new AsyncRelayCommand(ScanPlayersAsync, () => _player is { IsBusy: false });
        UndoTagEditCommand        = new AsyncRelayCommand(() => _undoTagEditCallback?.Invoke() ?? Task.CompletedTask, () => !_isSavingTags && CanUndoTagEdit);

        // 複数アルバム選択コマンド
        ToggleItemSelectionCommand = new RelayCommand(p => { if (p is LibraryItemViewModel item) ToggleItemSelection(item); });
        RemoveFromSelectionCommand = new RelayCommand(p => { if (p is LibraryItemViewModel item) RemoveFromSelection(item); });
        SelectAllItemsCommand      = new RelayCommand(SelectAllItems, () => _filtered.Count > 0);
        ClearSelectionCommand      = new RelayCommand(ClearSelection, () => HasSelection);

        // アルバム一覧・曲カードから直接歌詞ダウンロード
        DownloadSingleItemLyricsCommand = new AsyncRelayCommand(
            p => DownloadSingleItemLyricsAsync(p),
            p => ResolveItem(p) is { Exists: true } && _tagManager is { IsBusy: false });
        DownloadItemLyricsCommand = new AsyncRelayCommand(
            p => DownloadItemLyricsAsync(p),
            p => GetContextTracks(p).Count > 0 && _tagManager is { IsBusy: false });
        DownloadVisibleLyricsCommand = new AsyncRelayCommand(
            DownloadVisibleLyricsAsync,
            () => HasVisibleMissingLyrics && _tagManager is { IsBusy: false });

        // 左ペインのアルバムカード右クリック用（複数選択中なら全選択アルバム／単一ならそのカード）
        TransferSelectedToStorageCommand = new AsyncRelayCommand(
            p => TransferSelectedToStorageAsync(p as DeviceStorageItemViewModel),
            p => p is DeviceStorageItemViewModel && GetSelectedItemsTracks().Count > 0 && _player is { CanEnqueueTransfer: true });
        AutoSplitTransferSelectedCommand = new AsyncRelayCommand(
            AutoSplitTransferSelectedAsync,
            () => GetSelectedItemsTracks().Count > 0 && _player is { CanEnqueueTransfer: true, HasMultipleStorages: true });
        TransferSelectedToDefaultCommand = new AsyncRelayCommand(
            TransferSelectedToDefaultAsync,
            () => GetSelectedItemsTracks().Count > 0 && _player is { CanEnqueueTransfer: true });
        SyncUpdatedSelectedToPlayerCommand = new AsyncRelayCommand(
            SyncUpdatedSelectedToPlayerAsync,
            () => HasSelectedNeedsUpdate && _player is { CanEnqueueTransfer: true });

        // 右ペインの収録曲ワークスペース用（チェック曲 / 選択曲 / アルバム全体 / 複数選択アルバムを対象に操作）
        ClearTrackFocusCommand = new RelayCommand(() => ActiveAlbumTrack = null, () => _activeAlbumTrack != null);
        PlayAlbumTrackCommand = new RelayCommand(PlayAlbumTrack, p => (p as AlbumTrackRowViewModel ?? _activeAlbumTrack) is { Exists: true });
        CheckAllAlbumTracksCommand = new RelayCommand(CheckAllAlbumTracks, () => AlbumTracks.Count > 0);
        UncheckAllAlbumTracksCommand = new RelayCommand(UncheckAllAlbumTracks, () => HasCheckedTracks);
        CheckUntransferredAlbumTracksCommand = new RelayCommand(CheckUntransferredAlbumTracks, () => HasUntransferredAlbumTracks);
        CheckMissingLyricsAlbumTracksCommand = new RelayCommand(CheckMissingLyricsAlbumTracks, () => HasMissingLyricsAlbumTracks);

        TransferActionTargetToStorageCommand = new AsyncRelayCommand(
            p => TransferActionTargetToStorageAsync(p as DeviceStorageItemViewModel),
            p => p is DeviceStorageItemViewModel && GetActiveActionTracks().Count > 0 && _player is { CanEnqueueTransfer: true });
        AutoSplitTransferActionTargetCommand = new AsyncRelayCommand(
            AutoSplitTransferActionTargetAsync,
            () => GetActiveActionTracks().Count > 0 && _player is { CanEnqueueTransfer: true, HasMultipleStorages: true });
        TransferActionTargetToDefaultCommand = new AsyncRelayCommand(
            TransferActionTargetToDefaultAsync,
            () => GetActiveActionTracks().Count > 0 && _player is { CanEnqueueTransfer: true });
        SyncUpdatedActionTargetToPlayerCommand = new AsyncRelayCommand(
            SyncUpdatedActionTargetToPlayerAsync,
            () => HasActionTargetNeedsUpdate && _player is { CanEnqueueTransfer: true });

        DownloadActionTargetLyricsCommand = new AsyncRelayCommand(
            DownloadActionTargetLyricsAsync,
            () => GetActiveActionTracks().Count > 0 && _tagManager is { IsBusy: false });
        OpenActionTargetCommand = new RelayCommand(OpenActionTarget, () => _activeAlbumTrack is { Exists: true } || Selected is { Exists: true });
        ShowActionTargetInExplorerCommand = new RelayCommand(ShowActionTargetInExplorer, () => _activeAlbumTrack is { Exists: true } || Selected is { Exists: true });
        EditActionTargetTagsCommand = new RelayCommand(() => DetailTabIndex = 2, () => CanEditTags);
        OpenActionTargetInTagManagerCommand = new RelayCommand(
            () => RequestOpenInTagManager(GetActiveActionTracks(), TagManagerOpenAction.TagTable),
            () => GetActiveActionTracks().Count > 0);
        SearchActionTargetMusicBrainzCommand = new RelayCommand(
            () => RequestOpenInTagManager(GetActiveActionTracks(), TagManagerOpenAction.SearchMusicBrainz),
            () => GetActiveActionTracks().Count > 0 && _tagManager is { IsBusy: false });
        SearchActionTargetVocaDbCommand = new RelayCommand(
            () => RequestOpenInTagManager(GetActiveActionTracks(), TagManagerOpenAction.SearchVocaDb),
            () => GetActiveActionTracks().Count > 0 && _tagManager is { IsBusy: false });
        OpenActionTargetInLyricsDownloaderCommand = new RelayCommand(
            () => RequestOpenInTagManager(GetActiveActionTracks(), TagManagerOpenAction.Lyrics),
            () => GetActiveActionTracks().Count > 0);
        CopyActionTargetPathCommand = new RelayCommand(CopyActionTargetPath, () => _activeAlbumTrack != null || Selected != null);

        ReloadCommand       = new AsyncRelayCommand(ReloadAsync);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ClearCacheCommand   = new RelayCommand(ClearCache);
        ExportCsvCommand    = new RelayCommand(ExportCsv, () => _filteredTracks.Count > 0);
        SelectCommand       = new RelayCommand(p => { if (p is LibraryItemViewModel item) Selected = item; });
        OpenCommand         = new RelayCommand(OpenItem, CanOpenItem);
        ShowInExplorerCommand = new RelayCommand(ShowItemInExplorer, CanOpenItem);
        OpenLyricsCommand   = new RelayCommand(OpenLyrics, () => HasSelectedExternalLyrics);
        CopyPathCommand     = new RelayCommand(CopyItemPath, CanOpenItem);
        InitCustomLyricsCommands();
    }

    public RangeObservableCollection<IReadOnlyList<LibraryItemViewModel>> Rows { get; } = [];
    public ObservableCollection<LibraryItemViewModel> SelectedItems { get; } = [];
    public ObservableCollection<AlbumTrackRowViewModel> AlbumTracks { get; } = [];
    public ObservableCollection<FacetChoice<string?>> Artists { get; } = [];
    public ObservableCollection<FacetChoice<string?>> Albums { get; } = [];
    public ObservableCollection<FacetChoice<string?>> Genres { get; } = [];
    public ObservableCollection<FacetChoice<string?>> SeriesList { get; } = [];
    public ObservableCollection<FacetChoice<AudioQualityTier?>> Qualities { get; } = [];
    public ObservableCollection<FacetChoice<string?>> Formats { get; } = [];
    public ObservableCollection<FacetChoice<int>> Ratings { get; } = [];

    public IReadOnlyList<string> DeviceFilters { get; } =
    [
        "プレイヤー: すべて",
        "転送済み（どこかにあり）",
        "タグ更新あり（要同期）",
        "未転送のみ",
        "複数ストレージ重複のみ",
    ];

    public IReadOnlyList<KeyValuePair<LibrarySort, string>> Sorts { get; } =
    [
        new(LibrarySort.ArtistAlbumTrack, "アーティスト・アルバム順"),
        new(LibrarySort.QualityDesc,      "音質が高い順（DSD / ハイレゾ優先）"),
        new(LibrarySort.NewestYear,       "発売年が新しい順"),
        new(LibrarySort.OldestYear,       "発売年が古い順"),
        new(LibrarySort.RatingDesc,       "レーティング高い順"),
        new(LibrarySort.FileName,         "ファイル名順"),
        new(LibrarySort.FileSizeDesc,     "サイズが大きい順"),
    ];

    public ICommand ReloadCommand { get; }
    public ICommand ClearFiltersCommand { get; }
    public ICommand ClearCacheCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand SelectCommand { get; }
    public ICommand ToggleItemSelectionCommand { get; }
    public ICommand RemoveFromSelectionCommand { get; }
    public ICommand SelectAllItemsCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand OpenCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand OpenLyricsCommand { get; }
    public ICommand CopyPathCommand { get; }
    public ICommand EditTagsCommand { get; }
    public ICommand SaveTagsCommand { get; }
    public ICommand RevertTagEditsCommand { get; }
    public ICommand OpenInTagManagerCommand { get; }
    public ICommand SearchMusicBrainzInTagManagerCommand { get; }
    public ICommand SearchVocaDbInTagManagerCommand { get; }
    public ICommand OpenInLyricsDownloaderCommand { get; }
    public ICommand ImportFolderCommand { get; }
    public ICommand OpenOrganizeTabCommand { get; }
    public ICommand OpenPlayerTabCommand { get; }
    public ICommand OpenTagManagerTabCommand { get; }
    public ICommand RefreshPlayersCommand { get; }
    public ICommand ScanPlayersCommand { get; }
    public ICommand UndoTagEditCommand { get; }
    public ICommand DownloadSingleItemLyricsCommand { get; }
    public ICommand DownloadItemLyricsCommand { get; }
    public ICommand DownloadVisibleLyricsCommand { get; }
    public ICommand TransferSelectedToStorageCommand { get; }
    public ICommand AutoSplitTransferSelectedCommand { get; }
    public ICommand TransferSelectedToDefaultCommand { get; }
    public ICommand SyncUpdatedSelectedToPlayerCommand { get; }
    public ICommand ClearTrackFocusCommand { get; }
    public ICommand PlayAlbumTrackCommand { get; }
    public ICommand CheckAllAlbumTracksCommand { get; }
    public ICommand UncheckAllAlbumTracksCommand { get; }
    public ICommand CheckUntransferredAlbumTracksCommand { get; }
    public ICommand CheckMissingLyricsAlbumTracksCommand { get; }
    public ICommand TransferActionTargetToStorageCommand { get; }
    public ICommand AutoSplitTransferActionTargetCommand { get; }
    public ICommand TransferActionTargetToDefaultCommand { get; }
    public ICommand SyncUpdatedActionTargetToPlayerCommand { get; }
    public ICommand DownloadActionTargetLyricsCommand { get; }
    public ICommand OpenActionTargetCommand { get; }
    public ICommand ShowActionTargetInExplorerCommand { get; }
    public ICommand EditActionTargetTagsCommand { get; }
    public ICommand OpenActionTargetInTagManagerCommand { get; }
    public ICommand SearchActionTargetMusicBrainzCommand { get; }
    public ICommand SearchActionTargetVocaDbCommand { get; }
    public ICommand OpenActionTargetInLyricsDownloaderCommand { get; }
    public ICommand CopyActionTargetPathCommand { get; }

    /// <summary>「タグ整備・歌詞で開く」（対象の曲と実行アクション）</summary>
    public event EventHandler<(IReadOnlyList<LibraryTrack> Tracks, TagManagerOpenAction Action)>? OpenInTagManagerRequested;

    /// <summary>右クリックメニューやクイック転送で参照するプレイヤー ViewModel</summary>
    public PlayerViewModel? Player => _player;

    /// <summary>右クリックメニューや直接歌詞ダウンロードで参照するタグ整備 ViewModel</summary>
    public TagManagerViewModel? TagManager => _tagManager;

    /// <summary>ライブラリから各機能（取り込み・整理・プレイヤー転送・タグ整備・歌詞DL・タグ Undo）へ接続する</summary>
    public void ConnectHub(
        PlayerViewModel player,
        TagManagerViewModel tagManager,
        Func<Task> importFolderCallback,
        Action openOrganizeTabCallback,
        Action openPlayerTabCallback,
        Action openTagManagerTabCallback,
        Func<Task> undoTagEditCallback,
        Func<bool> canUndoTagEdit)
    {
        _player = player;
        _tagManager = tagManager;
        _importFolderCallback = importFolderCallback;
        _openOrganizeTabCallback = openOrganizeTabCallback;
        _openPlayerTabCallback = openPlayerTabCallback;
        _openTagManagerTabCallback = openTagManagerTabCallback;
        _undoTagEditCallback = undoTagEditCallback;
        _canUndoTagEdit = canUndoTagEdit;
        OnPropertiesChanged(nameof(Player), nameof(TagManager), nameof(CanUndoTagEdit));
        CommandManager.InvalidateRequerySuggested();
    }

    public void NotifyTagHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndoTagEdit));
        CommandManager.InvalidateRequerySuggested();
    }

    public bool IsSavingTags
    {
        get => _isSavingTags;
        private set
        {
            if (SetField(ref _isSavingTags, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasUnsavedTagEdits => EditFields.Any(f => f.IsChanged);
    public bool CanUndoTagEdit => _canUndoTagEdit?.Invoke() ?? false;

    /// <summary>アルバムごとに表示する（オフなら 1 曲ずつ）</summary>
    public bool AlbumView
    {
        get => _albumView;
        set
        {
            if (!SetField(ref _albumView, value)) return;
            if (_prefs != null) _prefs.LibraryAlbumView = value;
            ApplyFilters();
        }
    }

    /// <summary>右側の「詳細・音質 / 歌詞 / タグ編集」のどれを表示するか</summary>
    public int DetailTabIndex { get => _detailTabIndex; set => SetField(ref _detailTabIndex, value); }

    /// <summary>選んだ曲・アルバムのタグ編集欄</summary>
    public ObservableCollection<TagEditField> EditFields { get; } = [];
    public bool CanEditTags => _enrichment != null && _editTargets.Count > 0;
    public string EditTargetText => _editTargets.Count switch
    {
        0 => "曲かアルバムを選ぶと、ここでタグを編集できます",
        1 => $"「{_editTargets[0].Title}」のタグ",
        _ => $"{_editTargets.Count:N0} 曲のタグ（入力した項目だけをすべての曲に設定します）",
    };

    /// <summary>タグの書き込みを有効にする（書き込み後に呼ぶ処理も渡す）</summary>
    public void EnableTagEditing(MetadataEnrichmentService enrichment, Func<IReadOnlyList<string>, Task> afterSaved)
    {
        _enrichment = enrichment;
        _afterTagsSaved = afterSaved;
    }

    public FacetChoice<string?>? Artist { get => _artist; set { if (SetField(ref _artist, value)) { UpdateAlbumFacet(); ApplyFilters(); } } }
    public FacetChoice<string?>? Album  { get => _album;  set { if (SetField(ref _album, value)) ApplyFilters(); } }
    public FacetChoice<string?>? Genre  { get => _genre;  set { if (SetField(ref _genre, value)) { UpdateAlbumFacet(); ApplyFilters(); } } }
    public FacetChoice<string?>? Series { get => _series; set { if (SetField(ref _series, value)) { UpdateAlbumFacet(); ApplyFilters(); } } }
    public FacetChoice<AudioQualityTier?>? Quality { get => _quality; set { if (SetField(ref _quality, value)) ApplyFilters(); } }
    public FacetChoice<string?>? Format { get => _format; set { if (SetField(ref _format, value)) ApplyFilters(); } }
    public FacetChoice<int>? Rating     { get => _rating; set { if (SetField(ref _rating, value)) ApplyFilters(); } }
    public LibrarySort Sort             { get => _sort;   set { if (SetField(ref _sort, value)) ApplyFilters(); } }
    public string DeviceFilter          { get => _deviceFilter; set { if (SetField(ref _deviceFilter, value)) ApplyFilters(); } }
    public string YearFromText          { get => _yearFromText; set { if (SetField(ref _yearFromText, value)) { OnPropertyChanged(nameof(YearFilterError)); ApplyFilters(); } } }
    public string YearToText            { get => _yearToText;   set { if (SetField(ref _yearToText, value)) { OnPropertyChanged(nameof(YearFilterError)); ApplyFilters(); } } }
    public string Search                { get => _search; set { if (SetField(ref _search, value)) ApplyFilters(); } }
    public bool OnlyWithLyrics
    {
        get => _onlyWithLyrics;
        set
        {
            if (SetField(ref _onlyWithLyrics, value))
            {
                if (value && _onlyWithoutLyrics)
                {
                    _onlyWithoutLyrics = false;
                    OnPropertyChanged(nameof(OnlyWithoutLyrics));
                }
                ApplyFilters();
            }
        }
    }
    public bool OnlyWithoutLyrics
    {
        get => _onlyWithoutLyrics;
        set
        {
            if (SetField(ref _onlyWithoutLyrics, value))
            {
                if (value && _onlyWithLyrics)
                {
                    _onlyWithLyrics = false;
                    OnPropertyChanged(nameof(OnlyWithLyrics));
                }
                ApplyFilters();
            }
        }
    }
    public bool OnlyWithoutArtwork      { get => _onlyWithoutArtwork; set { if (SetField(ref _onlyWithoutArtwork, value)) ApplyFilters(); } }
    public bool HideOffVocal            { get => _hideOffVocal; set { if (SetField(ref _hideOffVocal, value)) ApplyFilters(); } }
    public bool IncludeDuplicates       { get => _includeDuplicates; set { if (SetField(ref _includeDuplicates, value)) { PopulateFacets(); ApplyFilters(); } } }
    public bool IncludeMissing          { get => _includeMissing; set { if (SetField(ref _includeMissing, value)) { PopulateFacets(); ApplyFilters(); } } }
    public bool HasDeviceComparison     => _deviceSummary != null;
    public bool IsEmptyLibrary          => _loaded && _all.Count == 0;

    /// <summary>「絞り込み」の中で効いている条件の数（検索欄は常に見えているので数えない）</summary>
    private int ActiveFilterCount => new[]
    {
        _artist?.Value != null, _album?.Value != null, _genre?.Value != null, _series?.Value != null,
        _quality?.Value != null, _format?.Value != null, _rating is { Value: > 0 }, HasDeviceComparison && _deviceFilter != DeviceFilters[0],
        !string.IsNullOrWhiteSpace(_yearFromText) || !string.IsNullOrWhiteSpace(_yearToText),
        _onlyWithLyrics, _onlyWithoutLyrics, _onlyWithoutArtwork, _hideOffVocal, _includeDuplicates, _includeMissing,
    }.Count(on => on);

    public string FilterButtonText => ActiveFilterCount is > 0 and var n ? $"絞り込み（{n}）" : "絞り込み";
    public bool HasActiveFilter    => ActiveFilterCount > 0 || !string.IsNullOrEmpty(_search);

    public string YearFilterError
    {
        get
        {
            int? from = null, to = null;
            if (!string.IsNullOrWhiteSpace(_yearFromText))
            {
                if (!int.TryParse(_yearFromText.Trim(), out var y) || y < 1000 || y > 9999)
                    return "発売年（開始）は 4 桁の西暦で入力してください";
                from = y;
            }
            if (!string.IsNullOrWhiteSpace(_yearToText))
            {
                if (!int.TryParse(_yearToText.Trim(), out var y) || y < 1000 || y > 9999)
                    return "発売年（終了）は 4 桁の西暦で入力してください";
                to = y;
            }
            if (from.HasValue && to.HasValue && from.Value > to.Value)
                return "発売年の開始が終了より後になっています";
            return string.Empty;
        }
    }

    public void ApplyDeviceComparison(Domain.Entities.PlayerComparisonSummary? summary)
    {
        _deviceSummary = summary;
        OnPropertyChanged(nameof(HasDeviceComparison));
        if (_loaded) ApplyFilters();
    }

    public double ThumbnailSize
    {
        get => _thumbnailSize;
        set
        {
            if (SetField(ref _thumbnailSize, Math.Clamp(value, 110, 300)))
            {
                OnPropertiesChanged(nameof(CardWidth), nameof(CardHeight));
                RebuildRows();
            }
        }
    }

    public double CardWidth => ThumbnailSize + 14;
    public double CardHeight => ThumbnailSize; // アルバムジャケットは 1:1 正方形！

    public bool HasTracks => _filtered.Count > 0;
    public int SelectedItemsCount => SelectedItems.Count;
    public bool HasSelection => SelectedItems.Count > 0;
    public bool HasMultipleSelection => SelectedItems.Count > 1;
    public bool HasAlbumTracks => !HasMultipleSelection && AlbumTracks.Count > 0;
    public bool HasSingleTrackPreview => !HasMultipleSelection && AlbumTracks.Count == 0;
    public int CheckedTrackCount => AlbumTracks.Count(t => t.IsChecked);
    public bool HasCheckedTracks => CheckedTrackCount > 0;
    public bool HasUntransferredAlbumTracks => HasDeviceComparison && AlbumTracks.Any(t => t.Exists && !t.IsTransferredOnDevice);
    public bool HasMissingLyricsAlbumTracks => AlbumTracks.Any(t => t.IsMissingVocalLyrics);
    public int VisibleMissingLyricsCount => _filteredTracks.Count(i => i.Track.Exists && !i.Track.HasAnyLyrics && !i.Track.IsOffVocal);
    public bool HasVisibleMissingLyrics => VisibleMissingLyricsCount > 0;
    public string VisibleLyricsDownloadLabel => VisibleMissingLyricsCount > 0
        ? $"表示中の歌詞をDL ({VisibleMissingLyricsCount:N0})"
        : "表示中の歌詞をDL";
    public bool IsTrackFocused => !HasMultipleSelection && _activeAlbumTrack != null;
    public bool HasSelectedLyrics => !HasMultipleSelection && !string.IsNullOrWhiteSpace(_selectedLyrics);
    public bool HasSelectedExternalLyrics
    {
        get
        {
            if (HasMultipleSelection) return false;
            var lp = (_activeAlbumTrack?.Track ?? _selected?.Track)?.LyricsFilePath;
            return lp != null && File.Exists(lp);
        }
    }

    public string MultiSelectionBannerText
    {
        get
        {
            if (!HasMultipleSelection) return string.Empty;
            var tracks = GetSelectedItemsTracks();
            bool allAlbums = SelectedItems.All(i => i.IsAlbum);
            return allAlbums
                ? $"{SelectedItems.Count:N0} アルバム（計 {tracks.Count:N0} 曲）を選択中"
                : $"{SelectedItems.Count:N0} 曲を選択中";
        }
    }

    public string SelectedHeaderTitle
    {
        get
        {
            if (HasMultipleSelection)
                return SelectedItems.All(i => i.IsAlbum)
                    ? $"{SelectedItems.Count:N0} アルバムを選択中"
                    : $"{SelectedItems.Count:N0} 件を選択中";
            return _selected?.Title ?? string.Empty;
        }
    }

    public string SelectedHeaderSubtitle
    {
        get
        {
            if (HasMultipleSelection)
            {
                var tracks = GetSelectedItemsTracks();
                var totalSec = tracks.Sum(t => t.Asset.Metadata?.DurationSeconds ?? 0);
                var totalBytes = tracks.Sum(t => t.Asset.FileSize);
                return $"計 {tracks.Count:N0} 曲 · {AudioFormats.FormatTotalDuration(totalSec)} · {FileSizeConverter.Format(totalBytes)}";
            }
            return _selected?.Caption ?? string.Empty;
        }
    }

    public string SelectedHeaderMeta
    {
        get
        {
            if (HasMultipleSelection)
            {
                var tracks = GetSelectedItemsTracks();
                int lyrics = tracks.Count(t => t.HasAnyLyrics);
                int missing = tracks.Count(t => !t.HasAnyLyrics && !t.IsOffVocal);
                return missing > 0
                    ? $"歌詞 {lyrics:N0}/{tracks.Count:N0} 曲 · 未取得 {missing:N0} 曲"
                    : $"歌詞 {lyrics:N0}/{tracks.Count:N0} 曲";
            }
            return _selected?.SubCaption ?? string.Empty;
        }
    }

    private Domain.Entities.DevicePresence EffectiveSelectedPresence =>
        HasMultipleSelection
            ? (_deviceSummary == null
                ? Domain.Entities.DevicePresence.Empty
                : Domain.Entities.DevicePresence.Aggregate(SelectedItems.Select(i => i.DevicePresence).ToList()))
            : (_selected?.DevicePresence ?? Domain.Entities.DevicePresence.Empty);

    public string SelectedHeaderDeviceText => HasDeviceComparison && HasSelection ? EffectiveSelectedPresence.DetailText : string.Empty;
    public bool SelectedIsTransferred => EffectiveSelectedPresence.IsTransferred;
    public bool SelectedIsNeedsUpdate => EffectiveSelectedPresence.NeedsUpdate;
    public bool SelectedIsPartiallyTransferred => EffectiveSelectedPresence.IsPartiallyTransferred;
    public bool SelectedIsDuplicated => EffectiveSelectedPresence.IsDuplicatedAcrossStorages;
    public DeviceSyncStatus SelectedDeviceSyncStatus => EffectiveSelectedPresence.SyncStatus;
    public bool HasSelectedNeedsUpdate => HasDeviceComparison && SelectedItems.Any(i => i.IsNeedsUpdateOnDevice);
    public bool HasActionTargetNeedsUpdate => HasDeviceComparison && GetActiveActionTracks().Any(t =>
        _deviceSummary?.FindPresence(t.CurrentPath, t.Asset.FileSize).NeedsUpdate == true);

    public string ActiveScopeLabel
    {
        get
        {
            if (HasMultipleSelection) return MultiSelectionBannerText;
            if (HasCheckedTracks) return $"チェック中: {CheckedTrackCount:N0} 曲";
            if (_activeAlbumTrack != null) return $"選択曲: {_activeAlbumTrack.TrackNo}  {_activeAlbumTrack.Title}";
            if (_selected?.IsAlbum == true) return $"アルバム全体 ({AlbumTracks.Count:N0} 曲)";
            if (_selected != null) return $"選択曲: {_selected.Title}";
            return string.Empty;
        }
    }

    public string ActionTransferLabel
    {
        get
        {
            if (HasMultipleSelection)
                return SelectedItems.All(i => i.IsAlbum)
                    ? $"選択 {SelectedItems.Count:N0} アルバムを転送"
                    : $"選択 {SelectedItems.Count:N0} 曲を転送";
            if (HasCheckedTracks) return $"チェック {CheckedTrackCount:N0} 曲を転送";
            if (_activeAlbumTrack != null) return "この曲を転送";
            if (_selected?.IsAlbum == true) return $"アルバム ({_selected.Tracks.Count:N0} 曲) を転送";
            return "プレイヤーへ転送";
        }
    }

    public string ActionLyricsDownloadLabel
    {
        get
        {
            if (HasMultipleSelection)
            {
                int missing = GetSelectedItemsTracks().Count(t => !t.HasAnyLyrics && !t.IsOffVocal);
                return missing > 0 ? $"歌詞をまとめてDL ({missing:N0}曲)" : "歌詞をまとめてDL";
            }
            if (HasCheckedTracks)
            {
                int missing = AlbumTracks.Count(r => r.IsChecked && r.IsMissingVocalLyrics);
                return missing > 0 ? $"歌詞DL ({missing:N0}曲)" : $"歌詞DL ({CheckedTrackCount:N0}曲)";
            }
            if (_activeAlbumTrack != null)
                return _activeAlbumTrack.HasLyrics ? "歌詞を再取得" : "この曲の歌詞DL";
            if (_selected?.IsAlbum == true)
                return _selected.MissingLyricsCount > 0 ? $"歌詞DL ({_selected.MissingLyricsCount:N0}曲)" : "歌詞DL";
            if (_selected != null)
                return _selected.Track.HasAnyLyrics ? "歌詞を再取得" : "歌詞DL";
            return "歌詞DL";
        }
    }

    public string ActionLyricsEmptyHint
    {
        get
        {
            if (HasMultipleSelection)
            {
                int missing = GetSelectedItemsTracks().Count(t => !t.HasAnyLyrics && !t.IsOffVocal);
                return missing > 0
                    ? $"選択中の {SelectedItems.Count:N0} 件に未取得のボーカル曲が {missing:N0} 曲あります。\n下のボタンから LRCLIB よりまとめてダウンロードできます。"
                    : $"選択中の {SelectedItems.Count:N0} 件はすべてのボーカル曲に歌詞があります。";
            }
            if (_activeAlbumTrack != null)
                return _activeAlbumTrack.Track.IsOffVocal
                    ? "この曲は Off Vocal / Instrumental 曲です。"
                    : "この曲にはまだ歌詞がありません。下のボタンから LRCLIB より直接ダウンロードできます。";
            if (_selected?.IsAlbum == true)
                return _selected.MissingLyricsCount > 0
                    ? $"上の収録曲をクリックすると歌詞が表示されます。\n未取得 {_selected.MissingLyricsCount:N0} 曲の歌詞を下のボタンから直接ダウンロードできます。"
                    : "上の収録曲をクリックすると歌詞が表示されます。";
            return "この曲にはまだ歌詞がありません。下のボタンから LRCLIB より直接ダウンロードできます。";
        }
    }

    public string ActionOpenLabel => "再生";

    public string Status { get => _status; private set => SetField(ref _status, value); }
    public ImageSource? Preview { get => _preview; private set => SetField(ref _preview, value); }
    public IReadOnlyList<KeyValuePair<string, string>> SelectedDetails { get => _selectedDetails; private set => SetField(ref _selectedDetails, value); }
    public string SelectedLyrics { get => _selectedLyrics; private set => SetField(ref _selectedLyrics, value); }
    public string SelectedLyricsSource { get => _selectedLyricsSource; private set => SetField(ref _selectedLyricsSource, value); }

    public LibraryItemViewModel? Selected
    {
        get => _selected;
        set => SelectSingleInternal(value, promptUnsaved: true);
    }

    public AlbumTrackRowViewModel? ActiveAlbumTrack
    {
        get => _activeAlbumTrack;
        set => SetActiveAlbumTrackInternal(value, promptUnsaved: true);
    }

    private void SelectSingleInternal(LibraryItemViewModel? value, bool promptUnsaved)
    {
        IReadOnlyList<LibraryItemViewModel> next = value != null ? [value] : [];
        if (ApplySelectionInternal(next, value, promptUnsaved))
            _selectionAnchor = value;
    }

    /// <summary>左クリック（通常 / Ctrl トグル / Shift 範囲選択）を処理する</summary>
    public void HandleItemClick(LibraryItemViewModel item, bool ctrl, bool shift)
    {
        if (shift && _selectionAnchor != null)
        {
            int from = _filtered.IndexOf(_selectionAnchor);
            int to = _filtered.IndexOf(item);
            if (from >= 0 && to >= 0)
            {
                int start = Math.Min(from, to);
                int end = Math.Max(from, to);
                var next = ctrl ? SelectedItems.ToList() : new List<LibraryItemViewModel>();
                var existing = new HashSet<LibraryItemViewModel>(next);
                for (int i = start; i <= end; i++)
                {
                    if (existing.Add(_filtered[i]))
                        next.Add(_filtered[i]);
                }
                ApplySelectionInternal(next, item, promptUnsaved: true);
                return;
            }
        }

        if (ctrl)
        {
            ToggleItemSelection(item);
            return;
        }

        SelectSingleInternal(item, promptUnsaved: true);
    }

    /// <summary>指定カードの選択状態をトグルする（チェックボックス・Ctrl+クリック共通）</summary>
    public void ToggleItemSelection(LibraryItemViewModel item)
    {
        var next = SelectedItems.ToList();
        LibraryItemViewModel? nextPrimary;
        if (next.Remove(item))
        {
            nextPrimary = ReferenceEquals(_selected, item) ? next.LastOrDefault() : _selected;
        }
        else
        {
            next.Add(item);
            nextPrimary = item;
        }
        if (ApplySelectionInternal(next, nextPrimary, promptUnsaved: true))
            _selectionAnchor = item;
    }

    /// <summary>右クリック時：既に複数選択中の一部なら選択を維持し、未選択カードなら単一選択へ切り替える</summary>
    public void HandleItemRightClick(LibraryItemViewModel item)
    {
        if (item.IsSelected)
        {
            if (!ReferenceEquals(_selected, item))
            {
                _selected = item;
                OnPropertyChanged(nameof(Selected));
            }
            return;
        }
        SelectSingleInternal(item, promptUnsaved: true);
    }

    public void RemoveFromSelection(LibraryItemViewModel item)
    {
        if (!item.IsSelected) return;
        ToggleItemSelection(item);
    }

    public void SelectAllItems()
    {
        if (_filtered.Count == 0) return;
        var primary = _selected != null && _filtered.Contains(_selected) ? _selected : _filtered[0];
        if (ApplySelectionInternal(_filtered.ToList(), primary, promptUnsaved: true))
            _selectionAnchor ??= primary;
    }

    public void ClearSelection()
    {
        if (!HasSelection) return;
        if (ApplySelectionInternal([], null, promptUnsaved: true))
            _selectionAnchor = null;
    }

    private bool ApplySelectionInternal(
        IReadOnlyList<LibraryItemViewModel> nextItems,
        LibraryItemViewModel? primary,
        bool promptUnsaved)
    {
        bool sameList = nextItems.Count == SelectedItems.Count
            && nextItems.SequenceEqual(SelectedItems)
            && ReferenceEquals(_selected, primary);
        if (sameList) return true;

        if (promptUnsaved && HasUnsavedTagEdits && (_prefs?.ConfirmOnUnsavedTagDiscard ?? true))
        {
            if (!Dialogs.Confirm(
                "編集中のタグが未保存です。\nこのまま別の曲・アルバムへ切り替えると編集内容は破棄されます。",
                "未保存のタグ変更", warning: true, action: "変更を破棄"))
                return false;
        }

        // 同じ単一アルバムの再読み込み（DAP照合・タグ保存・歌詞DL後など）ならチェック状態と選択曲を引き継ぐ
        var prevAlbumKey = SelectedItems.Count == 1 ? _selected?.Album?.Key : null;
        var nextAlbumKey = nextItems.Count == 1 ? primary?.Album?.Key : null;
        bool sameSingleAlbum = prevAlbumKey != null && string.Equals(prevAlbumKey, nextAlbumKey, StringComparison.OrdinalIgnoreCase);
        var prevCheckedPaths = sameSingleAlbum
            ? AlbumTracks.Where(r => r.IsChecked).Select(r => r.Track.CurrentPath).ToHashSet(PathUtil.Comparer)
            : null;
        var prevActivePath = sameSingleAlbum ? _activeAlbumTrack?.Track.CurrentPath : null;

        foreach (var old in SelectedItems) old.IsSelected = false;
        SelectedItems.Clear();
        foreach (var next in nextItems)
        {
            next.IsSelected = true;
            SelectedItems.Add(next);
        }

        _selected = primary ?? SelectedItems.LastOrDefault();

        PopulateAlbumTracks(SelectedItems.Count == 1 ? _selected : null, prevCheckedPaths, prevActivePath);
        NotifySelectionHeaderChanged();
        LoadTagEditor(GetActiveActionTracks());
        _ = LoadActivePreviewAndLyricsAsync();
        CommandManager.InvalidateRequerySuggested();
        return true;
    }

    private void SetActiveAlbumTrackInternal(AlbumTrackRowViewModel? value, bool promptUnsaved)
    {
        if (ReferenceEquals(_activeAlbumTrack, value)) return;
        if (promptUnsaved && HasUnsavedTagEdits && (_prefs?.ConfirmOnUnsavedTagDiscard ?? true))
        {
            if (!Dialogs.Confirm(
                "編集中のタグが未保存です。\nこのまま別の曲へ切り替えると編集内容は破棄されます。",
                "未保存のタグ変更", warning: true, action: "変更を破棄"))
                return;
        }
        _activeAlbumTrack = value;
        OnPropertiesChanged(
            nameof(ActiveAlbumTrack),
            nameof(IsTrackFocused),
            nameof(ActiveScopeLabel),
            nameof(ActionTransferLabel),
            nameof(ActionLyricsDownloadLabel),
            nameof(ActionLyricsEmptyHint),
            nameof(ActionOpenLabel),
            nameof(HasSelectedExternalLyrics));
        LoadTagEditor(GetActiveActionTracks());
        _ = LoadActivePreviewAndLyricsAsync();
        CommandManager.InvalidateRequerySuggested();
    }

    private void PopulateAlbumTracks(
        LibraryItemViewModel? item,
        HashSet<string>? prevCheckedPaths,
        string? prevActivePath)
    {
        AlbumTracks.Clear();
        _activeAlbumTrack = null;

        if (item?.Album is { } album)
        {
            var ordered = album.OrderedTracks;
            bool isMultiDisc = ordered.Select(t => t.Asset.Metadata?.DiscNumber ?? 1).Distinct().Count() > 1;
            foreach (var t in ordered)
            {
                var presence = _deviceSummary?.FindPresence(t.CurrentPath, t.Asset.FileSize) ?? Domain.Entities.DevicePresence.Empty;
                var row = new AlbumTrackRowViewModel(t, presence, isMultiDisc, OnAlbumTrackCheckedChanged);
                if (prevCheckedPaths != null && prevCheckedPaths.Contains(t.CurrentPath))
                    row.SetCheckedSilent(true);
                AlbumTracks.Add(row);
                if (prevActivePath != null && PathUtil.PathEquals(t.CurrentPath, prevActivePath))
                    _activeAlbumTrack = row;
            }
        }

        OnPropertiesChanged(
            nameof(ActiveAlbumTrack),
            nameof(HasAlbumTracks),
            nameof(HasSingleTrackPreview),
            nameof(IsTrackFocused),
            nameof(CheckedTrackCount),
            nameof(HasCheckedTracks),
            nameof(HasUntransferredAlbumTracks),
            nameof(HasMissingLyricsAlbumTracks));
    }

    private void NotifySelectionHeaderChanged()
    {
        OnPropertiesChanged(
            nameof(Selected),
            nameof(SelectedItemsCount),
            nameof(HasSelection),
            nameof(HasMultipleSelection),
            nameof(HasAlbumTracks),
            nameof(HasSingleTrackPreview),
            nameof(HasSelectedLyrics),
            nameof(HasSelectedExternalLyrics),
            nameof(MultiSelectionBannerText),
            nameof(SelectedHeaderTitle),
            nameof(SelectedHeaderSubtitle),
            nameof(SelectedHeaderMeta),
            nameof(SelectedHeaderDeviceText),
            nameof(SelectedIsTransferred),
            nameof(SelectedIsNeedsUpdate),
            nameof(SelectedIsPartiallyTransferred),
            nameof(SelectedIsDuplicated),
            nameof(SelectedDeviceSyncStatus),
            nameof(HasSelectedNeedsUpdate),
            nameof(HasActionTargetNeedsUpdate),
            nameof(ActiveScopeLabel),
            nameof(ActionTransferLabel),
            nameof(ActionLyricsDownloadLabel),
            nameof(ActionLyricsEmptyHint),
            nameof(ActionOpenLabel));
    }

    private void OnAlbumTrackCheckedChanged()
    {
        OnPropertiesChanged(
            nameof(CheckedTrackCount),
            nameof(HasCheckedTracks),
            nameof(HasActionTargetNeedsUpdate),
            nameof(ActiveScopeLabel),
            nameof(ActionTransferLabel),
            nameof(ActionLyricsDownloadLabel));
        if (!HasUnsavedTagEdits)
            LoadTagEditor(GetActiveActionTracks());
        CommandManager.InvalidateRequerySuggested();
    }

    private List<LibraryTrack> GetSelectedItemsTracks()
    {
        if (SelectedItems.Count == 0) return [];
        if (SelectedItems.Count == 1) return SelectedItems[0].Tracks.Where(t => t.Exists).ToList();
        var seen = new HashSet<string>(PathUtil.Comparer);
        var result = new List<LibraryTrack>();
        foreach (var item in SelectedItems)
            foreach (var t in item.Tracks)
                if (t.Exists && seen.Add(t.CurrentPath))
                    result.Add(t);
        return result;
    }

    private string GetSelectedItemsDescription() =>
        SelectedItems.Count switch
        {
            0 => string.Empty,
            1 => SelectedItems[0].Title,
            _ => SelectedItems.All(i => i.IsAlbum)
                ? $"選択した {SelectedItems.Count:N0} アルバム"
                : $"選択した {SelectedItems.Count:N0} 曲",
        };

    /// <summary>右クリックメニュー用：複数選択中のカードなら全選択アイテムの曲、そうでなければ対象カード単体の曲</summary>
    private IReadOnlyList<LibraryTrack> GetContextTracks(object? p)
    {
        var item = ResolveItem(p);
        if (HasMultipleSelection && (item == null || item.IsSelected))
            return GetSelectedItemsTracks();
        return item != null ? item.Tracks.Where(t => t.Exists).ToList() : [];
    }

    private string GetContextDescription(object? p)
    {
        var item = ResolveItem(p);
        if (HasMultipleSelection && (item == null || item.IsSelected))
            return GetSelectedItemsDescription();
        return item?.Title ?? string.Empty;
    }

    public IReadOnlyList<LibraryTrack> GetActiveActionTracks()
    {
        if (HasMultipleSelection)
            return GetSelectedItemsTracks();
        if (HasCheckedTracks)
            return AlbumTracks.Where(r => r.IsChecked && r.Exists).Select(r => r.Track).ToList();
        if (_activeAlbumTrack != null && _activeAlbumTrack.Exists)
            return [_activeAlbumTrack.Track];
        if (_selected != null)
            return _selected.Tracks.Where(t => t.Exists).ToList();
        return [];
    }

    private string GetActiveActionDescription()
    {
        if (HasMultipleSelection)
            return GetSelectedItemsDescription();
        if (HasCheckedTracks)
            return $"{_selected?.Title}（チェック {CheckedTrackCount} 曲）";
        if (_activeAlbumTrack != null)
            return _activeAlbumTrack.Title;
        return _selected?.Title ?? string.Empty;
    }

    public void SetAvailableWidth(double width)
    {
        if (width <= 100 || Math.Abs(width - _availableWidth) < 4) return;
        _availableWidth = width;
        RebuildRows();
    }

    public void MarkDirty() => _loaded = false;

    public async Task EnsureLoadedAsync()
    {
        if (!_loaded && !_isLoading) await ReloadAsync();
    }

    public void SelectArtist(string artistName)
    {
        var match = Artists.FirstOrDefault(a => string.Equals(a.Value, artistName, StringComparison.OrdinalIgnoreCase));
        if (match != null) Artist = match;
    }

    public async Task ReloadAsync()
    {
        if (_isLoading) return;
        _isLoading = true;
        Status = "ライブラリを読み込んでいます...";
        try
        {
            _all = await _service.LoadAsync();
            _loaded = true;
            OnPropertyChanged(nameof(IsEmptyLibrary));
            PopulateFacets();
            ApplyFilters();
        }
        finally
        {
            _isLoading = false;
        }
    }

    private List<LibraryTrack> GetVisibleTracksForFacets() =>
        _all.Where(t => (_includeMissing || t.Exists) && (_includeDuplicates || t.Asset.Status != AssetStatus.Duplicate)).ToList();

    private void PopulateFacets()
    {
        _suppressApply = true;
        try
        {
            var prevArtist  = _artist?.Value;
            var prevAlbum   = _album?.Value;
            var prevGenre   = _genre?.Value;
            var prevSeries  = _series?.Value;
            var prevQuality = _quality?.Value;
            var prevFormat  = _format?.Value;
            var prevRating  = _rating?.Value ?? 0;

            var visible = GetVisibleTracksForFacets();

            ResetChoices(Artists,    "すべてのアーティスト", LibraryService.Facet(visible, t => t.AlbumArtist), prevArtist, out _artist);
            ResetChoices(Genres,     "すべてのジャンル",     LibraryService.Facet(visible, t => t.Genre),       prevGenre,  out _genre);
            ResetChoices(SeriesList, "すべての作品・シリーズ", LibraryService.Facet(visible, t => string.IsNullOrWhiteSpace(t.Series) ? null : t.Series), prevSeries, out _series);
            ResetChoices(Formats,    "すべてのフォーマット", LibraryService.Facet(visible, t => t.Format),      prevFormat, out _format);

            var albumSource = FilterForAlbumFacet(visible);
            ResetChoices(Albums,     "すべてのアルバム",     LibraryService.Facet(albumSource, t => t.Album),   prevAlbum,  out _album);

            Qualities.Clear();
            Qualities.Add(new(null, "すべての音質"));
            foreach (var tier in new[] { AudioQualityTier.Dsd, AudioQualityTier.HiRes, AudioQualityTier.Lossless, AudioQualityTier.Lossy })
            {
                int count = visible.Count(t => t.QualityTier == tier);
                if (count > 0) Qualities.Add(new(tier, $"{AudioFormats.QualityDisplayName(tier)} ({count:N0})"));
            }
            _quality = Qualities.FirstOrDefault(x => x.Value == prevQuality) ?? Qualities[0];

            Ratings.Clear();
            Ratings.Add(new(0, "★ すべて"));
            for (int r = 1; r <= 5; r++)
            {
                int count = visible.Count(t => t.Rating >= r);
                Ratings.Add(new(r, $"★{r} 以上 ({count:N0})"));
            }
            _rating = Ratings.FirstOrDefault(x => x.Value == prevRating) ?? Ratings[0];

            OnPropertiesChanged(nameof(Artist), nameof(Album), nameof(Genre), nameof(Series), nameof(Quality), nameof(Format), nameof(Rating));
        }
        finally
        {
            _suppressApply = false;
        }
    }

    private IEnumerable<LibraryTrack> FilterForAlbumFacet(IEnumerable<LibraryTrack> visible)
    {
        IEnumerable<LibraryTrack> q = visible;
        if (_artist?.Value is { } art)
            q = q.Where(t => string.Equals(t.AlbumArtist, art, StringComparison.OrdinalIgnoreCase));
        if (_genre?.Value is { } gen)
            q = q.Where(t => string.Equals(t.Genre, gen, StringComparison.OrdinalIgnoreCase));
        if (_series?.Value is { } ser)
            q = q.Where(t => string.Equals(t.Series, ser, StringComparison.OrdinalIgnoreCase));
        return q;
    }

    private void UpdateAlbumFacet()
    {
        if (_suppressApply || !_loaded) return;
        _suppressApply = true;
        try
        {
            var prevAlbum = _album?.Value;
            var source = FilterForAlbumFacet(GetVisibleTracksForFacets());
            ResetChoices(Albums, "すべてのアルバム", LibraryService.Facet(source, t => t.Album), prevAlbum, out _album);
            OnPropertyChanged(nameof(Album));
        }
        finally
        {
            _suppressApply = false;
        }
    }

    private static void ResetChoices(
        ObservableCollection<FacetChoice<string?>> target,
        string allLabel,
        IReadOnlyList<(string Value, int Count)> facets,
        string? previous,
        out FacetChoice<string?> selected)
    {
        target.Clear();
        target.Add(new(null, allLabel));
        foreach (var (value, count) in facets)
            target.Add(new(value, $"{value} ({count:N0})"));
        selected = target.FirstOrDefault(c => string.Equals(c.Value, previous, StringComparison.OrdinalIgnoreCase)) ?? target[0];
    }

    private void ApplyFilters()
    {
        if (_suppressApply) return;

        int? yFrom = int.TryParse(_yearFromText.Trim(), out var yf) && yf is >= 1000 and <= 9999 ? yf : null;
        int? yTo   = int.TryParse(_yearToText.Trim(), out var yt) && yt is >= 1000 and <= 9999 ? yt : null;

        var criteria = new LibraryCriteria
        {
            Artist             = _artist?.Value,
            Album              = _album?.Value,
            Genre              = _genre?.Value,
            Series             = _series?.Value,
            Quality            = _quality?.Value,
            Format             = _format?.Value,
            MinRating          = _rating?.Value ?? 0,
            YearFrom           = yFrom,
            YearTo             = yTo,
            Search             = _search,
            OnlyWithLyrics     = _onlyWithLyrics,
            OnlyWithoutLyrics  = _onlyWithoutLyrics,
            OnlyWithoutArtwork = _onlyWithoutArtwork,
            HideOffVocal       = _hideOffVocal,
            IncludeDuplicates  = _includeDuplicates,
            IncludeMissing     = _includeMissing,
            Sort               = _sort,
        };

        var matched = LibraryService.Filter(_all, criteria);
        var prevSelectedKeys = SelectedItems
            .Select(x => x.Album?.Key ?? x.CurrentPath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prevPrimaryKey = _selected?.Album?.Key ?? _selected?.CurrentPath;
        int DecodeWidth() => ArtworkLoader.BucketWidth(ThumbnailSize);

        var items = matched.Select(t =>
        {
            var presence = _deviceSummary?.FindPresence(t.CurrentPath, t.Asset.FileSize) ?? Domain.Entities.DevicePresence.Empty;
            return new LibraryItemViewModel(t, DecodeWidth, presence);
        });

        if (_deviceSummary != null)
        {
            items = _deviceFilter switch
            {
                "転送済み（どこかにあり）" => items.Where(i => i.IsTransferredOnDevice),
                "タグ更新あり（要同期）"     => items.Where(i => i.IsNeedsUpdateOnDevice),
                "未転送のみ"                 => items.Where(i => !i.IsTransferredOnDevice),
                "複数ストレージ重複のみ"     => items.Where(i => i.IsDuplicatedOnDevice),
                _ => items,
            };
        }

        _filteredTracks = items.ToList();
        int albumCount = 0;
        if (_albumView)
        {
            var albums = LibraryService.GroupByAlbum(_filteredTracks.Select(i => i.Track));
            albumCount = albums.Count;
            var byTrack = new Dictionary<LibraryTrack, LibraryItemViewModel>(ReferenceEqualityComparer.Instance);
            foreach (var i in _filteredTracks) byTrack.TryAdd(i.Track, i);

            _filtered = albums.Select(a =>
            {
                var albumPresence = _deviceSummary == null
                    ? Domain.Entities.DevicePresence.Empty
                    : Domain.Entities.DevicePresence.Aggregate(
                        a.Tracks.Select(t => byTrack.TryGetValue(t, out var vm) ? vm.DevicePresence : Domain.Entities.DevicePresence.Empty).ToList());
                return new LibraryItemViewModel(a, DecodeWidth, albumPresence);
            }).ToList();
        }
        else
        {
            _filtered = _filteredTracks;
        }
        RebuildRows();

        var totalBytes = _filteredTracks.Sum(i => i.Track.Asset.FileSize);
        var totalSec = _filteredTracks.Sum(i => i.Track.Asset.Metadata?.DurationSeconds ?? 0);
        int transferredShown = _deviceSummary != null ? _filteredTracks.Count(i => i.IsTransferredOnDevice) : 0;
        int needsUpdateShown = _deviceSummary != null ? _filteredTracks.Count(i => i.IsNeedsUpdateOnDevice) : 0;
        var playerNote = _deviceSummary != null
            ? $" / 転送済み {transferredShown:N0} 曲{(needsUpdateShown > 0 ? $"（タグ更新 {needsUpdateShown:N0}）" : "")}"
            : "";
        var albumNote = _albumView ? $"{albumCount:N0} アルバム / " : "";

        Status = _all.Count == 0
            ? "まだライブラリに楽曲がありません。「フォルダを読み込む」から音楽フォルダを登録するか、「整理・取り込み」タブで整理を実行してください。"
            : _filteredTracks.Count == 0
                ? $"条件に一致する楽曲がありません（全 {_all.Count:N0} 曲）"
                : $"{albumNote}{_filteredTracks.Count:N0} / {_all.Count:N0} 曲  （{FileSizeConverter.Format(totalBytes)} / 合計 {AudioFormats.FormatTotalDuration(totalSec)}{playerNote}）";

        var nextItems = prevSelectedKeys.Count > 0
            ? _filtered.Where(x => prevSelectedKeys.Contains(x.Album?.Key ?? x.CurrentPath)).ToList()
            : [];
        var nextPrimary = prevPrimaryKey != null
            ? nextItems.FirstOrDefault(x => string.Equals(x.Album?.Key ?? x.CurrentPath, prevPrimaryKey, StringComparison.OrdinalIgnoreCase))
              ?? nextItems.LastOrDefault()
            : nextItems.LastOrDefault();
        ApplySelectionInternal(nextItems, nextPrimary, promptUnsaved: false);
        _selectionAnchor = nextPrimary;
        OnPropertiesChanged(
            nameof(HasTracks),
            nameof(IsEmptyLibrary),
            nameof(FilterButtonText),
            nameof(HasActiveFilter),
            nameof(VisibleMissingLyricsCount),
            nameof(HasVisibleMissingLyrics),
            nameof(VisibleLyricsDownloadLabel));
        CommandManager.InvalidateRequerySuggested();
    }

    private void RebuildRows()
    {
        double stride = CardWidth + 8;
        _columns = Math.Max(1, (int)(_availableWidth / stride));
        var rows = new List<IReadOnlyList<LibraryItemViewModel>>((_filtered.Count + _columns - 1) / _columns);
        for (int i = 0; i < _filtered.Count; i += _columns)
            rows.Add(_filtered.GetRange(i, Math.Min(_columns, _filtered.Count - i)));
        Rows.ReplaceAll(rows);
    }

    public IReadOnlyList<LibraryItemViewModel>? MoveSelection(int delta, bool extendRange = false)
    {
        if (_filtered.Count == 0) return null;
        int idx = _selected != null ? _filtered.IndexOf(_selected) : -1;
        int next = idx < 0 ? 0 : Math.Clamp(idx + delta, 0, _filtered.Count - 1);
        var target = _filtered[next];
        if (extendRange)
        {
            _selectionAnchor ??= _selected ?? target;
            HandleItemClick(target, ctrl: false, shift: true);
        }
        else
        {
            SelectSingleInternal(target, promptUnsaved: true);
        }
        return RowContaining(next);
    }

    public IReadOnlyList<LibraryItemViewModel>? MoveSelectionRow(int rowDelta, bool extendRange = false) =>
        MoveSelection(rowDelta * Math.Max(1, _columns), extendRange);

    private IReadOnlyList<LibraryItemViewModel>? RowContaining(int index)
    {
        int row = index / Math.Max(1, _columns);
        return row >= 0 && row < Rows.Count ? Rows[row] : null;
    }

    private async Task LoadActivePreviewAndLyricsAsync()
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;

        if (HasMultipleSelection)
        {
            await LoadMultiSelectionPreviewAsync();
            return;
        }

        var item = _selected;
        if (item == null)
        {
            Preview = null;
            SelectedDetails = [];
            SelectedLyrics = string.Empty;
            SelectedLyricsSource = string.Empty;
            OnPropertyChanged(nameof(HasSelectedLyrics));
            return;
        }

        if (_activeAlbumTrack is { } focused)
        {
            await LoadTrackPreviewAsync(focused.Track, focused.DevicePresence, item.Thumbnail);
            return;
        }

        if (item.Album is { } album)
        {
            await LoadAlbumPreviewAsync(item, album);
            return;
        }

        await LoadTrackPreviewAsync(item.Track, item.DevicePresence, item.Thumbnail);
    }

    private async Task LoadMultiSelectionPreviewAsync()
    {
        static string Join(IEnumerable<string?> values, int max = 4)
        {
            var list = values.Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return list.Count <= max ? string.Join(" / ", list) : string.Join(" / ", list.Take(max)) + $" ほか {list.Count - max}";
        }

        var tracks = GetSelectedItemsTracks();
        int lyricsCount = tracks.Count(t => t.HasAnyLyrics);
        int missingLyrics = tracks.Count(t => !t.HasAnyLyrics && !t.IsOffVocal);
        var totalSec = tracks.Sum(t => t.Asset.Metadata?.DurationSeconds ?? 0);
        var totalBytes = tracks.Sum(t => t.Asset.FileSize);

        var details = new List<KeyValuePair<string, string>>
        {
            new("選択中", SelectedHeaderTitle),
            new("合計曲数", $"{tracks.Count:N0} 曲"),
        };
        var artists = Join(tracks.Select(t => t.AlbumArtist));
        if (artists.Length > 0) details.Add(new("アーティスト", artists));
        var formats = Join(tracks.Select(t => $"{t.Format} ({t.Spec})"));
        if (formats.Length > 0) details.Add(new("音質・形式", formats));
        if (totalSec > 0) details.Add(new("合計再生時間", AudioFormats.FormatTotalDuration(totalSec)));
        details.Add(new("合計サイズ", FileSizeConverter.Format(totalBytes)));
        details.Add(new("歌詞", missingLyrics > 0
            ? $"{lyricsCount:N0} / {tracks.Count:N0} 曲（未取得 {missingLyrics:N0} 曲）"
            : $"{lyricsCount:N0} / {tracks.Count:N0} 曲"));
        if (_deviceSummary != null)
            details.Add(new("プレイヤー転送", EffectiveSelectedPresence.DetailText));

        SelectedDetails = details;
        SelectedLyrics = string.Empty;
        SelectedLyricsSource = string.Empty;
        OnPropertyChanged(nameof(HasSelectedLyrics));

        var rep = _selected ?? SelectedItems.FirstOrDefault();
        Preview = rep?.Thumbnail;
        if (rep?.Track is { Exists: true } t0)
        {
            var cts = new CancellationTokenSource();
            _previewCts = cts;
            try
            {
                var img = await ArtworkLoader.LoadAsync(t0.CurrentPath, t0.CoverImagePath, decodeWidth: 640, cts.Token);
                if (!cts.IsCancellationRequested && img != null) Preview = img;
            }
            catch (OperationCanceledException) { }
        }
    }

    private async Task LoadTrackPreviewAsync(LibraryTrack t, Domain.Entities.DevicePresence presence, ImageSource? fallbackThumbnail)
    {
        var m = t.Asset.Metadata;
        var details = new List<KeyValuePair<string, string>>
        {
            new("曲名", t.Title),
            new("アーティスト", t.Artist),
            new("アルバムアーティスト", t.AlbumArtist),
            new("アルバム", t.Album),
        };
        if (!string.IsNullOrWhiteSpace(t.Series))
            details.Add(new("作品 / シリーズ", t.Series));
        if (t.IsOffVocal || t.IsTvSize)
            details.Add(new("区分", string.Join(" / ", new[] { t.IsOffVocal ? "Off Vocal / Inst" : null, t.IsTvSize ? "TV / Short Size" : null }.Where(x => x != null))));
        if (m?.TrackNumber is > 0)
            details.Add(new("トラック", m.TrackTotal is > 0 ? $"{m.TrackNumber} / {m.TrackTotal}" : m.TrackNumber.Value.ToString()));
        if (m?.DiscNumber is > 0)
            details.Add(new("ディスク", m.DiscTotal is > 0 ? $"{m.DiscNumber} / {m.DiscTotal}" : m.DiscNumber.Value.ToString()));
        if (t.Year is > 0)
            details.Add(new("発売年", m?.OriginalYear is > 0 && m.OriginalYear != t.Year ? $"{t.Year}（初出 {m.OriginalYear}）" : t.Year.Value.ToString()));
        if (t.Genre != "Unknown")
            details.Add(new("ジャンル", t.Genre));

        details.Add(new("音質・形式", $"{AudioFormats.QualityDisplayName(t.QualityTier)} / {t.Format} ({t.Spec})"));
        var techParts = new List<string>();
        if (m?.SampleRate is > 0) techParts.Add(AudioFormats.FormatSampleRate(m.SampleRate));
        if (m?.BitDepth is > 0) techParts.Add($"{m.BitDepth}bit");
        if (m?.Bitrate is > 0) techParts.Add($"{m.Bitrate}kbps" + (m.IsVbr ? " VBR" : ""));
        if (m?.Channels is > 0) techParts.Add(AudioFormats.FormatChannels(m.Channels));
        if (techParts.Count > 0)
            details.Add(new("詳細仕様", string.Join(" / ", techParts)));
        if ((m?.DurationSeconds ?? 0) > 0)
            details.Add(new("再生時間", AudioFormats.FormatDuration(m!.DurationSeconds)));
        details.Add(new("サイズ", FileSizeConverter.Format(t.Asset.FileSize)));

        if (!string.IsNullOrWhiteSpace(m?.ReplayGainAlbumGain) || !string.IsNullOrWhiteSpace(m?.ReplayGainTrackGain))
            details.Add(new("ReplayGain", $"Track: {m?.ReplayGainTrackGain ?? "-"} / Album: {m?.ReplayGainAlbumGain ?? "-"}"));
        if (!string.IsNullOrWhiteSpace(m?.DynamicRange))
            details.Add(new("DR", m!.DynamicRange!));
        if (!string.IsNullOrWhiteSpace(m?.Composer))
            details.Add(new("作曲家", m!.Composer!));
        if (!string.IsNullOrWhiteSpace(m?.Arranger))
            details.Add(new("編曲家", m!.Arranger!));
        if (!string.IsNullOrWhiteSpace(m?.Lyricist))
            details.Add(new("作詞家", m!.Lyricist!));
        if (!string.IsNullOrWhiteSpace(m?.Conductor))
            details.Add(new("指揮者", m!.Conductor!));
        if (!string.IsNullOrWhiteSpace(m?.Label))
            details.Add(new("レーベル", m!.Label!));
        if (!string.IsNullOrWhiteSpace(m?.CatalogNumber))
            details.Add(new("カタログ番号", m!.CatalogNumber!));
        if (t.Rating > 0)
            details.Add(new("レーティング", new string('★', t.Rating)));

        var companions = new List<string>();
        if (t.CoverImagePath != null) companions.Add($"外部ジャケ ({Path.GetFileName(t.CoverImagePath)})");
        else if (m?.HasEmbeddedArt == true) companions.Add("埋め込みジャケ");
        if (t.LyricsFilePath != null) companions.Add($"歌詞 ({Path.GetFileName(t.LyricsFilePath)})");
        else if (m?.HasEmbeddedLyrics == true) companions.Add(m.HasSyncedLyrics ? "埋め込み同期歌詞" : "埋め込み歌詞");
        if (t.HasCueSheet) companions.Add("CUE");
        if (t.HasRipLog) companions.Add("LOG");
        details.Add(new("付属情報", companions.Count > 0 ? string.Join(" / ", companions) : "なし"));
        if (_deviceSummary != null)
            details.Add(new("プレイヤー転送", presence.DetailText));
        details.Add(new("場所", t.CurrentPath));

        SelectedDetails = details;
        Preview = fallbackThumbnail;

        var cts = new CancellationTokenSource();
        _previewCts = cts;

        var artTask = t.Exists
            ? ArtworkLoader.LoadAsync(t.CurrentPath, t.CoverImagePath, decodeWidth: 640, cts.Token)
            : Task.FromResult<ImageSource?>(null);
        var lyricsTask = Task.Run(() => _service.LoadLyricsText(t), cts.Token);

        try
        {
            var img = await artTask;
            if (!cts.IsCancellationRequested && img != null) Preview = img;

            var (lyricsText, sourceLabel) = await lyricsTask;
            if (!cts.IsCancellationRequested)
            {
                SelectedLyrics = lyricsText ?? string.Empty;
                SelectedLyricsSource = sourceLabel;
                OnPropertyChanged(nameof(HasSelectedLyrics));
            }
        }
        catch (OperationCanceledException) { }
    }

    private void ClearFilters()
    {
        _suppressApply = true;
        try
        {
            _includeDuplicates  = false;
            _includeMissing     = false;
            _artist  = null;
            _album   = null;
            _genre   = null;
            _series  = null;
            _quality = null;
            _format  = null;
            _rating  = null;
            _deviceFilter = "プレイヤー: すべて";
            _yearFromText = string.Empty;
            _yearToText   = string.Empty;
            _search       = string.Empty;
            _onlyWithLyrics     = false;
            _onlyWithoutLyrics  = false;
            _onlyWithoutArtwork = false;
            _hideOffVocal       = false;
            OnPropertiesChanged(nameof(DeviceFilter), nameof(YearFromText), nameof(YearToText), nameof(YearFilterError), nameof(Search),
                nameof(OnlyWithLyrics), nameof(OnlyWithoutLyrics), nameof(OnlyWithoutArtwork), nameof(HideOffVocal), nameof(IncludeDuplicates), nameof(IncludeMissing));
        }
        finally
        {
            _suppressApply = false;
        }
        PopulateFacets();
        ApplyFilters();
    }

    private void ClearCache()
    {
        var bytes = ArtworkLoader.DiskCacheBytes();
        if (!Dialogs.Confirm($"ジャケット画像のサムネイルキャッシュ（{FileSizeConverter.Format(bytes)}）を削除しますか？\n（楽曲やジャケット本体は消えません）", "キャッシュの削除", action: "削除する"))
            return;
        ArtworkLoader.ClearDiskCache();
        Status = "サムネイルキャッシュを削除しました";
    }

    private void ExportCsv()
    {
        var path = Dialogs.SaveFile("ライブラリを CSV で保存", "CSV ファイル|*.csv", $"music_library_{DateTime.Now:yyyyMMdd_HHmm}.csv");
        if (path == null) return;
        try
        {
            CsvExporter.Export(path, _filteredTracks.Select(x => x.Track.Asset));
            Status = $"CSV を保存しました: {path}";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"CSV を保存できませんでした:\n{ex.Message}");
        }
    }

    private LibraryItemViewModel? ResolveItem(object? p) => p as LibraryItemViewModel ?? Selected;
    private bool CanOpenItem(object? p) => ResolveItem(p) is { Exists: true };
    private void OpenItem(object? p)
    {
        if (ResolveItem(p) is not { Exists: true } item) return;
        if (item.Album is { } album)
        {
            var first = album.OrderedTracks.FirstOrDefault(t => t.Exists);
            if (first != null)
                Shell.OpenWithDefaultApp(first.CurrentPath);
            return;
        }
        Shell.OpenWithDefaultApp(item.CurrentPath);
    }

    private void ShowItemInExplorer(object? p)
    {
        if (ResolveItem(p) is not { } item) return;
        if (item.Album is { } album && Directory.Exists(album.Folder)) Shell.OpenFolder(album.Folder);
        else Shell.ShowInExplorer(item.CurrentPath);
    }


    // ===== 自分で用意した歌詞ファイルを曲に設定する =====

    private CustomLyricsService? _customLyrics;
    private UndoService? _undoService;
    private (string TrackPath, string RunId, string TrackTitle)? _lastCustomLyrics;
    private bool _isSettingCustomLyrics;

    public ICommand PickCustomLyricsCommand { get; private set; } = null!;
    public ICommand UndoCustomLyricsCommand { get; private set; } = null!;

    public bool CanUndoCustomLyrics => _lastCustomLyrics != null;
    public string UndoCustomLyricsLabel => _lastCustomLyrics is { } l ? $"歌詞の設定を元に戻す（{l.TrackTitle}）" : "";

    /// <summary>歌詞ファイルの設定と、その取り消しに使うサービスをつなぐ</summary>
    public void ConnectCustomLyrics(CustomLyricsService customLyrics, UndoService undoService)
    {
        _customLyrics = customLyrics;
        _undoService = undoService;
        CommandManager.InvalidateRequerySuggested();
    }

    private LibraryTrack? CustomLyricsTarget =>
        HasMultipleSelection ? null : (_activeAlbumTrack?.Track ?? _selected?.Track) is { Exists: true } t ? t : null;

    private void InitCustomLyricsCommands()
    {
        PickCustomLyricsCommand = new AsyncRelayCommand(PickCustomLyricsAsync,
            () => _customLyrics != null && !_isSettingCustomLyrics && CustomLyricsTarget != null);
        UndoCustomLyricsCommand = new AsyncRelayCommand(UndoCustomLyricsAsync,
            () => _undoService != null && !_isSettingCustomLyrics && _lastCustomLyrics != null);
    }

    private async Task PickCustomLyricsAsync()
    {
        var track = CustomLyricsTarget;
        if (_customLyrics == null || track == null) return;

        var picked = Dialogs.PickFile($"「{track.Title}」に使う歌詞ファイルを選択",
            "歌詞ファイル (*.lrc;*.txt;*.krc;*.srt;*.vtt)|*.lrc;*.txt;*.krc;*.srt;*.vtt|すべてのファイル (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(picked)) return;
        if (!CustomLyricsService.IsSupported(picked))
        {
            Dialogs.Info("歌詞ファイルとして使えるのは .lrc（時間付き）/ .txt（テキスト）/ .krc / .srt / .vtt です。", "歌詞ファイルを選べません");
            return;
        }

        var pickedFull = Path.GetFullPath(picked);
        var existing = CustomLyricsService.ExistingLyricsFiles(track.CurrentPath)
            .Where(p => !PathUtil.Comparer.Equals(Path.GetFullPath(p), pickedFull))
            .ToList();
        var target = CustomLyricsService.TargetPathFor(track.CurrentPath, picked);
        var message = $"「{track.Title}」の歌詞に次のファイルを使いますか？\n\n{picked}\n\n曲の隣に「{Path.GetFileName(target)}」としてコピーします（選んだファイルはそのまま残ります）。";
        if (existing.Count > 0)
            message += $"\n\n今ある歌詞ファイル（{string.Join("、", existing.Select(Path.GetFileName))}）は削除せず退避フォルダへ移します。"
                + "\nあとで「歌詞の設定を元に戻す」で元に戻せます。";
        if (!Dialogs.Confirm(message, "歌詞ファイルの設定", warning: existing.Count > 0, action: "設定する")) return;

        // 歌詞ファイルを書き換えるので、同じフォルダを移動する処理などと重なる場合だけ止める
        using var reservation = FileReservations.TryReserve("歌詞ファイルの設定", FileAccessKind.Write,
            existing.Append(target).Append(picked));
        if (reservation == null) return;

        _isSettingCustomLyrics = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var backupRoot = Path.Combine(AppPaths.DataDirectory, "lyrics_backup");
            var res = await _customLyrics.AttachAsync(track.CurrentPath, picked, backupRoot);
            if (res.Unchanged)
            {
                Status = $"「{track.Title}」には同じ歌詞が設定済みです。";
                return;
            }

            _lastCustomLyrics = (track.CurrentPath, res.RunId!, track.Title);
            OnPropertiesChanged(nameof(CanUndoCustomLyrics), nameof(UndoCustomLyricsLabel));
            Status = $"「{track.Title}」の歌詞を設定しました: {Path.GetFileName(res.LyricsPath)}"
                + (res.MovedAway.Count > 0 ? $"（前の歌詞は {Path.GetDirectoryName(res.MovedAway[0])} へ退避）" : "");

            await AfterLyricsFileChangedAsync(track.CurrentPath);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"歌詞ファイルを設定できませんでした:\n{ex.Message}");
        }
        finally
        {
            _isSettingCustomLyrics = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task UndoCustomLyricsAsync()
    {
        if (_undoService == null || _lastCustomLyrics is not { } last) return;
        if (!Dialogs.Confirm($"「{last.TrackTitle}」の歌詞を、設定する前の状態に戻しますか？\n\n設定した歌詞ファイルは、その後に書き換えていなければ取り除き、退避した歌詞を元の場所へ戻します。",
                "歌詞の設定を元に戻す", action: "元に戻す"))
            return;

        _isSettingCustomLyrics = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            var res = await _undoService.UndoAsync(last.RunId, outputRoot: null);
            _lastCustomLyrics = null;
            OnPropertiesChanged(nameof(CanUndoCustomLyrics), nameof(UndoCustomLyricsLabel));
            Status = res.Failed == 0 && res.Skipped == 0
                ? $"「{last.TrackTitle}」の歌詞を元に戻しました。"
                : $"「{last.TrackTitle}」の歌詞を一部だけ元に戻しました（戻せなかったもの {res.Skipped + res.Failed} 件。詳しくはログを確認してください）。";
            if (res.Failed > 0 || res.Skipped > 0)
                Dialogs.Info(string.Join("\n", res.Log.Select(l => l.Message).Take(10)), "歌詞の設定を元に戻す");
            await AfterLyricsFileChangedAsync(last.TrackPath);
        }
        catch (FileReservationConflictException ex)
        {
            Dialogs.Info(ex.Message, FileReservations.ConflictTitle);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"歌詞を元に戻せませんでした:\n{ex.Message}");
        }
        finally
        {
            _isSettingCustomLyrics = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>歌詞ファイルが変わったあと: ライブラリを読み直し、プレイヤーにある曲は「PC で更新あり」として同期できるようにする</summary>
    private async Task AfterLyricsFileChangedAsync(string trackPath)
    {
        await ReloadAsync();
        _ = LoadActivePreviewAndLyricsAsync();
        if (_player != null) await _player.RefreshComparisonAfterTagEditAsync([trackPath]);
    }

    private void OpenLyrics()
    {
        var lp = (_activeAlbumTrack?.Track ?? _selected?.Track)?.LyricsFilePath;
        if (lp != null && File.Exists(lp))
            Shell.OpenWithDefaultApp(lp);
    }

    private void CopyItemPath(object? p)
    {
        if (ResolveItem(p) is not { } item) return;
        CopyPathText(item.Album?.Folder ?? item.CurrentPath);
    }

    private void CopyPathText(string path)
    {
        try
        {
            System.Windows.Clipboard.SetText(path);
            Status = "パスをクリップボードへコピーしました";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"クリップボードへコピーできませんでした:\n{ex.Message}");
        }
    }

    // ===================== DAP 照合・右クリック・収録曲ワークスペース操作 =====================

    private async Task ScanPlayersAsync()
    {
        if (_player == null) return;
        if (!_player.HasStorages)
        {
            await _player.RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
            if (!_player.HasStorages)
            {
                Dialogs.Info(
                    "接続中のオーディオプレイヤーが見つかりませんでした。\n" +
                    "プレイヤーを USB 接続するか、「プレイヤー」タブでフォルダを手動登録してください。",
                    "プレイヤー未接続");
                _openPlayerTabCallback?.Invoke();
            }
            return;
        }
        await _player.ScanAndCompareAsync();
    }

    private void PlayAlbumTrack(object? p)
    {
        var row = p as AlbumTrackRowViewModel ?? _activeAlbumTrack;
        if (row is { Exists: true })
            Shell.OpenWithDefaultApp(row.Track.CurrentPath);
    }

    private void CheckAllAlbumTracks()
    {
        foreach (var row in AlbumTracks)
            if (row.Exists) row.SetCheckedSilent(true);
        OnAlbumTrackCheckedChanged();
    }

    private void UncheckAllAlbumTracks()
    {
        foreach (var row in AlbumTracks)
            row.SetCheckedSilent(false);
        OnAlbumTrackCheckedChanged();
    }

    private void CheckUntransferredAlbumTracks()
    {
        foreach (var row in AlbumTracks)
            row.SetCheckedSilent(row.Exists && !row.IsTransferredOnDevice);
        OnAlbumTrackCheckedChanged();
    }

    private void CheckMissingLyricsAlbumTracks()
    {
        foreach (var row in AlbumTracks)
            row.SetCheckedSilent(row.IsMissingVocalLyrics);
        OnAlbumTrackCheckedChanged();
    }

    private void OpenTagManagerFromHub()
    {
        var tracks = GetActiveActionTracks();
        if (tracks.Count > 0 && OpenInTagManagerRequested != null)
            OpenInTagManagerRequested.Invoke(this, (tracks, TagManagerOpenAction.TagTable));
        else
            _openTagManagerTabCallback?.Invoke();
    }

    private void RequestOpenInTagManager(IReadOnlyList<LibraryTrack>? tracks, TagManagerOpenAction action)
    {
        if (tracks == null || tracks.Count == 0) return;
        OpenInTagManagerRequested?.Invoke(this, (tracks, action));
    }

    /// <summary>アルバムカード右下の小型ボタン用（クリックしたそのカード単体の歌詞を即ダウンロード）</summary>
    private async Task DownloadSingleItemLyricsAsync(object? p)
    {
        if (_tagManager == null || ResolveItem(p) is not { Exists: true } item) return;
        bool skipExisting = item.IsAlbum || !item.Track.HasAnyLyrics;
        var summary = await _tagManager.DownloadLyricsForTracksAsync(
            item.Tracks,
            sourceDescription: item.Title,
            skipExisting: skipExisting,
            confirm: false);
        if (!string.IsNullOrWhiteSpace(summary))
            Status = summary;
    }

    /// <summary>右クリックメニュー用（複数選択中なら全選択アルバム、単一ならそのカードの歌詞をダウンロード）</summary>
    private async Task DownloadItemLyricsAsync(object? p)
    {
        if (_tagManager == null) return;
        var tracks = GetContextTracks(p);
        if (tracks.Count == 0) return;
        var item = ResolveItem(p);
        bool isMulti = HasMultipleSelection && (item == null || item.IsSelected);
        bool skipExisting = isMulti || tracks.Count > 1 || !tracks[0].HasAnyLyrics;
        var summary = await _tagManager.DownloadLyricsForTracksAsync(
            tracks,
            sourceDescription: GetContextDescription(p),
            skipExisting: skipExisting,
            confirm: isMulti);
        if (!string.IsNullOrWhiteSpace(summary))
            Status = summary;
    }

    private async Task DownloadVisibleLyricsAsync()
    {
        if (_tagManager == null) return;
        var tracks = _filteredTracks.Select(i => i.Track).ToList();
        var summary = await _tagManager.DownloadLyricsForTracksAsync(
            tracks,
            sourceDescription: "表示中のライブラリ",
            skipExisting: true,
            confirm: true);
        if (!string.IsNullOrWhiteSpace(summary))
            Status = summary;
    }

    private async Task DownloadActionTargetLyricsAsync()
    {
        if (_tagManager == null) return;
        var tracks = GetActiveActionTracks();
        if (tracks.Count == 0) return;
        // 単曲フォーカスかつ既に歌詞ありなら再取得を試す。複数曲・アルバム全体・複数アルバムは未取得曲を対象にする
        bool skipExisting = tracks.Count > 1 || !tracks[0].HasAnyLyrics;
        var summary = await _tagManager.DownloadLyricsForTracksAsync(
            tracks,
            sourceDescription: GetActiveActionDescription(),
            skipExisting: skipExisting,
            confirm: HasMultipleSelection);
        if (!string.IsNullOrWhiteSpace(summary))
            Status = summary;
    }

    private void OpenActionTarget()
    {
        if (!HasMultipleSelection && _activeAlbumTrack is { Exists: true } row)
        {
            Shell.OpenWithDefaultApp(row.Track.CurrentPath);
            return;
        }
        OpenItem(Selected);
    }

    private void ShowActionTargetInExplorer()
    {
        if (!HasMultipleSelection && _activeAlbumTrack is { Exists: true } row)
        {
            Shell.ShowInExplorer(row.Track.CurrentPath);
            return;
        }
        ShowItemInExplorer(Selected);
    }

    private void CopyActionTargetPath()
    {
        if (!HasMultipleSelection && _activeAlbumTrack != null) CopyPathText(_activeAlbumTrack.Track.CurrentPath);
        else if (Selected != null) CopyPathText(Selected.Album?.Folder ?? Selected.CurrentPath);
    }

    private async Task TransferSelectedToStorageAsync(DeviceStorageItemViewModel? storage)
    {
        if (_player == null || storage == null) return;
        var tracks = GetSelectedItemsTracks();
        if (tracks.Count == 0) return;
        await _player.TransferTracksToStorageAsync(tracks, storage, GetSelectedItemsDescription());
    }

    private async Task AutoSplitTransferSelectedAsync()
    {
        if (_player == null) return;
        var tracks = GetSelectedItemsTracks();
        if (tracks.Count == 0) return;
        await _player.AutoSplitTransferTracksAsync(tracks, GetSelectedItemsDescription());
    }

    private async Task TransferSelectedToDefaultAsync()
    {
        if (_player == null) return;
        var tracks = GetSelectedItemsTracks();
        if (tracks.Count == 0) return;
        await TransferTracksToDefaultStorageAsync(tracks, GetSelectedItemsDescription());
    }

    private async Task TransferActionTargetToStorageAsync(DeviceStorageItemViewModel? storage)
    {
        if (_player == null || storage == null) return;
        var tracks = GetActiveActionTracks();
        if (tracks.Count == 0) return;
        await _player.TransferTracksToStorageAsync(tracks, storage, GetActiveActionDescription());
    }

    private async Task AutoSplitTransferActionTargetAsync()
    {
        if (_player == null) return;
        var tracks = GetActiveActionTracks();
        if (tracks.Count == 0) return;
        await _player.AutoSplitTransferTracksAsync(tracks, GetActiveActionDescription());
    }

    private async Task TransferActionTargetToDefaultAsync()
    {
        if (_player == null) return;
        var tracks = GetActiveActionTracks();
        if (tracks.Count == 0) return;
        await TransferTracksToDefaultStorageAsync(tracks, GetActiveActionDescription());
    }

    private async Task SyncUpdatedSelectedToPlayerAsync()
    {
        if (_player == null) return;
        var tracks = GetSelectedItemsTracks();
        if (tracks.Count == 0) return;
        await _player.SyncUpdatedTracksForSubsetAsync(tracks, GetSelectedItemsDescription());
    }

    private async Task SyncUpdatedActionTargetToPlayerAsync()
    {
        if (_player == null) return;
        var tracks = GetActiveActionTracks();
        if (tracks.Count == 0) return;
        await _player.SyncUpdatedTracksForSubsetAsync(tracks, GetActiveActionDescription());
    }

    private async Task TransferTracksToDefaultStorageAsync(IReadOnlyList<LibraryTrack> tracks, string description)
    {
        if (_player == null || tracks.Count == 0) return;
        if (!_player.HasStorages)
            await _player.RefreshDevicesAsync(notify: false);

        var target = _player.TransferTargetStorage ?? _player.Storages.FirstOrDefault();
        if (target == null)
        {
            Dialogs.Info(
                "接続中のオーディオプレイヤーが見つかりませんでした。\n" +
                "プレイヤーを接続するか、「プレイヤー」タブでフォルダを手動登録してください。",
                "プレイヤー未接続");
            _openPlayerTabCallback?.Invoke();
            return;
        }
        await _player.TransferTracksToStorageAsync(tracks, target, description);
    }

    /// <summary>選んでいる項目の行（スクロール用）</summary>
    public IReadOnlyList<LibraryItemViewModel>? SelectedRow =>
        _selected != null && _filtered.IndexOf(_selected) is var i and >= 0 ? RowContaining(i) : null;

    // ===================== アルバムの詳細 =====================

    private async Task LoadAlbumPreviewAsync(LibraryItemViewModel item, LibraryAlbum album)
    {
        static string Join(IEnumerable<string?> values, int max = 3)
        {
            var list = values.Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return list.Count <= max ? string.Join(" / ", list) : string.Join(" / ", list.Take(max)) + $" ほか {list.Count - max}";
        }

        var details = new List<KeyValuePair<string, string>>
        {
            new("アルバム", album.Album),
            new("アルバムアーティスト", album.AlbumArtist),
        };
        if (album.Year is > 0) details.Add(new("発売年", album.Year.Value.ToString()));
        var series = Join(album.Tracks.Select(t => t.Series));
        if (series.Length > 0) details.Add(new("作品 / シリーズ", series));
        var genre = Join(album.Tracks.Select(t => t.Genre));
        if (genre.Length > 0) details.Add(new("ジャンル", genre));
        details.Add(new("曲数", $"{album.Tracks.Count:N0} 曲"));
        details.Add(new("音質・形式", Join(album.Tracks.Select(t => $"{t.Format} ({t.Spec})"))));
        if (album.TotalSeconds > 0) details.Add(new("再生時間", AudioFormats.FormatTotalDuration(album.TotalSeconds)));
        details.Add(new("サイズ", FileSizeConverter.Format(album.TotalBytes)));
        var label = Join(album.Tracks.Select(t => t.Asset.Metadata?.Label));
        if (label.Length > 0) details.Add(new("レーベル", label));
        var catalog = Join(album.Tracks.Select(t => t.Asset.Metadata?.CatalogNumber));
        if (catalog.Length > 0) details.Add(new("カタログ番号", catalog));
        var lyricsSummary = album.MissingLyricsTrackCount > 0
            ? $"{album.LyricsTrackCount:N0} / {album.Tracks.Count:N0} 曲（未取得 {album.MissingLyricsTrackCount:N0} 曲）"
            : $"{album.LyricsTrackCount:N0} / {album.Tracks.Count:N0} 曲";
        details.Add(new("歌詞", lyricsSummary));
        if (_deviceSummary != null)
            details.Add(new("プレイヤー転送", item.DevicePresence.DetailText));
        details.Add(new("場所", album.Folder));

        SelectedDetails = details;
        SelectedLyrics = string.Empty;
        SelectedLyricsSource = string.Empty;
        OnPropertyChanged(nameof(HasSelectedLyrics));
        Preview = item.Thumbnail;

        var cts = new CancellationTokenSource();
        _previewCts = cts;
        var t0 = album.Representative;
        if (!t0.Exists) return;
        try
        {
            var img = await ArtworkLoader.LoadAsync(t0.CurrentPath, t0.CoverImagePath, decodeWidth: 640, cts.Token);
            if (!cts.IsCancellationRequested && img != null) Preview = img;
        }
        catch (OperationCanceledException) { }
    }

    // ===================== タグ編集 =====================

    private static readonly (string Key, string Label)[] EditableTags =
    [
        ("Title", "曲名"), ("Artist", "アーティスト"), ("AlbumArtist", "アルバムアーティスト"), ("Album", "アルバム"),
        ("Year", "発売年"), ("Genre", "ジャンル"), ("Grouping", "作品 / シリーズ"), ("Composer", "作曲"),
        ("Arranger", "編曲"), ("Lyricist", "作詞"), ("Label", "レーベル"), ("CatalogNumber", "カタログ番号"),
    ];

    private static string? TagValue(LibraryTrack t, string key)
    {
        var m = t.Asset.Metadata;
        return key switch
        {
            "Title"         => m?.Title,
            "Artist"        => m?.Artist,
            "AlbumArtist"   => m?.AlbumArtist,
            "Album"         => m?.Album,
            "Year"          => m?.Year is > 0 ? m.Year.Value.ToString() : null,
            "Genre"         => m?.Genre,
            "Grouping"      => m?.Grouping,
            "Composer"      => m?.Composer,
            "Arranger"      => m?.Arranger,
            "Lyricist"      => m?.Lyricist,
            "Label"         => m?.Label,
            "CatalogNumber" => m?.CatalogNumber,
            _ => null,
        };
    }

    private void LoadTagEditor(IReadOnlyList<LibraryTrack> tracks)
    {
        _editTargets = tracks.Where(t => t.Exists).ToList();
        EditFields.Clear();
        if (_editTargets.Count > 0)
        {
            foreach (var (key, label) in EditableTags)
            {
                var values = _editTargets.Select(t => (TagValue(t, key) ?? "").Trim()).Distinct(StringComparer.Ordinal).ToList();
                bool mixed = values.Count > 1;
                // 曲名は 1 曲のときだけ編集できる
                bool enabled = key != "Title" || _editTargets.Count == 1;
                EditFields.Add(new TagEditField(key, label, mixed ? "" : values[0], mixed, enabled));
            }
        }
        OnPropertiesChanged(nameof(CanEditTags), nameof(EditTargetText));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task SaveTagsAsync()
    {
        if (_enrichment == null || _editTargets.Count == 0) return;
        var changed = EditFields.Where(f => f.IsChanged).ToList();
        if (changed.Count == 0) return;

        int? year = null;
        if (changed.FirstOrDefault(f => f.Key == "Year") is { } yf)
        {
            if (!int.TryParse(yf.Value.Trim(), out var y) || y < 1000 || y > 9999)
            {
                Dialogs.Error("発売年は 4 桁の数字で入力してください（空欄にはできません）。");
                return;
            }
            year = y;
        }
        string? V(string key) => changed.FirstOrDefault(f => f.Key == key)?.Value.Trim();

        var summary = string.Join("、", changed.Select(f => $"{f.Label}: {(string.IsNullOrWhiteSpace(f.Value) ? "（空欄）" : f.Value.Trim())}"));
        if ((_prefs?.ConfirmBeforeTagWrite ?? true) && !Dialogs.Confirm(
                $"{_editTargets.Count:N0} 曲のタグを書き換えます。\n\n{summary}\n\n" +
                "書き換え前のタグは保存されるため、「タグ変更を元に戻す」から復元できます。",
                "タグの書き換え", action: "書き換える"))
            return;

        var patch = new Domain.Entities.TagPatch
        {
            Title = V("Title"), Artist = V("Artist"), AlbumArtist = V("AlbumArtist"), Album = V("Album"), Year = year,
            Genre = V("Genre"), Grouping = V("Grouping"), Composer = V("Composer"), Arranger = V("Arranger"),
            Lyricist = V("Lyricist"), Label = V("Label"), CatalogNumber = V("CatalogNumber"),
        };
        var targets = _editTargets.Select(t => (t.Asset, t.CurrentPath, patch)).ToList();
        var editedPaths = targets.Select(t => t.CurrentPath).ToList();

        IsSavingTags = true;
        try
        {
            var label = _editTargets.Count == 1 ? _editTargets[0].Title : $"{_editTargets.Count} 曲";
            var res = await _enrichment.ApplyPatchesAsync(targets, $"ライブラリでタグ編集 ({label})", onlyFillEmpty: false);
            Status = res.Messages.FirstOrDefault() ?? "タグを書き換えました";
            if (res.FailedTracks > 0)
                Dialogs.Error(string.Join("\n", res.Messages.Take(15)), "一部のタグを書き換えられませんでした");
            await ReloadAsync();
            if (_afterTagsSaved != null) await _afterTagsSaved(editedPaths);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"タグを書き換えられませんでした:\n{ex.Message}");
        }
        finally
        {
            IsSavingTags = false;
        }
    }
}
