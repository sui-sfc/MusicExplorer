using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Input;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.Converters;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

/// <summary>プレイヤーの 1 ストレージカード（内蔵 / microSD / USB / 登録フォルダ）</summary>
public sealed class DeviceStorageItemViewModel : ViewModelBase
{
    private bool _isIncluded = true;
    private int? _scannedTrackCount;

    public IDeviceStorage Storage { get; }
    public bool IsCustomRegistered { get; }

    public DeviceStorageItemViewModel(IDeviceStorage storage, bool isCustomRegistered)
    {
        Storage = storage;
        IsCustomRegistered = isCustomRegistered;
    }

    public DeviceStorageInfo Info => Storage.Info;
    public string Id => Info.Id;
    public string DeviceName => Info.DeviceName;
    public string StorageName => Info.StorageName;
    public string DisplayLabel => Info.DisplayLabel;
    public string KindDisplay => Info.KindDisplay;
    public DeviceStorageKind Kind => Info.Kind;
    public string ConnectionBadge => Info.Connection == DeviceConnectionKind.Mtp ? "MTP" : "USB / フォルダ";
    public string FullLabel => $"{Info.DeviceName} — {Info.StorageName} ({Info.DisplayLabel})";

    public double UsedRatio => Info.UsedRatio;
    public bool HasCapacityInfo => Info.TotalBytes > 0;
    public string CapacityText => Info.TotalBytes > 0
        ? $"空き {FileSizeConverter.Format(Info.FreeBytes)} / {FileSizeConverter.Format(Info.TotalBytes)}"
        : Info.RootPath;

    public bool IsIncluded
    {
        get => _isIncluded;
        set => SetField(ref _isIncluded, value);
    }

    public int? ScannedTrackCount
    {
        get => _scannedTrackCount;
        set
        {
            if (SetField(ref _scannedTrackCount, value))
                OnPropertyChanged(nameof(TrackCountText));
        }
    }

    public string TrackCountText => ScannedTrackCount.HasValue
        ? $"{ScannedTrackCount.Value:N0} 曲"
        : "未スキャン";

    public override string ToString() => FullLabel;
}

/// <summary>プレイヤー転送キューのジョブ種別</summary>
public enum TransferJobKind
{
    ToStorage,
    AutoSplit,
    TagUpdateSync,
}

/// <summary>プレイヤー転送キューに積まれる 1 ジョブ（転送中の追加予約対応）</summary>
public sealed class QueuedTransferJob
{
    public string Id { get; } = Guid.NewGuid().ToString("N")[..8];
    public TransferJobKind Kind { get; init; }
    public DeviceStorageItemViewModel? TargetStorage { get; init; }
    public List<LibraryTrack> Tracks { get; init; } = [];
    public List<(LibraryTrack Track, IReadOnlyList<DeviceTrackFile> OutdatedTargets)> SyncItems { get; init; } = [];
    public string Description { get; init; } = string.Empty;
    public long TotalBytes { get; init; }

    /// <summary>このジョブが使うファイルの予約（キューから外れた・終わったら解除する）</summary>
    public IDisposable? Reservation { get; set; }

    public void ReleaseReservation()
    {
        Reservation?.Dispose();
        Reservation = null;
    }

    public int TrackCount => Kind == TransferJobKind.TagUpdateSync ? SyncItems.Count : Tracks.Count;
    public string KindLabel => Kind switch
    {
        TransferJobKind.AutoSplit     => "自動振り分け",
        TransferJobKind.TagUpdateSync => "タグ更新同期",
        _ => TargetStorage?.DisplayLabel ?? "プレイヤー",
    };

    public string SummaryText => string.IsNullOrWhiteSpace(Description)
        ? $"{KindLabel}: {TrackCount:N0} 曲 ({FileSizeConverter.Format(TotalBytes)})"
        : $"{KindLabel} ← {Description} ({TrackCount:N0} 曲 / {FileSizeConverter.Format(TotalBytes)})";
}

/// <summary>「プレイヤー」タブの比較一覧の 1 行</summary>
public sealed class PlayerComparisonRowViewModel : ViewModelBase
{
    private bool _isSelected;

    public PlayerComparisonItem Item { get; }

    public PlayerComparisonRowViewModel(PlayerComparisonItem item) => Item = item;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public DeviceSyncStatus SyncStatus => Item.SyncStatus;
    public string StatusDisplay => Item.SyncStatus switch
    {
        DeviceSyncStatus.Transferred              => $"転送済み ({Item.Presence.BadgeText})",
        DeviceSyncStatus.NeedsUpdate              => $"タグ更新あり ({Item.Presence.BadgeText})",
        DeviceSyncStatus.DuplicatedAcrossStorages => $"複数重複 ({Item.Presence.BadgeText})",
        DeviceSyncStatus.DeviceOnly               => $"プレイヤーのみ ({Item.DeviceOnlyFile?.StorageLabel ?? ""})",
        _ => "未転送",
    };

    public string StorageBadge => Item.StorageBadge;
    /// <summary>アルバム表示で PC と違う曲にだけ出す短い説明</summary>
    public string DiffText => Item.SyncStatus switch
    {
        DeviceSyncStatus.NeedsUpdate    => "PC で更新あり",
        DeviceSyncStatus.NotTransferred => "プレイヤーにない",
        DeviceSyncStatus.DeviceOnly     => "PC にない",
        _ => "",
    };
    public string Artist => Item.Artist;
    public string Album => Item.Album;
    public string Title => Item.Title;
    public string QualitySpec => Item.Spec != "-" ? $"{Item.Format} {Item.Spec}" : Item.Format;
    public long FileSize => Item.FileSize;
    public string FileSizeText => FileSizeConverter.Format(Item.FileSize);
    public string LocationPath => Item.LocationPath;
    public bool IsOnInternal => Item.Presence.IsOnInternal || Item.DeviceOnlyFile?.StorageKind == DeviceStorageKind.Internal;
    public bool IsOnMicroSd => Item.Presence.Matches.Any(m => m.StorageKind == DeviceStorageKind.MicroSd)
                               || Item.DeviceOnlyFile?.StorageKind == DeviceStorageKind.MicroSd;

    public bool Matches(string filter, string search)
    {
        bool ok = filter switch
        {
            "転送済み（どこかにあり）" => SyncStatus is DeviceSyncStatus.Transferred or DeviceSyncStatus.NeedsUpdate or DeviceSyncStatus.DuplicatedAcrossStorages,
            "タグ更新あり（要同期）"     => SyncStatus == DeviceSyncStatus.NeedsUpdate,
            "未転送"                     => SyncStatus == DeviceSyncStatus.NotTransferred,
            "内蔵にある"                 => IsOnInternal,
            "microSD にある"             => IsOnMicroSd,
            "複数ストレージに重複"       => SyncStatus == DeviceSyncStatus.DuplicatedAcrossStorages,
            "プレイヤーのみ（PC未登録）" => SyncStatus == DeviceSyncStatus.DeviceOnly,
            _ => true,
        };
        if (!ok) return false;
        if (string.IsNullOrWhiteSpace(search)) return true;
        var q = search.Trim();
        return Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Artist.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Album.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Item.FileName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || StorageBadge.Contains(q, StringComparison.OrdinalIgnoreCase)
            || LocationPath.Contains(q, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>「プレイヤー」タブ全体の ViewModel（複数ストレージ検出・転送状況比較・内蔵からのコピー・PCからの転送・キュー追加・タグ同期）</summary>
public sealed class PlayerViewModel : ViewModelBase
{
    private readonly IDeviceProvider _deviceProvider;
    private readonly LibraryService _libraryService;
    private readonly PlayerSyncService _syncService;
    private readonly UserPreferences _preferences;
    private readonly Func<string> _getLibraryRoot;
    private readonly Func<string> _getFolderTemplate;
    private readonly Func<bool> _getVerifyCopies;
    private readonly Action<string> _setInputDirectory;
    private readonly Action<IReadOnlyList<LogEntry>> _appendLogs;
    private readonly Action<string?, double, double, bool>? _reportActivity;

    private int _busyCount;
    private bool _isTransferring;
    private bool _isProcessingTransferQueue;
    private QueuedTransferJob? _currentTransferJob;
    private readonly HashSet<string> _recentlyEditedPaths = new(PathUtil.Comparer);
    /// <summary>最後にプレイヤー全体をスキャンしてから、転送などで変わったプレイヤー側のファイル（照合結果へ差分だけ反映する）</summary>
    private DeviceFileChanges _deviceChanges = new();
    /// <summary>差分の再照合を 1 つずつ順に行う（同時に走って古い結果で上書きしないように）</summary>
    private readonly SemaphoreSlim _recompareGate = new(1, 1);

    private string _statusText = "オーディオプレイヤーを USB 接続するか、内蔵 / microSD フォルダを追加して「スキャンして比較」を押してください。";
    private string _pullDirectory = string.Empty;
    private bool _copyCompanions = true;
    private bool _setInputAfterPull;
    private bool _fastDirectMove;
    private bool _excludeOffVocalOnTransfer;
    private bool _excludeTvSizeOnTransfer;
    private bool _optimizeArtworkForDap = true;
    private int _maxArtworkSizePx = 800;
    private string _pullScope = "プレイヤーのみ（PC未登録曲）";
    private DeviceStorageItemViewModel? _pullSourceStorage;
    private DeviceStorageItemViewModel? _transferTargetStorage;
    private string _filter = "すべて";
    private string _search = string.Empty;

    private int _totalLibraryTracks, _transferredCount, _needsUpdateCount, _notTransferredCount, _duplicatedCount, _deviceOnlyCount;
    private bool _hasComparison;
    private PlayerComparisonSummary? _lastSummary;
    private CancellationTokenSource? _cts;

    public event EventHandler<PlayerComparisonSummary?>? ComparisonUpdated;
    public event EventHandler<string>? DevicesChanged;
    public event EventHandler? BusyChanged;

    public PlayerViewModel(
        IDeviceProvider deviceProvider,
        LibraryService libraryService,
        PlayerSyncService syncService,
        UserPreferences preferences,
        Func<string> getLibraryRoot,
        Func<string> getFolderTemplate,
        Func<bool> getVerifyCopies,
        Action<string> setInputDirectory,
        Action<IReadOnlyList<LogEntry>> appendLogs,
        Action<string?, double, double, bool>? reportActivity = null)
    {
        _deviceProvider = deviceProvider;
        _libraryService = libraryService;
        _syncService = syncService;
        _preferences = preferences;
        _getLibraryRoot = getLibraryRoot;
        _getFolderTemplate = getFolderTemplate;
        _getVerifyCopies = getVerifyCopies;
        _setInputDirectory = setInputDirectory;
        _appendLogs = appendLogs;
        _reportActivity = reportActivity;

        _pullDirectory = preferences.PlayerPullDirectory;
        _fastDirectMove = preferences.FastDirectMove;
        _copyCompanions = preferences.PlayerCopyCompanions;
        _excludeOffVocalOnTransfer = preferences.PlayerExcludeOffVocal;
        _excludeTvSizeOnTransfer = preferences.PlayerExcludeTvSize;
        _optimizeArtworkForDap = preferences.PlayerOptimizeArtwork;
        _maxArtworkSizePx = ArtworkSizeOptions.Contains(preferences.PlayerMaxArtworkSizePx) ? preferences.PlayerMaxArtworkSizePx : 800;

        RowsView = CollectionViewSource.GetDefaultView(Rows);
        RowsView.Filter = obj => obj is PlayerComparisonRowViewModel row && row.Matches(_filter, _search);

        RefreshDevicesCommand       = new AsyncRelayCommand(() => RefreshDevicesAsync(notify: false), () => !IsBusy);
        ScanAndCompareCommand       = new AsyncRelayCommand(ScanAndCompareAsync, () => !IsBusy && Storages.Any(s => s.IsIncluded));
        StopCommand                 = new RelayCommand(Stop, () => IsBusy);
        AddInternalFolderCommand    = new AsyncRelayCommand(() => AddManualStorageAsync(DeviceStorageKind.Internal, "内蔵ストレージのフォルダを選択"), () => !IsBusy);
        AddMicroSdFolderCommand     = new AsyncRelayCommand(() => AddManualStorageAsync(DeviceStorageKind.MicroSd, "microSD / 外部ストレージのフォルダを選択"), () => !IsBusy);
        RemoveStorageCommand        = new AsyncRelayCommand(RemoveStorageAsync, p => !IsBusy && p is DeviceStorageItemViewModel { IsCustomRegistered: true });
        BrowsePullDirectoryCommand  = new RelayCommand(() => { if (Dialogs.PickFolder("保存先の PC フォルダを選択", PullDirectory) is { } d) PullDirectory = d; });
        OpenPullDirectoryCommand    = new RelayCommand(() => Shell.OpenFolder(PullDirectory), () => Directory.Exists(PullDirectory));
        CopyFromStorageToPcCommand  = new AsyncRelayCommand(() => TransferFromStorageToPcAsync(moveSource: false), () => !IsBusy && PullSourceStorage != null && HasComparison);
        MoveFromStorageToPcCommand  = new AsyncRelayCommand(() => TransferFromStorageToPcAsync(moveSource: true),  () => !IsBusy && PullSourceStorage != null && HasComparison);
        CopyBetweenStoragesCommand  = new AsyncRelayCommand(() => TransferBetweenStoragesAsync(moveSource: false), () => !IsBusy && PullSourceStorage != null && TransferTargetStorage != null && PullSourceStorage.Id != TransferTargetStorage.Id && HasComparison);
        MoveBetweenStoragesCommand  = new AsyncRelayCommand(() => TransferBetweenStoragesAsync(moveSource: true),  () => !IsBusy && PullSourceStorage != null && TransferTargetStorage != null && PullSourceStorage.Id != TransferTargetStorage.Id && HasComparison);
        TransferToPlayerCommand     = new AsyncRelayCommand(TransferToPlayerAsync, () => CanEnqueueTransfer && TransferTargetStorage != null && HasComparison);
        AutoSplitTransferCommand    = new AsyncRelayCommand(AutoSplitTransferAsync, () => CanEnqueueTransfer && Storages.Count(s => s.IsIncluded) >= 2 && HasComparison);
        SyncUpdatedTracksCommand    = new AsyncRelayCommand(SyncUpdatedTracksAsync, () => CanEnqueueTransfer && HasNeedsUpdateTracks);
        TransferPlaylistCommand     = new AsyncRelayCommand(TransferPlaylistAsync, () => !IsBusy && TransferTargetStorage != null);
        ClearTransferQueueCommand   = new RelayCommand(ClearTransferQueue, () => TransferQueue.Count > 0);
        RemoveQueuedJobCommand      = new RelayCommand(RemoveQueuedJob, p => p is QueuedTransferJob);
        SelectAllVisibleCommand     = new RelayCommand(() => { foreach (PlayerComparisonRowViewModel r in RowsView) r.IsSelected = true; OnPropertyChanged(nameof(TransferCapacitySummary)); });
        ClearSelectionCommand       = new RelayCommand(() => { foreach (var r in Rows) r.IsSelected = false; OnPropertyChanged(nameof(TransferCapacitySummary)); });
        OpenRowFileCommand          = new RelayCommand(p => { if (p is PlayerComparisonRowViewModel r && File.Exists(r.LocationPath)) Shell.OpenWithDefaultApp(r.LocationPath); });
        ShowRowInExplorerCommand    = new RelayCommand(p => { if (p is PlayerComparisonRowViewModel r && !string.IsNullOrEmpty(r.LocationPath)) Shell.ShowInExplorer(r.LocationPath); });
        InitAlbumCommands();
    }

    public ObservableCollection<DeviceStorageItemViewModel> Storages { get; } = [];
    public ObservableCollection<QueuedTransferJob> TransferQueue { get; } = [];
    public RangeObservableCollection<PlayerComparisonRowViewModel> Rows { get; } = [];
    public ICollectionView RowsView { get; }

    public IReadOnlyList<string> FilterOptions { get; } =
    [
        "すべて",
        "転送済み（どこかにあり）",
        "タグ更新あり（要同期）",
        "未転送",
        "内蔵にある",
        "microSD にある",
        "複数ストレージに重複",
        "プレイヤーのみ（PC未登録）",
    ];

    public IReadOnlyList<string> PullScopeOptions { get; } =
    [
        "プレイヤーのみ（PC未登録曲）",
        "チェックした曲",
        "このストレージの全曲",
    ];

    public ICommand RefreshDevicesCommand { get; }
    public ICommand ScanAndCompareCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand AddInternalFolderCommand { get; }
    public ICommand AddMicroSdFolderCommand { get; }
    public ICommand RemoveStorageCommand { get; }
    public ICommand BrowsePullDirectoryCommand { get; }
    public ICommand OpenPullDirectoryCommand { get; }
    public ICommand CopyFromStorageToPcCommand { get; }
    public ICommand MoveFromStorageToPcCommand { get; }
    public ICommand CopyBetweenStoragesCommand { get; }
    public ICommand MoveBetweenStoragesCommand { get; }
    public ICommand TransferToPlayerCommand { get; }
    public ICommand AutoSplitTransferCommand { get; }
    public ICommand SyncUpdatedTracksCommand { get; }
    public ICommand TransferPlaylistCommand { get; }
    public ICommand ClearTransferQueueCommand { get; }
    public ICommand RemoveQueuedJobCommand { get; }
    public ICommand SelectAllVisibleCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand OpenRowFileCommand { get; }
    public ICommand ShowRowInExplorerCommand { get; }

    public IReadOnlyList<int> ArtworkSizeOptions { get; } = [600, 800, 1000, 1200];

    public bool IsBusy => _busyCount > 0;
    public bool IsIdle => !IsBusy;
    public bool IsTransferring
    {
        get => _isTransferring;
        private set
        {
            if (SetField(ref _isTransferring, value))
            {
                OnPropertiesChanged(nameof(CanEnqueueTransfer), nameof(ShowTransferQueueBar));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    /// <summary>新規転送または実行中転送の末尾へのキュー追加が可能かどうか</summary>
    public bool CanEnqueueTransfer => !IsBusy || IsTransferring;
    public bool HasQueuedTransfers => TransferQueue.Count > 0;
    public bool ShowTransferQueueBar => IsTransferring || TransferQueue.Count > 0;
    public int QueuedJobCount => TransferQueue.Count;
    public int QueuedTrackCount => TransferQueue.Sum(j => j.TrackCount);
    public string CurrentTransferJobText => _currentTransferJob?.SummaryText ?? string.Empty;
    public string TransferQueueSummary => TransferQueue.Count == 0
        ? (IsTransferring ? "待機キューなし（追加で転送すると後ろに繋がります）" : string.Empty)
        : $"待機キュー {TransferQueue.Count:N0} 件（計 {QueuedTrackCount:N0} 曲）";

    public bool HasStorages => Storages.Count > 0;
    public bool HasMultipleStorages => Storages.Count >= 2;
    public bool HasComparison { get => _hasComparison; private set { if (SetField(ref _hasComparison, value)) { OnPropertiesChanged(nameof(TransferCapacitySummary), nameof(AlbumSummaryText), nameof(AlbumEmptyText)); CommandManager.InvalidateRequerySuggested(); } } }
    public PlayerComparisonSummary? LastSummary => _lastSummary;

    private void NotifyQueueChanged()
    {
        OnPropertiesChanged(
            nameof(HasQueuedTransfers),
            nameof(ShowTransferQueueBar),
            nameof(QueuedJobCount),
            nameof(QueuedTrackCount),
            nameof(CurrentTransferJobText),
            nameof(TransferQueueSummary));
        CommandManager.InvalidateRequerySuggested();
    }

    private static IDisposable? ReserveJobFiles(QueuedTransferJob job)
    {
        static IEnumerable<string?> PcFiles(LibraryTrack t) => [t.CurrentPath, t.LyricsFilePath, t.CoverImagePath];

        var operation = $"プレイヤーへの転送（{job.KindLabel}）";
        if (job.Kind == TransferJobKind.TagUpdateSync)
        {
            return FileReservations.TryReserve(operation,
                (FileAccessKind.Read, job.SyncItems.SelectMany(x => PcFiles(x.Track)), null),
                (FileAccessKind.Relocate, job.SyncItems.SelectMany(x => x.OutdatedTargets.SelectMany(t =>
                    t.CompanionPaths.Prepend(t.FullPath).Select(p => FileAccessGate.DeviceKey(t.StorageId, p)))), null));
        }
        return FileReservations.TryReserve(operation, FileAccessKind.Read, job.Tracks.SelectMany(PcFiles));
    }

    private void ClearQueuedJobs()
    {
        foreach (var queued in TransferQueue) queued.ReleaseReservation();
        TransferQueue.Clear();
    }

    private void ClearTransferQueue()
    {
        if (TransferQueue.Count == 0) return;
        int cleared = TransferQueue.Count;
        ClearQueuedJobs();
        NotifyQueueChanged();
        StatusText = $"待機中の転送キュー {cleared:N0} 件を取り消しました（現在転送中のジョブは継続します）。";
    }

    private void RemoveQueuedJob(object? param)
    {
        if (param is QueuedTransferJob job && TransferQueue.Remove(job))
        {
            job.ReleaseReservation();
            NotifyQueueChanged();
            StatusText = $"待機キューから除外しました: {job.SummaryText}";
        }
    }

    private void BeginBusy()
    {
        if (++_busyCount == 1)
        {
            OnPropertiesChanged(nameof(IsBusy), nameof(IsIdle), nameof(CanEnqueueTransfer));
            BusyChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void EndBusy()
    {
        if (_busyCount > 0 && --_busyCount == 0)
        {
            _reportActivity?.Invoke(null, 0, 0, false);
            OnPropertiesChanged(nameof(IsBusy), nameof(IsIdle), nameof(CanEnqueueTransfer));
            BusyChanged?.Invoke(this, EventArgs.Empty);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public void Stop()
    {
        if (TransferQueue.Count > 0)
        {
            ClearQueuedJobs();
            NotifyQueueChanged();
        }
        _cts?.Cancel();
    }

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

    public string StatusText { get => _statusText; private set => SetField(ref _statusText, value); }
    public string PullDirectory
    {
        get => _pullDirectory;
        set
        {
            if (SetField(ref _pullDirectory, value))
            {
                _preferences.PlayerPullDirectory = value;
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public bool CopyCompanions
    {
        get => _copyCompanions;
        set { if (SetField(ref _copyCompanions, value)) { _preferences.PlayerCopyCompanions = value; _preferences.Save(); } }
    }
    public bool SetInputAfterPull { get => _setInputAfterPull; set => SetField(ref _setInputAfterPull, value); }
    public bool FastDirectMove { get => _fastDirectMove; set => SetField(ref _fastDirectMove, value); }
    public bool ExcludeOffVocalOnTransfer
    {
        get => _excludeOffVocalOnTransfer;
        set { if (SetField(ref _excludeOffVocalOnTransfer, value)) { _preferences.PlayerExcludeOffVocal = value; _preferences.Save(); OnPropertyChanged(nameof(TransferCapacitySummary)); } }
    }
    public bool ExcludeTvSizeOnTransfer
    {
        get => _excludeTvSizeOnTransfer;
        set { if (SetField(ref _excludeTvSizeOnTransfer, value)) { _preferences.PlayerExcludeTvSize = value; _preferences.Save(); OnPropertyChanged(nameof(TransferCapacitySummary)); } }
    }
    public bool OptimizeArtworkForDap
    {
        get => _optimizeArtworkForDap;
        set { if (SetField(ref _optimizeArtworkForDap, value)) { _preferences.PlayerOptimizeArtwork = value; _preferences.Save(); } }
    }
    public int MaxArtworkSizePx
    {
        get => _maxArtworkSizePx;
        set { if (SetField(ref _maxArtworkSizePx, value)) { _preferences.PlayerMaxArtworkSizePx = value; _preferences.Save(); } }
    }
    public string PullScope { get => _pullScope; set => SetField(ref _pullScope, value); }

    public DeviceStorageItemViewModel? PullSourceStorage
    {
        get => _pullSourceStorage;
        set { if (SetField(ref _pullSourceStorage, value)) CommandManager.InvalidateRequerySuggested(); }
    }

    public DeviceStorageItemViewModel? TransferTargetStorage
    {
        get => _transferTargetStorage;
        set { if (SetField(ref _transferTargetStorage, value)) { OnPropertyChanged(nameof(TransferCapacitySummary)); CommandManager.InvalidateRequerySuggested(); } }
    }

    public string Filter { get => _filter; set { if (SetField(ref _filter, value)) { RowsView.Refresh(); OnPropertiesChanged(nameof(VisibleCountText), nameof(TransferCapacitySummary)); } } }
    public string Search { get => _search; set { if (SetField(ref _search, value)) { RowsView.Refresh(); ApplyAlbumFilter(); OnPropertiesChanged(nameof(VisibleCountText), nameof(TransferCapacitySummary)); } } }
    public string VisibleCountText => Rows.Count == 0 ? "" : $"{RowsView.Cast<object>().Count():N0} / {Rows.Count:N0} 件";

    // ===== アルバム表示（プレイヤーに入っている曲をライブラリと同じアルバム単位で表示し、PC と違うものだけ強調） =====

    public const double AlbumCardWidth = 164;
    public const double AlbumThumbnailSize = 150;
    private const string AlbumViewMode = "アルバム（プレイヤーの中身）";
    private const string ListViewMode = "曲の一覧（比較表）";
    private string _viewMode = AlbumViewMode;
    private bool _onlyDiffAlbums;
    private double _albumAvailableWidth = 800;
    private List<PlayerAlbumItemViewModel> _allAlbums = [];
    private List<PlayerAlbumItemViewModel> _visibleAlbums = [];
    private PlayerAlbumItemViewModel? _selectedAlbum;

    public IReadOnlyList<string> ViewModeOptions { get; } = [AlbumViewMode, ListViewMode];

    public string ViewMode
    {
        get => _viewMode;
        set { if (SetField(ref _viewMode, value)) OnPropertyChanged(nameof(IsAlbumView)); }
    }

    public bool IsAlbumView => _viewMode == AlbumViewMode;

    /// <summary>PC と差分のあるアルバムだけを表示する</summary>
    public bool OnlyDiffAlbums
    {
        get => _onlyDiffAlbums;
        set { if (SetField(ref _onlyDiffAlbums, value)) ApplyAlbumFilter(); }
    }

    public RangeObservableCollection<IReadOnlyList<PlayerAlbumItemViewModel>> AlbumRows { get; } = [];

    public bool HasAlbums => _visibleAlbums.Count > 0;

    public string AlbumSummaryText
    {
        get
        {
            if (!HasComparison) return "";
            int diff = _allAlbums.Count(a => a.HasDiff);
            var shown = _visibleAlbums.Count != _allAlbums.Count ? $"（表示 {_visibleAlbums.Count:N0} 枚）" : "";
            return diff > 0
                ? $"プレイヤーのアルバム {_allAlbums.Count:N0} 枚 · PC と違うもの {diff:N0} 枚{shown}"
                : $"プレイヤーのアルバム {_allAlbums.Count:N0} 枚 · すべて PC と同じです{shown}";
        }
    }

    public string AlbumEmptyText => !HasComparison
        ? "プレイヤーを接続すると、入っている曲がアルバムごとにここに並びます。"
        : _allAlbums.Count == 0
            ? "プレイヤーにはまだ曲が入っていません。上の「転送先」を選んで PC から転送できます。"
            : "条件に合うアルバムはありません。";

    public PlayerAlbumItemViewModel? SelectedAlbum
    {
        get => _selectedAlbum;
        set
        {
            var old = _selectedAlbum;
            if (!SetField(ref _selectedAlbum, value)) return;
            if (old != null) old.IsSelected = false;
            if (value != null) value.IsSelected = true;
            OnPropertiesChanged(nameof(HasSelectedAlbum), nameof(SelectedAlbumTracks),
                nameof(SelectedAlbumSyncLabel), nameof(SelectedAlbumTransferLabel));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasSelectedAlbum => _selectedAlbum != null;
    public IReadOnlyList<PlayerComparisonRowViewModel> SelectedAlbumTracks => _selectedAlbum?.Tracks ?? [];
    public string SelectedAlbumSyncLabel => $"タグ更新をプレイヤーへ同期（{_selectedAlbum?.NeedsUpdateCount ?? 0} 曲）";
    public string SelectedAlbumTransferLabel => SelectedAlbumTransferTarget is { } target
        ? $"足りない曲を「{target.DisplayLabel}」へ転送（{_selectedAlbum?.MissingCount ?? 0} 曲）"
        : $"足りない曲を転送（{_selectedAlbum?.MissingCount ?? 0} 曲）";

    /// <summary>足りない曲の送り先: アルバムが入っているストレージ（なければ上の「転送先」）</summary>
    private DeviceStorageItemViewModel? SelectedAlbumTransferTarget =>
        _selectedAlbum?.HomeStorageId is { } id
            ? Storages.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase)) ?? TransferTargetStorage
            : TransferTargetStorage;

    public ICommand SelectAlbumCommand { get; private set; } = null!;
    public ICommand SyncSelectedAlbumCommand { get; private set; } = null!;
    public ICommand TransferSelectedAlbumMissingCommand { get; private set; } = null!;

    private void InitAlbumCommands()
    {
        SelectAlbumCommand = new RelayCommand(p => SelectedAlbum = p as PlayerAlbumItemViewModel);
        SyncSelectedAlbumCommand = new AsyncRelayCommand(
            () =>
            {
                var album = _selectedAlbum;
                if (album == null) return Task.CompletedTask;
                var items = album.Tracks
                    .Where(r => r.SyncStatus == DeviceSyncStatus.NeedsUpdate && r.Item.LibraryTrack != null && r.Item.Presence.OutdatedMatches.Count > 0)
                    .Select(r => (r.Item.LibraryTrack!, r.Item.Presence.OutdatedMatches))
                    .ToList();
                return ExecuteSyncUpdatedTracksAsync(items, album.Title);
            },
            () => CanEnqueueTransfer && _selectedAlbum?.NeedsUpdateCount > 0);
        TransferSelectedAlbumMissingCommand = new AsyncRelayCommand(
            () =>
            {
                var album = _selectedAlbum;
                var target = SelectedAlbumTransferTarget;
                if (album == null || target == null) return Task.CompletedTask;
                var tracks = ApplyTransferExclusionFilters(album.Tracks
                    .Where(r => r.SyncStatus == DeviceSyncStatus.NotTransferred && r.Item.LibraryTrack != null)
                    .Select(r => r.Item.LibraryTrack!));
                return ExecuteTransferToStorageAsync(tracks, target, $"{album.Title}（足りない曲）");
            },
            () => CanEnqueueTransfer && SelectedAlbumTransferTarget != null && _selectedAlbum?.MissingCount > 0);
    }

    /// <summary>アルバム一覧の表示幅（画面から通知）。幅に合わせて 1 行のカード枚数を変える</summary>
    public void SetAlbumAvailableWidth(double width)
    {
        if (width <= 0 || Math.Abs(width - _albumAvailableWidth) < 1) return;
        int before = AlbumColumns(_albumAvailableWidth);
        _albumAvailableWidth = width;
        if (AlbumColumns(width) != before) RebuildAlbumRows();
    }

    private static int AlbumColumns(double width) => Math.Max(1, (int)(width / (AlbumCardWidth + 8)));

    /// <summary>比較結果からアルバム一覧を作り直す（選んでいたアルバムは同じものを選び直す）</summary>
    private void RebuildAlbums()
    {
        var selectedKey = _selectedAlbum?.Key;
        _allAlbums = PlayerAlbumItemViewModel.Build(Rows);
        ApplyAlbumFilter();
        SelectedAlbum = selectedKey == null ? null : _visibleAlbums.FirstOrDefault(a => a.Key == selectedKey);
    }

    private void ApplyAlbumFilter()
    {
        var search = _search;
        _visibleAlbums = _allAlbums
            .Where(a => !_onlyDiffAlbums || a.HasDiff)
            .Where(a => string.IsNullOrWhiteSpace(search)
                || a.Title.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)
                || a.Artist.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)
                || a.Tracks.Any(t => t.Matches("すべて", search)))
            .ToList();
        RebuildAlbumRows();
        OnPropertiesChanged(nameof(HasAlbums), nameof(AlbumSummaryText), nameof(AlbumEmptyText));
    }

    private void RebuildAlbumRows()
    {
        int columns = AlbumColumns(_albumAvailableWidth);
        var rows = new List<IReadOnlyList<PlayerAlbumItemViewModel>>((_visibleAlbums.Count + columns - 1) / columns);
        for (int i = 0; i < _visibleAlbums.Count; i += columns)
            rows.Add(_visibleAlbums.GetRange(i, Math.Min(columns, _visibleAlbums.Count - i)));
        AlbumRows.ReplaceAll(rows);
    }

    /// <summary>転送予定サイズと転送先空き容量の事前シミュレーション表示</summary>
    public string TransferCapacitySummary
    {
        get
        {
            if (!HasComparison || TransferTargetStorage == null) return string.Empty;
            var targets = ResolveTransferToPlayerTargets();
            long needBytes = targets.Sum(t => t.Asset.FileSize);
            long freeBytes = TransferTargetStorage.Storage.Info.FreeBytes;
            if (freeBytes <= 0)
                return $"転送予定: {targets.Count:N0} 曲 ({FileSizeConverter.Format(needBytes)})";
            if (needBytes <= freeBytes)
                return $"転送予定: {targets.Count:N0} 曲 ({FileSizeConverter.Format(needBytes)}) ／ {TransferTargetStorage.StorageName} 空き: {FileSizeConverter.Format(freeBytes)}（余裕 {FileSizeConverter.Format(freeBytes - needBytes)}）";
            return $"⚠ 容量超過: {targets.Count:N0} 曲 ({FileSizeConverter.Format(needBytes)}) ＞ {TransferTargetStorage.StorageName} 空き {FileSizeConverter.Format(freeBytes)}（{FileSizeConverter.Format(needBytes - freeBytes)} オーバー → 自動振り分け可）";
        }
    }

    public int TotalLibraryTracks  { get => _totalLibraryTracks;  private set => SetField(ref _totalLibraryTracks, value); }
    public int TransferredCount    { get => _transferredCount;    private set => SetField(ref _transferredCount, value); }
    public int NeedsUpdateCount
    {
        get => _needsUpdateCount;
        private set
        {
            if (SetField(ref _needsUpdateCount, value))
            {
                OnPropertiesChanged(nameof(HasNeedsUpdateTracks), nameof(SyncUpdatedButtonText), nameof(ConnectedSummaryText));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }
    public bool HasNeedsUpdateTracks => _needsUpdateCount > 0;
    public string SyncUpdatedButtonText => _needsUpdateCount > 0
        ? $"タグ更新を同期 ({_needsUpdateCount:N0} 曲)"
        : "タグ更新を同期";
    public int NotTransferredCount { get => _notTransferredCount; private set => SetField(ref _notTransferredCount, value); }
    public int DuplicatedCount     { get => _duplicatedCount;     private set => SetField(ref _duplicatedCount, value); }
    public int DeviceOnlyCount     { get => _deviceOnlyCount;     private set => SetField(ref _deviceOnlyCount, value); }

    public string ConnectedSummaryText => Storages.Count == 0
        ? "プレイヤー未接続"
        : HasComparison
            ? $"DAP 照合済 ({Storages.Count} ストレージ · 転送済 {TransferredCount:N0} 曲{(NeedsUpdateCount > 0 ? $" · タグ更新 {NeedsUpdateCount:N0} 曲" : "")})"
            : $"DAP 接続中 ({Storages.Count} ストレージ)";

    public async Task RefreshDevicesAsync(bool notify = false, bool autoScanIfConnected = false)
    {
        if (IsBusy) return;
        bool shouldAutoScan = false;
        BeginBusy();
        try
        {
            var prevIds = Storages.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var prevPullId = PullSourceStorage?.Id;
            var prevTargetId = TransferTargetStorage?.Id;

            var discovered = await _deviceProvider.DiscoverStoragesAsync();
            var customPaths = _preferences.CustomDeviceStorages
                .Where(c => !string.IsNullOrWhiteSpace(c.Path))
                .Select(c => "fs:" + PathUtil.NormalizeDirectory(c.Path))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            Storages.Clear();
            foreach (var s in discovered)
                Storages.Add(new DeviceStorageItemViewModel(s, customPaths.Contains(s.Info.Id)));

            var currentIds = Storages.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            bool storagesChanged = !prevIds.SetEquals(currentIds);

            OnPropertiesChanged(nameof(HasStorages), nameof(HasMultipleStorages), nameof(ConnectedSummaryText));

            // コピー元は「内蔵ストレージ」を自動優先、転送先は microSD（なければ先頭）を自動優先
            PullSourceStorage = Storages.FirstOrDefault(s => s.Id == prevPullId)
                ?? Storages.FirstOrDefault(s => s.Kind == DeviceStorageKind.Internal)
                ?? Storages.FirstOrDefault();

            TransferTargetStorage = Storages.FirstOrDefault(s => s.Id == prevTargetId)
                ?? Storages.FirstOrDefault(s => s.Kind == DeviceStorageKind.MicroSd)
                ?? Storages.FirstOrDefault(s => s.Id != PullSourceStorage?.Id)
                ?? Storages.FirstOrDefault();

            if (Storages.Count == 0)
            {
                StatusText = "接続中のオーディオプレイヤーが見つかりませんでした。USB 接続（ファイル転送 / MTP モード）するか、下のボタンからフォルダを登録してください。";
                if (_lastSummary != null || HasComparison)
                {
                    _lastSummary = null;
                    HasComparison = false;
                    Rows.Clear();
                    RebuildAlbums();
                    TotalLibraryTracks = TransferredCount = NeedsUpdateCount = NotTransferredCount = DuplicatedCount = DeviceOnlyCount = 0;
                    OnPropertyChanged(nameof(ConnectedSummaryText));
                    ComparisonUpdated?.Invoke(this, null);
                }
            }
            else
            {
                var summary = string.Join(" / ", Storages.Select(s => $"{s.DeviceName} [{s.DisplayLabel}]"));
                StatusText = $"{Storages.Count} 件のストレージを検出しました: {summary}";

                if (notify)
                {
                    var newlyAdded = Storages.Where(s => !prevIds.Contains(s.Id)).ToList();
                    if (newlyAdded.Count > 0)
                    {
                        var names = string.Join("・", newlyAdded.Select(s => $"{s.DeviceName}（{s.DisplayLabel}）"));
                        DevicesChanged?.Invoke(this, names);
                    }
                }

                if (autoScanIfConnected && Storages.Any(s => s.IsIncluded) && (!HasComparison || storagesChanged))
                    shouldAutoScan = true;
            }
        }
        finally
        {
            EndBusy();
        }

        if (shouldAutoScan)
            await ScanAndCompareAsync(silentOnError: true);
    }

    private async Task AddManualStorageAsync(DeviceStorageKind kind, string title)
    {
        var path = Dialogs.PickFolder(title, null);
        if (path == null) return;

        var norm = PathUtil.NormalizeDirectory(path);
        var defaultName = kind == DeviceStorageKind.Internal ? "内蔵" : "microSD";
        if (!_preferences.CustomDeviceStorages.Any(c => PathUtil.PathEquals(c.Path, norm)))
        {
            _preferences.CustomDeviceStorages.Add(new RegisteredDeviceStorage
            {
                Name = defaultName,
                Path = norm,
                Kind = kind,
            });
            _preferences.Save();
        }
        await RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
    }

    private async Task RemoveStorageAsync(object? param)
    {
        if (param is not DeviceStorageItemViewModel item || !item.IsCustomRegistered) return;
        _preferences.CustomDeviceStorages.RemoveAll(c => PathUtil.PathEquals(c.Path, item.Info.RootPath));
        _preferences.Save();
        await RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
    }

    /// <summary>
    /// PC 側でタグが編集された直後に呼び出す。前回スキャン済みのプレイヤー情報があれば
    /// USB/MTP を再スキャンせず即座に「タグ更新あり（要同期）」バッジを再計算する。
    /// </summary>
    public async Task RefreshComparisonAfterTagEditAsync(IEnumerable<string>? editedPaths = null)
    {
        if (editedPaths != null)
        {
            foreach (var p in editedPaths)
            {
                if (!string.IsNullOrWhiteSpace(p))
                    _recentlyEditedPaths.Add(p);
            }
        }

        if (!HasComparison || _lastSummary == null) return;
        var recomputed = await RecompareWithDeviceChangesAsync();
        if (recomputed?.NeedsUpdateCount > 0)
            StatusText = $"タグ更新を検出: プレイヤー上の {recomputed.NeedsUpdateCount:N0} 曲が要同期になりました（「タグ更新を同期」で反映できます）。";
    }

    /// <summary>
    /// プレイヤーを再スキャンせずに照合し直す。前回スキャンしたファイル一覧に、その後の転送・置き換え・移動の差分だけを反映して
    /// 最新の PC ライブラリと照合する（全体のスキャンは起動時・接続時と手動のときだけ行う）。
    /// </summary>
    private async Task<PlayerComparisonSummary?> RecompareWithDeviceChangesAsync()
    {
        await _recompareGate.WaitAsync();
        try
        {
            var previous = _lastSummary;
            if (previous == null) return null;
            var libTracks = await _libraryService.LoadAsync();
            var existingLib = libTracks.Where(t => t.Exists && t.Asset.Status != AssetStatus.Duplicate).ToList();
            var libraryRoot = _getLibraryRoot();
            var editedSnapshot = SnapshotRecentlyEditedPaths();
            var changes = _deviceChanges;
            // 全曲を照合し直すので、UI を固めないようバックグラウンドで行う
            var recomputed = await Task.Run(() => PlayerSyncService.RecompareWithChanges(
                existingLib, previous, changes, libraryRoot, editedSnapshot));
            if (!ReferenceEquals(previous, _lastSummary)) return null; // 途中で全体の再スキャンが終わった場合は古い結果を反映しない
            ApplyComparisonSummary(recomputed, updateStatusText: false);
            return recomputed;
        }
        catch (Exception ex)
        {
            _appendLogs([LogEntry.Warn($"プレイヤーの照合結果を更新できませんでした（「スキャンして比較」で読み直せます）: {ex.Message}")]);
            return null;
        }
        finally
        {
            _recompareGate.Release();
        }
    }

    /// <summary>バックグラウンドの照合に渡す用のコピー（照合中に UI スレッドから追加されても壊れないように）</summary>
    private IReadOnlySet<string> SnapshotRecentlyEditedPaths() => new HashSet<string>(_recentlyEditedPaths, PathUtil.Comparer);

    private void ApplyComparisonSummary(PlayerComparisonSummary summary, bool updateStatusText)
    {
        _lastSummary = summary;
        foreach (var st in Storages)
        {
            st.ScannedTrackCount = summary.TrackCountByStorage.TryGetValue(st.Id, out var c) ? c : null;
        }

        TotalLibraryTracks  = summary.TotalLibraryTracks;
        TransferredCount    = summary.TransferredCount;
        NeedsUpdateCount    = summary.NeedsUpdateCount;
        NotTransferredCount = summary.NotTransferredCount;
        DuplicatedCount     = summary.DuplicatedAcrossStoragesCount;
        DeviceOnlyCount     = summary.DeviceOnlyCount;
        HasComparison       = true;

        // 照合し直してもチェックした曲の選択は保つ
        var selectedPaths = new HashSet<string>(
            Rows.Where(r => r.IsSelected).Select(r => r.Item.LocationPath), StringComparer.OrdinalIgnoreCase);
        Rows.ReplaceAll(summary.Items.Select(i => new PlayerComparisonRowViewModel(i)
        {
            IsSelected = selectedPaths.Count > 0 && selectedPaths.Contains(i.LocationPath),
        }));
        RowsView.Refresh();
        OnPropertiesChanged(nameof(VisibleCountText), nameof(ConnectedSummaryText), nameof(TransferCapacitySummary));
        RebuildAlbums();

        if (updateStatusText)
        {
            StatusText = $"比較完了: ライブラリ {summary.TotalLibraryTracks:N0} 曲中 転送済み {summary.TransferredCount:N0} 曲"
                + (summary.NeedsUpdateCount > 0 ? $"（うちタグ更新あり {summary.NeedsUpdateCount:N0} 曲）" : "")
                + $" / 未転送 {summary.NotTransferredCount:N0} 曲"
                + (summary.DuplicatedAcrossStoragesCount > 0 ? $" / 複数ストレージ重複 {summary.DuplicatedAcrossStoragesCount:N0} 曲" : "")
                + (summary.DeviceOnlyCount > 0 ? $" / プレイヤーのみ {summary.DeviceOnlyCount:N0} 曲" : "");
        }

        ComparisonUpdated?.Invoke(this, summary);
    }

    public Task ScanAndCompareAsync() => ScanAndCompareAsync(silentOnError: false);

    public async Task ScanAndCompareAsync(bool silentOnError)
    {
        if (IsBusy) return;
        var selected = Storages.Where(s => s.IsIncluded).ToList();
        if (selected.Count == 0)
        {
            if (!silentOnError)
                Dialogs.Info("比較するストレージにチェックを入れてください。");
            return;
        }

        // 全体をスキャンし直すので、それまでの転送の差分は不要になる
        _deviceChanges = new DeviceFileChanges();
        BeginBusy();
        var cts = ReplaceCts();
        try
        {
            StatusText = "PC ライブラリを読み込んでいます...";
            _reportActivity?.Invoke(StatusText, 0, 0, true);
            var libTracks = await _libraryService.LoadAsync(cts.Token);
            var existingLib = libTracks.Where(t => t.Exists && t.Asset.Status != AssetStatus.Duplicate).ToList();

            var progress = new Progress<string>(msg =>
            {
                StatusText = msg;
                _reportActivity?.Invoke(msg, 0, 0, true);
            });
            var summary = await _syncService.CompareAsync(
                existingLib,
                selected.Select(s => s.Storage).ToList(),
                _getLibraryRoot(),
                progress,
                cts.Token,
                SnapshotRecentlyEditedPaths());

            ApplyComparisonSummary(summary, updateStatusText: true);
        }
        catch (OperationCanceledException)
        {
            StatusText = "スキャンを中断しました。";
        }
        catch (Exception ex)
        {
            StatusText = $"プレイヤーのスキャンに失敗しました: {ex.Message}";
            if (!silentOnError)
                Dialogs.Error($"プレイヤーのスキャンに失敗しました:\n{ex.Message}");
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private async Task TransferFromStorageToPcAsync(bool moveSource)
    {
        if (IsBusy || PullSourceStorage == null || _lastSummary == null) return;
        if (string.IsNullOrWhiteSpace(PullDirectory))
        {
            var picked = Dialogs.PickFolder("保存先の PC フォルダを選択", null);
            if (picked == null) return;
            PullDirectory = picked;
        }

        var tracks = ResolvePullTargets(PullSourceStorage.Id);
        var verb = moveSource ? "直接移動" : "コピー";
        if (tracks.Count == 0)
        {
            Dialogs.Info($"{verb}対象の曲がありません（対象: {PullScope}）。");
            return;
        }

        // 移動はコピー元（プレイヤー側）のファイルを削除するため、設定に関係なく必ず確認する
        bool shouldConfirm = moveSource || _preferences.ConfirmBeforePlayerPull;
        if (shouldConfirm)
        {
            var warningNote = moveSource
                ? "\n※転送後にプレイヤー側の元ファイルは削除されます（自己責任）。" + (FastDirectMove ? "\n※高速モード（検証省略）が有効です。" : "")
                : "\n※既存ファイルは上書きしません。";
            if (!Dialogs.Confirm(
                $"{PullSourceStorage.DeviceName}（{PullSourceStorage.StorageName}）から {tracks.Count:N0} 曲を PC へ{verb}しますか？\n\n保存先: {PullDirectory}{warningNote}",
                $"ストレージからの{verb}確認", warning: moveSource, action: $"{verb}する"))
                return;
        }

        using var reservation = FileReservations.TryReserve($"プレイヤーからの{verb}",
            (moveSource ? FileAccessKind.Relocate : FileAccessKind.Read, DeviceKeysOf(tracks), null),
            (FileAccessKind.Write, null, [PullDirectory]));
        if (reservation == null) return;

        BeginBusy();
        var cts = ReplaceCts();
        try
        {
            _preferences.Save();
            var progress = new Progress<DeviceTransferProgress>(p =>
            {
                StatusText = p.Message;
                _reportActivity?.Invoke(p.Message, p.Done, p.Total, p.Total <= 0);
            });
            var res = await _syncService.CopyFromStorageToPcAsync(
                PullSourceStorage.Storage,
                tracks,
                PullDirectory.Trim(),
                CopyCompanions,
                _getVerifyCopies(),
                progress,
                cts.Token,
                moveSource: moveSource,
                fastDirectMove: FastDirectMove,
                changes: _deviceChanges);

            _appendLogs(res.Log);
            StatusText = $"{verb}完了: 楽曲 {res.CopiedTracks:N0} / 付属 {res.CopiedCompanions:N0} / スキップ {res.Skipped:N0} / エラー {res.Failed:N0}";

            if (SetInputAfterPull && res.CopiedTracks > 0)
                _setInputDirectory(PullDirectory.Trim());

            if (_preferences.NotifyOnPlayerTransferComplete)
                Dialogs.Info(StatusText, $"{verb}完了");
        }
        catch (OperationCanceledException)
        {
            StatusText = $"{verb}を中断しました。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }

        // プレイヤー全体は再スキャンせず、移動したファイルだけを照合結果に反映する
        if (moveSource)
            await RecompareWithDeviceChangesAsync();
    }

    private async Task TransferBetweenStoragesAsync(bool moveSource)
    {
        if (IsBusy || PullSourceStorage == null || TransferTargetStorage == null || _lastSummary == null) return;
        if (PullSourceStorage.Id == TransferTargetStorage.Id) return;

        var tracks = ResolvePullTargets(PullSourceStorage.Id);
        var verb = moveSource ? "直接移動" : "コピー";
        if (tracks.Count == 0)
        {
            Dialogs.Info($"{verb}対象の曲がありません（対象: {PullScope}）。");
            return;
        }

        // 移動はコピー元（プレイヤー側）のファイルを削除するため、設定に関係なく必ず確認する
        bool shouldConfirm = moveSource || _preferences.ConfirmBeforePlayerPull;
        if (shouldConfirm)
        {
            var warningNote = moveSource
                ? "\n※転送後にコピー元ストレージのファイルは削除されます（自己責任）。" + (FastDirectMove ? "\n※高速モード（検証省略）が有効です。" : "")
                : "（既存ファイルは上書きしません）";
            if (!Dialogs.Confirm(
                $"{PullSourceStorage.FullLabel}\n  ↓\n{TransferTargetStorage.FullLabel}\n\n{tracks.Count:N0} 曲を{verb}しますか？{warningNote}",
                $"ストレージ間{verb}の確認", warning: moveSource, action: $"{verb}する"))
                return;
        }

        using var reservation = FileReservations.TryReserve($"ストレージ間の{verb}",
            moveSource ? FileAccessKind.Relocate : FileAccessKind.Read, DeviceKeysOf(tracks));
        if (reservation == null) return;

        BeginBusy();
        var cts = ReplaceCts();
        try
        {
            var progress = new Progress<DeviceTransferProgress>(p =>
            {
                StatusText = p.Message;
                _reportActivity?.Invoke(p.Message, p.Done, p.Total, p.Total <= 0);
            });
            var res = await _syncService.CopyBetweenStoragesAsync(
                PullSourceStorage.Storage,
                TransferTargetStorage.Storage,
                tracks,
                CopyCompanions,
                _getVerifyCopies(),
                progress,
                cts.Token,
                moveSource: moveSource,
                fastDirectMove: FastDirectMove,
                changes: _deviceChanges);

            _appendLogs(res.Log);
            StatusText = $"ストレージ間{verb}完了: 楽曲 {res.CopiedTracks:N0} / 付属 {res.CopiedCompanions:N0} / スキップ {res.Skipped:N0} / エラー {res.Failed:N0}";
            if (_preferences.NotifyOnPlayerTransferComplete)
                Dialogs.Info(StatusText, $"{verb}完了");
        }
        catch (OperationCanceledException)
        {
            StatusText = $"{verb}を中断しました。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }

        // プレイヤー全体は再スキャンせず、コピー・移動したファイルだけを照合結果に反映する
        await RecompareWithDeviceChangesAsync();
    }

    private List<LibraryTrack> ApplyTransferExclusionFilters(IEnumerable<LibraryTrack> raw) =>
        raw.Where(t =>
            t.Exists
            && (!ExcludeOffVocalOnTransfer || !t.IsOffVocal)
            && (!ExcludeTvSizeOnTransfer || !t.IsTvSize)).ToList();

    private List<LibraryTrack> ResolveTransferToPlayerTargets()
    {
        var checkedRows = Rows.Where(r => r.IsSelected && r.Item.LibraryTrack != null).Select(r => r.Item.LibraryTrack!).ToList();
        var raw = checkedRows.Count > 0
            ? checkedRows
            : RowsView.Cast<PlayerComparisonRowViewModel>()
                .Where(r => r.SyncStatus == DeviceSyncStatus.NotTransferred && r.Item.LibraryTrack != null)
                .Select(r => r.Item.LibraryTrack!)
                .ToList();

        return ApplyTransferExclusionFilters(raw);
    }

    /// <summary>ライブラリ画面（右クリック等）から指定アルバム・曲を指定ストレージへ直接転送（転送中なら後ろにキュー追加）</summary>
    public Task TransferTracksToStorageAsync(
        IReadOnlyList<LibraryTrack> rawTracks,
        DeviceStorageItemViewModel targetStorage,
        string? sourceDescription = null) =>
        ExecuteTransferToStorageAsync(ApplyTransferExclusionFilters(rawTracks), targetStorage, sourceDescription);

    /// <summary>ライブラリ画面（右クリック等）から指定アルバム・曲を複数ストレージへ空き容量で自動振り分け転送（転送中なら後ろにキュー追加）</summary>
    public Task AutoSplitTransferTracksAsync(
        IReadOnlyList<LibraryTrack> rawTracks,
        string? sourceDescription = null) =>
        ExecuteAutoSplitTransferAsync(ApplyTransferExclusionFilters(rawTracks), sourceDescription);

    /// <summary>ライブラリ画面から、指定アルバム・曲のうちタグ更新がある曲だけプレイヤーへ同期（転送中なら後ろにキュー追加）</summary>
    public Task SyncUpdatedTracksForSubsetAsync(
        IReadOnlyList<LibraryTrack> subset,
        string? sourceDescription = null)
    {
        if (_lastSummary == null)
        {
            Dialogs.Info("先にプレイヤーをスキャンして比較してください。");
            return Task.CompletedTask;
        }

        var items = new List<(LibraryTrack Track, IReadOnlyList<DeviceTrackFile> OutdatedTargets)>();
        var seen = new HashSet<string>(PathUtil.Comparer);
        foreach (var t in subset)
        {
            if (!t.Exists || !seen.Add(t.CurrentPath)) continue;
            var presence = _lastSummary.FindPresence(t.CurrentPath, t.Asset.FileSize);
            if (presence.OutdatedMatches.Count > 0)
                items.Add((t, presence.OutdatedMatches));
        }

        return ExecuteSyncUpdatedTracksAsync(items, sourceDescription);
    }

    private Task SyncUpdatedTracksAsync()
    {
        if (_lastSummary == null) return Task.CompletedTask;

        var checkedOutdated = Rows
            .Where(r => r.IsSelected && r.SyncStatus == DeviceSyncStatus.NeedsUpdate && r.Item.LibraryTrack != null && r.Item.Presence.OutdatedMatches.Count > 0)
            .Select(r => (r.Item.LibraryTrack!, r.Item.Presence.OutdatedMatches))
            .ToList();

        var targets = checkedOutdated.Count > 0
            ? checkedOutdated
            : _lastSummary.Items
                .Where(i => i.SyncStatus == DeviceSyncStatus.NeedsUpdate && i.LibraryTrack != null && i.Presence.OutdatedMatches.Count > 0)
                .Select(i => (i.LibraryTrack!, i.Presence.OutdatedMatches))
                .ToList();

        return ExecuteSyncUpdatedTracksAsync(targets, sourceDescription: null);
    }

    private Task TransferToPlayerAsync()
    {
        if (TransferTargetStorage == null || _lastSummary == null) return Task.CompletedTask;
        return ExecuteTransferToStorageAsync(ResolveTransferToPlayerTargets(), TransferTargetStorage, null);
    }

    private Task ExecuteTransferToStorageAsync(
        List<LibraryTrack> targets,
        DeviceStorageItemViewModel targetStorage,
        string? sourceDescription)
    {
        if (!CanEnqueueTransfer) return Task.CompletedTask;

        if (targets.Count == 0)
        {
            Dialogs.Info("転送対象の曲がありません（Off Vocal / TV Size 除外設定やファイル存在もご確認ください）。");
            return Task.CompletedTask;
        }

        long totalBytes = targets.Sum(t => t.Asset.FileSize);
        long freeBytes = targetStorage.Storage.Info.FreeBytes;
        var capWarning = freeBytes > 0 && totalBytes > freeBytes
            ? $"\n\n⚠ 注意: 転送合計 ({FileSizeConverter.Format(totalBytes)}) が転送先の空き容量 ({FileSizeConverter.Format(freeBytes)}) を超えています！"
            : "";

        if (_preferences.ConfirmBeforePlayerTransfer || capWarning.Length > 0)
        {
            var optParts = new List<string>
            {
                $"歌詞・ジャケ: {(CopyCompanions ? "同梱" : "なし")}",
            };
            if (ExcludeOffVocalOnTransfer) optParts.Add("Off Vocal 除外");
            if (ExcludeTvSizeOnTransfer) optParts.Add("TV Size 除外");
            if (OptimizeArtworkForDap) optParts.Add($"ジャケ <= {MaxArtworkSizePx}px JPEG最適化");

            var header = string.IsNullOrWhiteSpace(sourceDescription)
                ? $"{targets.Count:N0} 曲（{FileSizeConverter.Format(totalBytes)}）"
                : $"「{sourceDescription}」の {targets.Count:N0} 曲（{FileSizeConverter.Format(totalBytes)}）";
            var actionPhrase = IsTransferring
                ? $"現在実行中の転送の後ろ（キュー末尾）に追加して {targetStorage.FullLabel} へ転送しますか？"
                : $"{targetStorage.FullLabel} へ転送しますか？";

            if (!Dialogs.Confirm(
                $"{header}を{actionPhrase}\n（{string.Join(" / ", optParts)}）{capWarning}",
                IsTransferring ? "転送キューへ追加" : "プレイヤーへの転送確認",
                warning: capWarning.Length > 0, action: IsTransferring ? "キューに追加" : "転送する"))
                return Task.CompletedTask;
        }

        var job = new QueuedTransferJob
        {
            Kind = TransferJobKind.ToStorage,
            TargetStorage = targetStorage,
            Tracks = targets,
            Description = sourceDescription ?? string.Empty,
            TotalBytes = totalBytes,
        };
        return EnqueueAndRunTransferJobAsync(job);
    }

    private Task AutoSplitTransferAsync()
    {
        if (_lastSummary == null) return Task.CompletedTask;
        return ExecuteAutoSplitTransferAsync(ResolveTransferToPlayerTargets(), null);
    }

    private Task ExecuteAutoSplitTransferAsync(List<LibraryTrack> targets, string? sourceDescription)
    {
        if (!CanEnqueueTransfer) return Task.CompletedTask;

        var activeStorages = Storages.Where(s => s.IsIncluded).Select(s => s.Storage).ToList();
        if (activeStorages.Count < 2)
        {
            Dialogs.Info("自動振り分けには 2 つ以上のストレージ（内蔵 + microSD 等）が必要です。");
            return Task.CompletedTask;
        }

        if (targets.Count == 0)
        {
            Dialogs.Info("転送対象の曲がありません。");
            return Task.CompletedTask;
        }

        var plan = PlayerSyncService.PlanAutoSplitAcrossStorages(targets, activeStorages);
        int assignedTotal = plan.Sum(p => p.Assigned.Count);
        int overflow = targets.Count - assignedTotal;
        if (assignedTotal == 0)
        {
            Dialogs.Error("すべてのストレージで空き容量が不足しているため振り分けできませんでした。");
            return Task.CompletedTask;
        }

        if (_preferences.ConfirmBeforePlayerTransfer || overflow > 0)
        {
            var lines = plan.Select(p => $"・{p.Storage.Info.DisplayLabel}: {p.Assigned.Count:N0} 曲 ({FileSizeConverter.Format(p.AssignedBytes)})");
            var overflowNote = overflow > 0 ? $"\n※ 残り {overflow:N0} 曲は空き容量不足のため未割り当てです。" : "";
            var header = string.IsNullOrWhiteSpace(sourceDescription)
                ? $"{assignedTotal:N0} 曲"
                : $"「{sourceDescription}」の {assignedTotal:N0} 曲";
            var actionPhrase = IsTransferring
                ? "現在実行中の転送の後ろ（キュー末尾）に追加して複数ストレージへ自動振り分け転送しますか？"
                : "複数ストレージへ自動振り分け転送しますか？";

            if (!Dialogs.Confirm(
                $"空き容量をもとに {header}を{actionPhrase}\n\n{string.Join("\n", lines)}{overflowNote}",
                IsTransferring ? "自動振り分けをキューへ追加" : "空き容量自動振り分け転送の確認",
                warning: overflow > 0, action: IsTransferring ? "キューに追加" : "転送する"))
                return Task.CompletedTask;
        }

        var job = new QueuedTransferJob
        {
            Kind = TransferJobKind.AutoSplit,
            Tracks = targets,
            Description = sourceDescription ?? string.Empty,
            TotalBytes = targets.Sum(t => t.Asset.FileSize),
        };
        return EnqueueAndRunTransferJobAsync(job);
    }

    private Task ExecuteSyncUpdatedTracksAsync(
        List<(LibraryTrack Track, IReadOnlyList<DeviceTrackFile> OutdatedTargets)> items,
        string? sourceDescription)
    {
        if (!CanEnqueueTransfer) return Task.CompletedTask;

        if (items.Count == 0)
        {
            Dialogs.Info("タグ更新による同期が必要な曲はありません。");
            return Task.CompletedTask;
        }

        int totalFiles = items.Sum(x => x.OutdatedTargets.Count);
        long totalBytes = items.Sum(x => x.Track.Asset.FileSize);

        // MTP 接続のプレイヤーでは置き換え前のファイルを退避できない（元に戻せない）ため、設定に関係なく必ず警告する
        var mtpStorageIds = Storages
            .Where(s => s.Storage.Info.Connection == DeviceConnectionKind.Mtp)
            .Select(s => s.Id)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        int mtpFiles = items.Sum(x => x.OutdatedTargets.Count(t => mtpStorageIds.Contains(t.StorageId)));

        if (_preferences.ConfirmBeforePlayerTagSync || mtpFiles > 0)
        {
            var header = string.IsNullOrWhiteSpace(sourceDescription)
                ? $"タグ更新がある {items.Count:N0} 曲（プレイヤー上 {totalFiles:N0} ファイル / {FileSizeConverter.Format(totalBytes)}）"
                : $"「{sourceDescription}」のタグ更新がある {items.Count:N0} 曲（{totalFiles:N0} ファイル / {FileSizeConverter.Format(totalBytes)}）";
            var queueNote = IsTransferring ? "\n※現在実行中の転送の後ろ（キュー末尾）に追加されます。" : "";
            var backupNote = mtpFiles > 0
                ? $"\n\n⚠ うち {mtpFiles:N0} ファイルは MTP 接続のため、置き換え前のファイルをプレイヤー上に残せません（元に戻せません）。" +
                  "\n新しいファイルの書き込みとサイズの確認が済んでから古いファイルを削除します。"
                : $"\n\n置き換え前のファイルは、プレイヤーのストレージ直下の「{FileSystemDeviceStorage.BackupFolderName}」フォルダへ退避します（不要になったら手動で削除してください）。";

            if (!Dialogs.Confirm(
                $"{header}をプレイヤー上の既存ファイルへ同期（置換）しますか？\n" +
                $"（連番ファイルは作らず、新しいファイルを書き込んで確認してから差し替えます）{backupNote}{queueNote}",
                "タグ更新のプレイヤー同期確認", warning: mtpFiles > 0, action: "同期する"))
                return Task.CompletedTask;
        }

        var job = new QueuedTransferJob
        {
            Kind = TransferJobKind.TagUpdateSync,
            SyncItems = items,
            Description = sourceDescription ?? string.Empty,
            TotalBytes = totalBytes,
        };
        return EnqueueAndRunTransferJobAsync(job);
    }

    private Task EnqueueAndRunTransferJobAsync(QueuedTransferJob job)
    {
        // 転送するファイルを予約する。整理の MOVE やごみ箱送りなど、同じファイルを移動・削除する処理とだけ重ならないようにし、
        // タグ書き込みなど他の処理とは並行して実行できる（同じファイルに触れる瞬間だけ順番を待つ）。
        job.Reservation = ReserveJobFiles(job);
        if (job.Reservation == null) return Task.CompletedTask;

        TransferQueue.Add(job);
        NotifyQueueChanged();

        if (_isProcessingTransferQueue)
        {
            StatusText = $"転送キューの末尾に追加しました（待機 {TransferQueue.Count:N0} 件 / +{QueuedTrackCount:N0} 曲）: {job.SummaryText}";
            _appendLogs([LogEntry.Info($"転送キューに追加: {job.SummaryText}")]);
            return Task.CompletedTask;
        }

        return ProcessTransferQueueAsync();
    }

    private async Task ProcessTransferQueueAsync()
    {
        _isProcessingTransferQueue = true;
        IsTransferring = true;
        BeginBusy();
        var cts = ReplaceCts();
        int executedJobs = 0;
        int totalCopied = 0, totalComp = 0, totalSkip = 0, totalFail = 0;
        bool ranTagSync = false, ranNormalTransfer = false;

        try
        {
            while (TransferQueue.Count > 0)
            {
                cts.Token.ThrowIfCancellationRequested();
                var job = TransferQueue[0];
                TransferQueue.RemoveAt(0);
                _currentTransferJob?.ReleaseReservation(); // 終わったジョブのファイル予約を解除
                _currentTransferJob = job;
                NotifyQueueChanged();
                executedJobs++;

                string QueueSuffix() => TransferQueue.Count > 0
                    ? $"（待機 +{TransferQueue.Count:N0} 件 / +{QueuedTrackCount:N0} 曲）"
                    : string.Empty;

                if (job.Kind == TransferJobKind.ToStorage && job.TargetStorage != null)
                {
                    ranNormalTransfer = true;
                    var progress = new Progress<DeviceTransferProgress>(p =>
                    {
                        var msg = p.Message + QueueSuffix();
                        StatusText = msg;
                        _reportActivity?.Invoke(msg, p.Done, p.Total, p.Total <= 0);
                    });
                    var res = await _syncService.TransferLibraryToStorageAsync(
                        job.Tracks,
                        job.TargetStorage.Storage,
                        _getLibraryRoot(),
                        _getFolderTemplate(),
                        CopyCompanions,
                        _getVerifyCopies(),
                        progress,
                        cts.Token,
                        optimizeArtworkForDap: OptimizeArtworkForDap,
                        maxArtworkSizePx: MaxArtworkSizePx,
                        changes: _deviceChanges);
                    _appendLogs(res.Log);
                    totalCopied += res.CopiedTracks;
                    totalComp   += res.CopiedCompanions;
                    totalSkip   += res.Skipped;
                    totalFail   += res.Failed;
                }
                else if (job.Kind == TransferJobKind.AutoSplit)
                {
                    ranNormalTransfer = true;
                    var activeStorages = Storages.Where(s => s.IsIncluded).Select(s => s.Storage).ToList();
                    var plan = PlayerSyncService.PlanAutoSplitAcrossStorages(job.Tracks, activeStorages);
                    int assignedTotal = plan.Sum(p => p.Assigned.Count);
                    int overallDone = 0;
                    foreach (var (storage, assigned, _) in plan)
                    {
                        if (assigned.Count == 0) continue;
                        int baseDone = overallDone;
                        var progress = new Progress<DeviceTransferProgress>(p =>
                        {
                            var msg = $"[{storage.Info.StorageName}] {p.Message}{QueueSuffix()}";
                            StatusText = msg;
                            _reportActivity?.Invoke(msg, baseDone + p.Done, assignedTotal, assignedTotal <= 0);
                        });
                        var res = await _syncService.TransferLibraryToStorageAsync(
                            assigned,
                            storage,
                            _getLibraryRoot(),
                            _getFolderTemplate(),
                            CopyCompanions,
                            _getVerifyCopies(),
                            progress,
                            cts.Token,
                            optimizeArtworkForDap: OptimizeArtworkForDap,
                            maxArtworkSizePx: MaxArtworkSizePx,
                        changes: _deviceChanges);
                        _appendLogs(res.Log);
                        totalCopied += res.CopiedTracks;
                        totalComp   += res.CopiedCompanions;
                        totalSkip   += res.Skipped;
                        totalFail   += res.Failed;
                        overallDone += assigned.Count;
                    }
                }
                else if (job.Kind == TransferJobKind.TagUpdateSync)
                {
                    ranTagSync = true;
                    var storagesById = Storages.ToDictionary(s => s.Id, s => s.Storage, StringComparer.OrdinalIgnoreCase);
                    var progress = new Progress<DeviceTransferProgress>(p =>
                    {
                        var msg = p.Message + QueueSuffix();
                        StatusText = msg;
                        _reportActivity?.Invoke(msg, p.Done, p.Total, p.Total <= 0);
                    });
                    var res = await _syncService.SyncUpdatedTracksAsync(
                        job.SyncItems,
                        storagesById,
                        CopyCompanions,
                        _getVerifyCopies(),
                        progress,
                        cts.Token,
                        changes: _deviceChanges);
                    _appendLogs(res.Log);
                    totalCopied += res.CopiedTracks;
                    totalComp   += res.CopiedCompanions;
                    totalSkip   += res.Skipped;
                    totalFail   += res.Failed;
                    if (res.Failed == 0)
                    {
                        foreach (var (t, _) in job.SyncItems)
                            _recentlyEditedPaths.Remove(t.CurrentPath);
                    }
                }
            }

            var label = ranTagSync && !ranNormalTransfer
                ? "タグ更新同期完了"
                : ranTagSync && ranNormalTransfer
                    ? "転送・タグ同期完了"
                    : "転送完了";
            var jobsNote = executedJobs > 1 ? $"（{executedJobs:N0} 件のジョブ）" : "";
            StatusText = $"{label}{jobsNote}: 楽曲 {totalCopied:N0} / 付属 {totalComp:N0} / スキップ {totalSkip:N0} / エラー {totalFail:N0}";
            if (_preferences.NotifyOnPlayerTransferComplete)
                Dialogs.Info(StatusText, label);
        }
        catch (OperationCanceledException)
        {
            ClearQueuedJobs();
            StatusText = "転送を中断しました。";
        }
        catch (Exception ex)
        {
            ClearQueuedJobs();
            StatusText = $"転送中にエラーが発生しました: {ex.Message}";
            Dialogs.Error($"転送中にエラーが発生しました:\n{ex.Message}");
        }
        finally
        {
            _currentTransferJob?.ReleaseReservation();
            _currentTransferJob = null;
            _isProcessingTransferQueue = false;
            IsTransferring = false;
            NotifyQueueChanged();
            ReleaseCts();
            EndBusy();
        }

        // 照合には時間がかかるので、プレイヤー全体の再スキャンはしない（起動時・接続時と手動のときだけ）。
        // 転送・置き換えたファイルだけを前回の照合結果に反映する（中断した場合もそれまでに終わった分は反映する）。
        await RecompareWithDeviceChangesAsync();
    }

    private async Task TransferPlaylistAsync()
    {
        if (IsBusy || TransferTargetStorage == null) return;
        var picked = Dialogs.PickFile("DAP へ変換・転送するプレイリストを選択", "プレイリスト (*.m3u8;*.m3u)|*.m3u8;*.m3u|すべてのファイル (*.*)|*.*");
        if (string.IsNullOrWhiteSpace(picked)) return;

        BeginBusy();
        var cts = ReplaceCts();
        StatusText = $"プレイリストを DAP 用相対パスへ変換して転送中: {Path.GetFileName(picked)}";
        _reportActivity?.Invoke(StatusText, 0, 0, true);
        try
        {
            var libTracks = await _libraryService.LoadAsync(cts.Token);
            var (converted, upload) = await _syncService.TransferPlaylistToStorageAsync(
                picked,
                TransferTargetStorage.Storage,
                libTracks,
                _lastSummary,
                _getLibraryRoot(),
                _getFolderTemplate(),
                targetPlaylistSubfolder: "",
                cancellationToken: cts.Token);

            if (converted.MatchedTracks == 0)
            {
                Dialogs.Info("プレイリスト内の曲が PC ライブラリと一致しませんでした。", "プレイリスト変換");
                return;
            }

            var msg = $"プレイリスト転送完了: {converted.PlaylistFileName} → {TransferTargetStorage.FullLabel}\n"
                    + $"変換成功: {converted.MatchedTracks:N0} 曲"
                    + (converted.MissingTracks > 0 ? $" / 未一致: {converted.MissingTracks:N0} 曲" : "");
            _appendLogs([LogEntry.Ok(msg.Replace("\n", " "))]);
            StatusText = msg.Replace("\n", " ");
            if (_preferences.NotifyOnPlayerTransferComplete)
                Dialogs.Info(msg, "プレイリスト転送完了");
        }
        catch (OperationCanceledException)
        {
            StatusText = "プレイリスト転送を中断しました。";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"プレイリストの転送に失敗しました:\n{ex.Message}");
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }
    }

    private static IEnumerable<string> DeviceKeysOf(IEnumerable<DeviceTrackFile> files) =>
        files.SelectMany(t => t.CompanionPaths.Prepend(t.FullPath).Select(p => FileAccessGate.DeviceKey(t.StorageId, p)));

    private List<DeviceTrackFile> ResolvePullTargets(string sourceStorageId)
    {
        if (_lastSummary == null) return [];

        if (PullScope == "チェックした曲")
        {
            return Rows.Where(r => r.IsSelected)
                .SelectMany(r => r.Item.DeviceOnlyFile != null
                    ? new[] { r.Item.DeviceOnlyFile }
                    : r.Item.Presence.Matches)
                .Where(f => string.Equals(f.StorageId, sourceStorageId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        if (PullScope == "このストレージの全曲")
        {
            return _lastSummary.Items
                .SelectMany(i => i.DeviceOnlyFile != null ? new[] { i.DeviceOnlyFile } : i.Presence.Matches)
                .Where(f => string.Equals(f.StorageId, sourceStorageId, StringComparison.OrdinalIgnoreCase))
                .GroupBy(f => f.FullPath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();
        }

        // 既定: プレイヤーのみ（PC未登録曲）
        return _lastSummary.Items
            .Where(i => i.SyncStatus == DeviceSyncStatus.DeviceOnly && i.DeviceOnlyFile != null
                        && string.Equals(i.DeviceOnlyFile.StorageId, sourceStorageId, StringComparison.OrdinalIgnoreCase))
            .Select(i => i.DeviceOnlyFile!)
            .ToList();
    }
}
