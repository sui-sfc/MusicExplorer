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
        DeviceSyncStatus.DuplicatedAcrossStorages => $"複数重複 ({Item.Presence.BadgeText})",
        DeviceSyncStatus.DeviceOnly               => $"プレイヤーのみ ({Item.DeviceOnlyFile?.StorageLabel ?? ""})",
        _ => "未転送",
    };

    public string StorageBadge => Item.StorageBadge;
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
            "転送済み（どこかにあり）" => SyncStatus is DeviceSyncStatus.Transferred or DeviceSyncStatus.DuplicatedAcrossStorages,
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

/// <summary>「プレイヤー」タブ全体の ViewModel（複数ストレージ検出・転送状況比較・内蔵からのコピー・PCからの転送）</summary>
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
    private readonly Func<bool>? _canStartExclusive;

    private int _busyCount;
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

    private int _totalLibraryTracks, _transferredCount, _notTransferredCount, _duplicatedCount, _deviceOnlyCount;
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
        Action<string?, double, double, bool>? reportActivity = null,
        Func<bool>? canStartExclusive = null)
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
        _canStartExclusive = canStartExclusive;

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
        TransferToPlayerCommand     = new AsyncRelayCommand(TransferToPlayerAsync, () => !IsBusy && TransferTargetStorage != null && HasComparison);
        AutoSplitTransferCommand    = new AsyncRelayCommand(AutoSplitTransferAsync, () => !IsBusy && Storages.Count(s => s.IsIncluded) >= 2 && HasComparison);
        TransferPlaylistCommand     = new AsyncRelayCommand(TransferPlaylistAsync, () => !IsBusy && TransferTargetStorage != null);
        SelectAllVisibleCommand     = new RelayCommand(() => { foreach (PlayerComparisonRowViewModel r in RowsView) r.IsSelected = true; OnPropertyChanged(nameof(TransferCapacitySummary)); });
        ClearSelectionCommand       = new RelayCommand(() => { foreach (var r in Rows) r.IsSelected = false; OnPropertyChanged(nameof(TransferCapacitySummary)); });
        OpenRowFileCommand          = new RelayCommand(p => { if (p is PlayerComparisonRowViewModel r && File.Exists(r.LocationPath)) Shell.OpenWithDefaultApp(r.LocationPath); });
        ShowRowInExplorerCommand    = new RelayCommand(p => { if (p is PlayerComparisonRowViewModel r && !string.IsNullOrEmpty(r.LocationPath)) Shell.ShowInExplorer(r.LocationPath); });
    }

    public ObservableCollection<DeviceStorageItemViewModel> Storages { get; } = [];
    public RangeObservableCollection<PlayerComparisonRowViewModel> Rows { get; } = [];
    public ICollectionView RowsView { get; }

    public IReadOnlyList<string> FilterOptions { get; } =
    [
        "すべて",
        "転送済み（どこかにあり）",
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
    public ICommand TransferPlaylistCommand { get; }
    public ICommand SelectAllVisibleCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand OpenRowFileCommand { get; }
    public ICommand ShowRowInExplorerCommand { get; }

    public IReadOnlyList<int> ArtworkSizeOptions { get; } = [600, 800, 1000, 1200];

    public bool IsBusy => _busyCount > 0;
    public bool IsIdle => !IsBusy;
    public bool HasStorages => Storages.Count > 0;
    public bool HasMultipleStorages => Storages.Count >= 2;
    public bool HasComparison { get => _hasComparison; private set { if (SetField(ref _hasComparison, value)) { OnPropertyChanged(nameof(TransferCapacitySummary)); CommandManager.InvalidateRequerySuggested(); } } }
    public PlayerComparisonSummary? LastSummary => _lastSummary;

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
    public string Search { get => _search; set { if (SetField(ref _search, value)) { RowsView.Refresh(); OnPropertiesChanged(nameof(VisibleCountText), nameof(TransferCapacitySummary)); } } }
    public string VisibleCountText => Rows.Count == 0 ? "" : $"{RowsView.Cast<object>().Count():N0} / {Rows.Count:N0} 件";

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
    public int NotTransferredCount { get => _notTransferredCount; private set => SetField(ref _notTransferredCount, value); }
    public int DuplicatedCount     { get => _duplicatedCount;     private set => SetField(ref _duplicatedCount, value); }
    public int DeviceOnlyCount     { get => _deviceOnlyCount;     private set => SetField(ref _deviceOnlyCount, value); }

    public string ConnectedSummaryText => Storages.Count == 0
        ? "DAP 未接続"
        : HasComparison
            ? $"DAP 照合済 ({Storages.Count} ストレージ · 転送済 {TransferredCount:N0} 曲)"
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
                    TotalLibraryTracks = TransferredCount = NotTransferredCount = DuplicatedCount = DeviceOnlyCount = 0;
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
                cts.Token);

            _lastSummary = summary;
            foreach (var st in Storages)
            {
                st.ScannedTrackCount = summary.TrackCountByStorage.TryGetValue(st.Id, out var c) ? c : null;
            }

            TotalLibraryTracks  = summary.TotalLibraryTracks;
            TransferredCount    = summary.TransferredCount;
            NotTransferredCount = summary.NotTransferredCount;
            DuplicatedCount     = summary.DuplicatedAcrossStoragesCount;
            DeviceOnlyCount     = summary.DeviceOnlyCount;
            HasComparison       = true;

            Rows.ReplaceAll(summary.Items.Select(i => new PlayerComparisonRowViewModel(i)));
            RowsView.Refresh();
            OnPropertiesChanged(nameof(VisibleCountText), nameof(ConnectedSummaryText));

            StatusText = $"比較完了: ライブラリ {summary.TotalLibraryTracks:N0} 曲中 転送済み {summary.TransferredCount:N0} 曲 / 未転送 {summary.NotTransferredCount:N0} 曲"
                + (summary.DuplicatedAcrossStoragesCount > 0 ? $" / 複数ストレージ重複 {summary.DuplicatedAcrossStoragesCount:N0} 曲" : "")
                + (summary.DeviceOnlyCount > 0 ? $" / プレイヤーのみ {summary.DeviceOnlyCount:N0} 曲" : "");

            ComparisonUpdated?.Invoke(this, summary);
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
        if (_canStartExclusive != null && !_canStartExclusive()) return;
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

        var warningNote = moveSource
            ? "\n※転送後にプレイヤー側の元ファイルは削除されます（自己責任）。" + (FastDirectMove ? "\n※高速モード（検証省略）が有効です。" : "")
            : "\n※既存ファイルは上書きしません。";
        if (!Dialogs.Confirm(
            $"{PullSourceStorage.DeviceName}（{PullSourceStorage.StorageName}）から {tracks.Count:N0} 曲を PC へ{verb}しますか？\n\n保存先: {PullDirectory}{warningNote}",
            $"ストレージからの{verb}確認", warning: moveSource))
            return;

        BeginBusy();
        var cts = ReplaceCts();
        bool wasCancelled = false;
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
                fastDirectMove: FastDirectMove);

            _appendLogs(res.Log);
            StatusText = $"{verb}完了: 楽曲 {res.CopiedTracks:N0} / 付属 {res.CopiedCompanions:N0} / スキップ {res.Skipped:N0} / エラー {res.Failed:N0}";

            if (SetInputAfterPull && res.CopiedTracks > 0)
                _setInputDirectory(PullDirectory.Trim());

            Dialogs.Info(StatusText, $"{verb}完了");
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            StatusText = $"{verb}を中断しました。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }

        if (moveSource && !wasCancelled)
            await ScanAndCompareAsync();
    }

    private async Task TransferBetweenStoragesAsync(bool moveSource)
    {
        if (IsBusy || PullSourceStorage == null || TransferTargetStorage == null || _lastSummary == null) return;
        if (PullSourceStorage.Id == TransferTargetStorage.Id) return;
        if (_canStartExclusive != null && !_canStartExclusive()) return;

        var tracks = ResolvePullTargets(PullSourceStorage.Id);
        var verb = moveSource ? "直接移動" : "コピー";
        if (tracks.Count == 0)
        {
            Dialogs.Info($"{verb}対象の曲がありません（対象: {PullScope}）。");
            return;
        }

        var warningNote = moveSource
            ? "\n※転送後にコピー元ストレージのファイルは削除されます（自己責任）。" + (FastDirectMove ? "\n※高速モード（検証省略）が有効です。" : "")
            : "（既存ファイルは上書きしません）";
        if (!Dialogs.Confirm(
            $"{PullSourceStorage.FullLabel}\n  ↓\n{TransferTargetStorage.FullLabel}\n\n{tracks.Count:N0} 曲を{verb}しますか？{warningNote}",
            $"ストレージ間{verb}の確認", warning: moveSource))
            return;

        BeginBusy();
        var cts = ReplaceCts();
        bool wasCancelled = false;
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
                fastDirectMove: FastDirectMove);

            _appendLogs(res.Log);
            StatusText = $"ストレージ間{verb}完了: 楽曲 {res.CopiedTracks:N0} / 付属 {res.CopiedCompanions:N0} / スキップ {res.Skipped:N0} / エラー {res.Failed:N0}";
            Dialogs.Info(StatusText, $"{verb}完了");
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            StatusText = $"{verb}を中断しました。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }

        if (!wasCancelled)
            await ScanAndCompareAsync();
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

    /// <summary>ライブラリ画面（右クリック等）から指定アルバム・曲を指定ストレージへ直接転送する</summary>
    public Task TransferTracksToStorageAsync(
        IReadOnlyList<LibraryTrack> rawTracks,
        DeviceStorageItemViewModel targetStorage,
        string? sourceDescription = null) =>
        ExecuteTransferToStorageAsync(ApplyTransferExclusionFilters(rawTracks), targetStorage, sourceDescription);

    /// <summary>ライブラリ画面（右クリック等）から指定アルバム・曲を複数ストレージへ空き容量で自動振り分け転送する</summary>
    public Task AutoSplitTransferTracksAsync(
        IReadOnlyList<LibraryTrack> rawTracks,
        string? sourceDescription = null) =>
        ExecuteAutoSplitTransferAsync(ApplyTransferExclusionFilters(rawTracks), sourceDescription);

    private Task TransferToPlayerAsync()
    {
        if (TransferTargetStorage == null || _lastSummary == null) return Task.CompletedTask;
        return ExecuteTransferToStorageAsync(ResolveTransferToPlayerTargets(), TransferTargetStorage, null);
    }

    private async Task ExecuteTransferToStorageAsync(
        List<LibraryTrack> targets,
        DeviceStorageItemViewModel targetStorage,
        string? sourceDescription)
    {
        if (IsBusy) return;
        if (_canStartExclusive != null && !_canStartExclusive()) return;

        if (targets.Count == 0)
        {
            Dialogs.Info("転送対象の曲がありません（Off Vocal / TV Size 除外設定やファイル存在もご確認ください）。");
            return;
        }

        long totalBytes = targets.Sum(t => t.Asset.FileSize);
        long freeBytes = targetStorage.Storage.Info.FreeBytes;
        var capWarning = freeBytes > 0 && totalBytes > freeBytes
            ? $"\n\n⚠ 注意: 転送合計 ({FileSizeConverter.Format(totalBytes)}) が転送先の空き容量 ({FileSizeConverter.Format(freeBytes)}) を超えています！"
            : "";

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

        if (!Dialogs.Confirm(
            $"{header}を {targetStorage.FullLabel} へ転送しますか？\n" +
            $"（{string.Join(" / ", optParts)}）{capWarning}",
            "プレイヤーへの転送確認", warning: capWarning.Length > 0))
            return;

        BeginBusy();
        var cts = ReplaceCts();
        bool wasCancelled = false;
        try
        {
            var progress = new Progress<DeviceTransferProgress>(p =>
            {
                StatusText = p.Message;
                _reportActivity?.Invoke(p.Message, p.Done, p.Total, p.Total <= 0);
            });
            var res = await _syncService.TransferLibraryToStorageAsync(
                targets,
                targetStorage.Storage,
                _getLibraryRoot(),
                _getFolderTemplate(),
                CopyCompanions,
                _getVerifyCopies(),
                progress,
                cts.Token,
                optimizeArtworkForDap: OptimizeArtworkForDap,
                maxArtworkSizePx: MaxArtworkSizePx);

            _appendLogs(res.Log);
            StatusText = $"転送完了: 楽曲 {res.CopiedTracks:N0} / 付属 {res.CopiedCompanions:N0} / スキップ {res.Skipped:N0} / エラー {res.Failed:N0}";
            Dialogs.Info(StatusText, "転送完了");
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            StatusText = "転送を中断しました。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }

        if (!wasCancelled && Storages.Any(s => s.IsIncluded))
            await ScanAndCompareAsync();
    }

    private Task AutoSplitTransferAsync()
    {
        if (_lastSummary == null) return Task.CompletedTask;
        return ExecuteAutoSplitTransferAsync(ResolveTransferToPlayerTargets(), null);
    }

    private async Task ExecuteAutoSplitTransferAsync(List<LibraryTrack> targets, string? sourceDescription)
    {
        if (IsBusy) return;
        if (_canStartExclusive != null && !_canStartExclusive()) return;

        var activeStorages = Storages.Where(s => s.IsIncluded).Select(s => s.Storage).ToList();
        if (activeStorages.Count < 2)
        {
            Dialogs.Info("自動振り分けには 2 つ以上のストレージ（内蔵 + microSD 等）が必要です。");
            return;
        }

        if (targets.Count == 0)
        {
            Dialogs.Info("転送対象の曲がありません。");
            return;
        }

        var plan = PlayerSyncService.PlanAutoSplitAcrossStorages(targets, activeStorages);
        int assignedTotal = plan.Sum(p => p.Assigned.Count);
        int overflow = targets.Count - assignedTotal;
        if (assignedTotal == 0)
        {
            Dialogs.Error("すべてのストレージで空き容量が不足しているため振り分けできませんでした。");
            return;
        }
        var lines = plan.Select(p => $"・{p.Storage.Info.DisplayLabel}: {p.Assigned.Count:N0} 曲 ({FileSizeConverter.Format(p.AssignedBytes)})");
        var overflowNote = overflow > 0 ? $"\n※ 残り {overflow:N0} 曲は空き容量不足のため未割り当てです。" : "";
        var header = string.IsNullOrWhiteSpace(sourceDescription)
            ? $"{assignedTotal:N0} 曲"
            : $"「{sourceDescription}」の {assignedTotal:N0} 曲";

        if (!Dialogs.Confirm(
            $"空き容量をもとに {header}を複数ストレージへ自動振り分け転送しますか？\n\n{string.Join("\n", lines)}{overflowNote}",
            "空き容量自動振り分け転送の確認"))
            return;

        BeginBusy();
        var cts = ReplaceCts();
        bool wasCancelled = false;
        int totalTracks = 0, totalComp = 0, totalSkip = 0, totalFail = 0;
        int overallDone = 0;
        try
        {
            foreach (var (storage, assigned, _) in plan)
            {
                if (assigned.Count == 0) continue;
                int baseDone = overallDone;
                var progress = new Progress<DeviceTransferProgress>(p =>
                {
                    var msg = $"[{storage.Info.StorageName}] {p.Message}";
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
                    maxArtworkSizePx: MaxArtworkSizePx);
                _appendLogs(res.Log);
                totalTracks += res.CopiedTracks;
                totalComp   += res.CopiedCompanions;
                totalSkip   += res.Skipped;
                totalFail   += res.Failed;
                overallDone += assigned.Count;
            }
            StatusText = $"自動振り分け転送完了: 楽曲 {totalTracks:N0} / 付属 {totalComp:N0} / スキップ {totalSkip:N0} / エラー {totalFail:N0}";
            Dialogs.Info(StatusText, "自動振り分け転送完了");
        }
        catch (OperationCanceledException)
        {
            wasCancelled = true;
            StatusText = "自動振り分け転送を中断しました。";
        }
        finally
        {
            ReleaseCts();
            EndBusy();
        }

        if (!wasCancelled)
            await ScanAndCompareAsync();
    }

    private async Task TransferPlaylistAsync()
    {
        if (IsBusy || TransferTargetStorage == null) return;
        if (_canStartExclusive != null && !_canStartExclusive()) return;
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
