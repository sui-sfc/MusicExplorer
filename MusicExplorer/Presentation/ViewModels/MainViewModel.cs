using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.Services;
using MusicExplorer.Domain.ValueObjects;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.Converters;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

/// <summary>メイン画面全体の ViewModel</summary>
public sealed class MainViewModel : ViewModelBase
{
    private readonly IOrganizeUseCase _useCase;
    private readonly IPathResolver _pathResolver;
    private readonly INormalizer _normalizer;
    private readonly UndoService _undoService;
    private readonly StatsHistoryRepository _history;
    private readonly MappingConfigProvider _mappings;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;

    private CancellationTokenSource? _cts;
    private readonly Stopwatch _runTimer = new();
    private readonly Stopwatch _phaseTimer = new();
    private RunPhase? _lastPhase;
    private OrganizeResult? _lastResult;
    private readonly HashSet<string> _preferredDuplicateKeepPaths = new(PathUtil.Comparer);

    // バッチログ追記（UI スレッド負荷軽減）
    private readonly object _logBufferLock = new();
    private readonly List<LogEntry> _pendingLogs = [];
    private bool _logFlushScheduled;

    // 入力設定
    private string _inputDirectory = string.Empty;
    private string _outputDirectory = string.Empty;
    private string _trashDirectory = string.Empty;
    private string _folderTemplate = "{albumartist}/{year} - {album}/{disc_folder}";
    private string _fileNameTemplate = string.Empty;
    private OperationMode _operationMode = OperationMode.DryRun;
    private int _maxParallelism = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);
    private string _filterStartYearText = string.Empty;
    private string _filterEndYearText = string.Empty;
    private AudioQualityFilter _qualityFilter = AudioQualityFilter.All;
    private int _minRating;

    // オーディオマニア向けオプション
    private bool _includeLyricsSidecars = true;
    private bool _exportEmbeddedLyrics;
    private bool _includeAlbumCompanions = true;
    private bool _includeAllFolderImages;
    private bool _exportEmbeddedCoverArt = true;
    private bool _standardizeCoverFileName;
    private string _coverArtBaseName = "cover";

    // 詳細・安全オプション
    private bool _verifyCopies = true;
    private bool _detectDuplicates = true;
    private bool _useMetadataCache = true;
    private bool _cleanEmptySourceFolders;
    private bool _allowInPlaceMove;
    private bool _fastDirectMove;
    private bool _useNoMetadataFolder;
    private string _noMetadataFolderName = "_Untagged";
    private bool _verboseLog;

    // 実行状態・進捗
    private bool _isRunning;
    private bool _isIndeterminate;
    private double _progressTotal = 1;
    private double _progressValue;
    private string _progressMessage = "待機中";
    private string _currentFile = string.Empty;
    private string _elapsedText = string.Empty;
    private string _etaText = string.Empty;
    private string _throughputText = string.Empty;
    private string _statusMessage = string.Empty;
    private string _lastRunText = string.Empty;
    private TaskbarItemProgressState _taskbarState = TaskbarItemProgressState.None;

    // 他タブの進捗（全タブ共通アクティビティバー用）
    private string? _externalActivityMessage;
    private double _externalActivityValue;
    private double _externalActivityTotal = 1;
    private bool _externalActivityIndeterminate;

    // 集計バー
    private int _summaryScanned, _summaryProcessed, _summarySkipped, _summaryDuplicates, _summaryFiltered, _summaryErrors;
    private string _processedLabel = "整理予定";

    // ログ・ファイル一覧フィルタ
    private LogLevel _logFilterLevel = LogLevel.Info;
    private string _logSearch = string.Empty;
    private bool _autoScroll = true;
    private string _assetFilter = "すべて";
    private string _assetSearch = string.Empty;

    // プレイヤー接続通知バナー
    private string _playerBannerText = string.Empty;

    public event EventHandler? LogAppended;
    public event EventHandler? OpenLibraryTabRequested;
    public event EventHandler? OpenOrganizeTabRequested;
    public event EventHandler? OpenPlayerTabRequested;
    public event EventHandler? OpenTagManagerTabRequested;
    public event EventHandler? OpenSettingsTabRequested;

    public MainViewModel(
        IOrganizeUseCase useCase,
        IPathResolver pathResolver,
        INormalizer normalizer,
        UndoService undoService,
        StatsHistoryRepository history,
        MappingConfigProvider mappings,
        LibraryService libraryService,
        UserPreferences preferences,
        IDeviceProvider deviceProvider,
        PlayerSyncService playerSyncService,
        TagCleanupService tagCleanupService,
        LibraryHealthService libraryHealthService,
        MetadataEnrichmentService metadataEnrichmentService,
        TagHistoryRepository tagHistoryRepository,
        IMetadataExtractor metadataExtractor,
        ReplayGainAnalyzer replayGainAnalyzer,
        MusicBrainzClient musicBrainzClient,
        VocaDbClient vocaDbClient,
        LrclibClient lrclibClient,
        CustomLyricsService customLyricsService)
    {
        _useCase = useCase;
        _pathResolver = pathResolver;
        _normalizer = normalizer;
        _undoService = undoService;
        _history = history;
        _mappings = mappings;

        Statistics = new StatisticsViewModel();
        Library = new LibraryViewModel(libraryService, preferences);
        Library.ConnectCustomLyrics(customLyricsService, undoService);
        Preferences = preferences;
        Settings = new SettingsViewModel(Preferences);
        ApplyPreferences(Preferences);

        Player = new PlayerViewModel(
            deviceProvider,
            libraryService,
            playerSyncService,
            Preferences,
            getLibraryRoot: () => OutputDirectory.Trim(),
            getFolderTemplate: () => FolderTemplate.Trim(),
            getVerifyCopies: () => VerifyCopies,
            setInputDirectory: dir => InputDirectory = dir,
            appendLogs: AppendLogsSafe,
            reportActivity: ReportExternalActivity);

        TagManager = new TagManagerViewModel(
            libraryService,
            tagCleanupService,
            metadataEnrichmentService,
            tagHistoryRepository,
            musicBrainzClient,
            vocaDbClient,
            lrclibClient,
            reloadLibraryCallback: () => Library.ReloadAsync(),
            appendLogs: AppendLogsSafe,
            reportActivity: ReportExternalActivity,
            preferences: Preferences,
            openLibraryTabCallback: () => OpenLibraryTabRequested?.Invoke(this, EventArgs.Empty));

        Health = new LibraryHealthViewModel(
            libraryService,
            libraryHealthService,
            metadataEnrichmentService,
            metadataExtractor,
            replayGainAnalyzer,
            getTrashDirectory: () => TrashDirectory.Trim(),
            reloadLibraryCallback: () => Library.ReloadAsync(),
            appendLogs: AppendLogsSafe,
            reportActivity: ReportExternalActivity,
            notifyTagHistoryChanged: () =>
            {
                TagManager.MarkDirty();
                TagManager.NotifyTagHistoryChanged();
            },
            preferences: Preferences);

        // ライブラリを中心とした動線ハブを接続
        Library.EnableTagEditing(metadataEnrichmentService, async editedPaths =>
        {
            TagManager.MarkDirty();
            Health.MarkDirty();
            TagManager.NotifyTagHistoryChanged();
            await Player.RefreshComparisonAfterTagEditAsync(editedPaths);
        });
        Library.ConnectHub(
            player: Player,
            tagManager: TagManager,
            importFolderCallback: ScanFolderToLibraryAsync,
            openOrganizeTabCallback: () => OpenOrganizeTabRequested?.Invoke(this, EventArgs.Empty),
            openPlayerTabCallback: () => OpenPlayerTabRequested?.Invoke(this, EventArgs.Empty),
            openTagManagerTabCallback: () => OpenTagManagerTabRequested?.Invoke(this, EventArgs.Empty),
            undoTagEditCallback: () => TagManager.UndoLastTagBatchAsync(),
            canUndoTagEdit: () => !TagManager.IsBusy && TagManager.CanUndoTagEdit);
        Library.OpenInTagManagerRequested += async (_, req) =>
        {
            OpenTagManagerTabRequested?.Invoke(this, EventArgs.Empty);
            await TagManager.FocusTracksAsync(req.Tracks, req.Action);
        };

        Player.BusyChanged     += (_, _) => NotifyTaskStateChanged();
        TagManager.BusyChanged += (_, _) => NotifyTaskStateChanged();
        Health.BusyChanged     += (_, _) => NotifyTaskStateChanged();
        TagManager.TagHistoryChanged += (_, _) => Library.NotifyTagHistoryChanged();
        TagManager.StatusReported    += (_, msg) => StatusMessage = msg;
        TagManager.TracksTagsEdited  += async (_, paths) => await Player.RefreshComparisonAfterTagEditAsync(paths);
        Health.TracksTagsEdited      += async (_, paths) => await Player.RefreshComparisonAfterTagEditAsync(paths);

        Player.ComparisonUpdated += (_, summary) => OnPlayerComparisonUpdated(summary);
        Player.DevicesChanged += (_, names) =>
        {
            if (Preferences.ShowPlayerConnectedBanner)
                PlayerBannerText = $"オーディオプレイヤーを検出しました: {names}";
        };

        LogView = CollectionViewSource.GetDefaultView(Logs);
        LogView.Filter = FilterLog;

        AssetsView = CollectionViewSource.GetDefaultView(Assets);
        AssetsView.Filter = FilterAsset;

        StartCommand                = new AsyncRelayCommand(StartAsync, () => !IsRunning);
        StopCommand                 = new RelayCommand(Stop, () => IsRunning);
        StopAnyCommand              = new RelayCommand(StopAll, () => IsAnyTaskRunning);
        ToggleThemeCommand          = new RelayCommand(ToggleTheme);
        AppTheme.Changed += () =>
        {
            OnPropertyChanged(nameof(ThemeButtonText));
            LogView.Refresh(); // ログの文字色を引き直す
        };
        OpenSettingsTabCommand      = new RelayCommand(() => OpenSettingsTabRequested?.Invoke(this, EventArgs.Empty));
        OpenPreferencesFileCommand  = new RelayCommand(OpenPreferencesFile);
        UndoLastRunCommand          = new AsyncRelayCommand(UndoLastRunAsync, CanUndoLastRun);
        UndoRunCommand              = new AsyncRelayCommand(UndoSpecificRunAsync, p => !IsRunning && p is RunHistoryItem { CanUndo: true });
        BrowseInputCommand          = new RelayCommand(() => { if (Dialogs.PickFolder("整理する音楽フォルダを選択", InputDirectory) is { } d) InputDirectory = d; });
        BrowseOutputCommand         = new RelayCommand(() => { if (Dialogs.PickFolder("保存先フォルダを選択", OutputDirectory) is { } d) OutputDirectory = d; });
        BrowseTrashCommand          = new RelayCommand(() => { if (Dialogs.PickFolder("重複の退避先フォルダを選択", TrashDirectory) is { } d) TrashDirectory = d; });
        OpenInputCommand            = new RelayCommand(() => Shell.OpenFolder(InputDirectory), () => Directory.Exists(InputDirectory));
        OpenOutputCommand           = new RelayCommand(() => Shell.OpenFolder(OutputDirectory), () => Directory.Exists(OutputDirectory));
        OpenTrashCommand            = new RelayCommand(() => Shell.OpenFolder(TrashDirectory), () => Directory.Exists(TrashDirectory));
        ClearFilterCommand          = new RelayCommand(ClearOrganizeFilter);
        OpenMappingsCommand         = new RelayCommand(OpenMappings);
        OpenDataFolderCommand       = new RelayCommand(() => { AppPaths.EnsureCreated(); Shell.OpenFolder(AppPaths.DataDirectory); });
        OpenLicenseCommand          = new RelayCommand(OpenLicenseFile);
        InsertVariableCommand       = new RelayCommand(InsertVariable);
        ClearLogCommand             = new RelayCommand(() => Logs.Clear());
        SaveLogCommand              = new RelayCommand(SaveLog, () => Logs.Count > 0);
        ExportCsvCommand            = new RelayCommand(ExportCsv, () => Assets.Count > 0);
        ClearHistoryCommand         = new RelayCommand(ClearHistory);
        OpenFileCommand             = new RelayCommand(OpenAssetFile);
        ShowInExplorerCommand       = new RelayCommand(ShowAssetInExplorer);
        ShowOutputInExplorerCommand = new RelayCommand(ShowAssetOutputInExplorer);
        KeepDuplicateCommand        = new RelayCommand(KeepDuplicate, p => !IsRunning && p is DuplicateFileViewModel { CanSetKept: true });
        RecycleDuplicateCommand     = new RelayCommand(RecycleDuplicate);
        RecycleAllDuplicatesCommand = new RelayCommand(RecycleAllDuplicates, () => DuplicateGroups.Any(g => g.Files.Any(f => f.CanRecycle)));
        OpenPlayerAndScanCommand    = new AsyncRelayCommand(async () =>
        {
            PlayerBannerText = string.Empty;
            OpenPlayerTabRequested?.Invoke(this, EventArgs.Empty);
            await Player.ScanAndCompareAsync();
        });
        DismissPlayerBannerCommand  = new RelayCommand(() => PlayerBannerText = string.Empty);

        Statistics.LoadHistory(_history);
    }

    public UserPreferences Preferences { get; }
    public SettingsViewModel Settings { get; }
    public StatisticsViewModel Statistics { get; }
    public LibraryViewModel Library { get; }
    public PlayerViewModel Player { get; }
    public TagManagerViewModel TagManager { get; }
    public LibraryHealthViewModel Health { get; }

    public string PlayerBannerText { get => _playerBannerText; private set => SetField(ref _playerBannerText, value); }
    public ICommand OpenPlayerAndScanCommand { get; }
    public ICommand DismissPlayerBannerCommand { get; }

    public RangeObservableCollection<LogEntry> Logs { get; } = [];
    public ICollectionView LogView { get; }
    public RangeObservableCollection<TrackAssetViewModel> Assets { get; } = [];
    public ICollectionView AssetsView { get; }
    public ObservableCollection<DuplicateGroupViewModel> DuplicateGroups { get; } = [];

    // プリセット・選択肢
    public IReadOnlyList<string> FolderPresets => TemplateVariables.FolderPresets;
    public IReadOnlyList<string> FileNamePresets => TemplateVariables.FileNamePresets;
    public IReadOnlyList<TemplateVariable> Variables => TemplateVariables.All;
    public IReadOnlyList<string> CoverNamePresets { get; } = ["cover", "folder", "front", "AlbumArt"];
    public IReadOnlyList<OperationMode> OperationModes { get; } = [OperationMode.DryRun, OperationMode.Copy, OperationMode.Move];
    public IReadOnlyList<AudioQualityFilter> QualityFilters { get; } =
    [
        AudioQualityFilter.All,
        AudioQualityFilter.LosslessAndAbove,
        AudioQualityFilter.HiResAndAbove,
        AudioQualityFilter.DsdOnly,
        AudioQualityFilter.LossyOnly,
    ];
    public IReadOnlyList<KeyValuePair<int, string>> MinRatingOptions { get; } =
    [
        new(0, "★ すべて"),
        new(1, "★1 以上"),
        new(2, "★2 以上"),
        new(3, "★3 以上"),
        new(4, "★4 以上"),
        new(5, "★5 のみ"),
    ];
    public IReadOnlyList<KeyValuePair<LogLevel, string>> LogFilters { get; } =
    [
        new(LogLevel.Debug,   "すべて（詳細含む）"),
        new(LogLevel.Info,    "情報以上"),
        new(LogLevel.Success, "完了・注意・エラー"),
        new(LogLevel.Warning, "注意・エラーのみ"),
        new(LogLevel.Error,   "エラーのみ"),
    ];
    public IReadOnlyList<string> AssetFilters { get; } = ["すべて", "整理予定", "処理済み", "スキップ", "重複", "対象外", "エラー", "プレイヤー転送済み", "プレイヤー未転送"];

    // コマンド
    public ICommand StartCommand { get; }
    public ICommand StopCommand { get; }
    public ICommand StopAnyCommand { get; }
    public ICommand ToggleThemeCommand { get; }
    public ICommand OpenSettingsTabCommand { get; }
    public ICommand OpenPreferencesFileCommand { get; }
    public ICommand UndoLastRunCommand { get; }
    public ICommand UndoRunCommand { get; }
    public ICommand BrowseInputCommand { get; }
    public ICommand BrowseOutputCommand { get; }
    public ICommand BrowseTrashCommand { get; }
    public ICommand OpenInputCommand { get; }
    public ICommand OpenOutputCommand { get; }
    public ICommand OpenTrashCommand { get; }
    public ICommand ClearFilterCommand { get; }
    public ICommand OpenMappingsCommand { get; }
    public ICommand OpenDataFolderCommand { get; }
    public ICommand OpenLicenseCommand { get; }
    public ICommand InsertVariableCommand { get; }
    public ICommand ClearLogCommand { get; }
    public ICommand SaveLogCommand { get; }
    public ICommand ExportCsvCommand { get; }
    public ICommand ClearHistoryCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand ShowOutputInExplorerCommand { get; }
    public ICommand KeepDuplicateCommand { get; }
    public ICommand RecycleDuplicateCommand { get; }
    public ICommand RecycleAllDuplicatesCommand { get; }

    // テーマ切替
    public IReadOnlyList<KeyValuePair<ThemeChoice, string>> ThemeOptions => AppTheme.Options;
    public ThemeChoice Theme
    {
        get => Preferences.Theme;
        set
        {
            if (Preferences.Theme == value) return;
            Preferences.Theme = value;
            Preferences.Save();
            OnPropertyChanged();
            AppTheme.Set(value);
        }
    }
    public string ThemeButtonText => AppTheme.IsDark ? "ライト表示" : "ダーク表示";

    // 全タブ共通アクティビティバー
    public bool IsAnyTaskRunning => IsRunning || Player.IsBusy || TagManager.IsBusy || Health.IsBusy || Library.IsSavingTags;
    public bool ShowActivityBar => IsRunning || !string.IsNullOrEmpty(_externalActivityMessage);
    public string ActivityMessage => IsRunning
        ? (string.IsNullOrEmpty(CurrentFile) ? ProgressMessage : $"{ProgressMessage}  —  {CurrentFile}")
        : (_externalActivityMessage ?? string.Empty);
    public double ActivityProgressValue => IsRunning ? ProgressValue : _externalActivityValue;
    public double ActivityProgressTotal => IsRunning ? (ProgressTotal > 0 ? ProgressTotal : 1) : (_externalActivityTotal > 0 ? _externalActivityTotal : 1);
    public bool ActivityIsIndeterminate => IsRunning ? IsIndeterminate : _externalActivityIndeterminate;
    public string ActivityPercentText => ActivityIsIndeterminate
        ? string.Empty
        : $"{Math.Clamp(ActivityProgressValue / ActivityProgressTotal, 0, 1) * 100:F0}%";

    // 設定プロパティ
    public string InputDirectory { get => _inputDirectory; set { if (SetField(ref _inputDirectory, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string OutputDirectory { get => _outputDirectory; set { if (SetField(ref _outputDirectory, value)) { OnPropertyChanged(nameof(TemplatePreview)); CommandManager.InvalidateRequerySuggested(); } } }
    public string TrashDirectory { get => _trashDirectory; set { if (SetField(ref _trashDirectory, value)) CommandManager.InvalidateRequerySuggested(); } }
    public string FolderTemplate { get => _folderTemplate; set { if (SetField(ref _folderTemplate, value)) OnPropertiesChanged(nameof(TemplatePreview), nameof(TemplateProblem)); } }
    public string FileNameTemplate { get => _fileNameTemplate; set { if (SetField(ref _fileNameTemplate, value)) OnPropertiesChanged(nameof(TemplatePreview), nameof(TemplateProblem)); } }
    public OperationMode OperationMode { get => _operationMode; set { if (SetField(ref _operationMode, value)) OnPropertyChanged(nameof(StartButtonText)); } }
    public int MaxParallelism { get => _maxParallelism; set => SetField(ref _maxParallelism, Math.Clamp(value, 1, 16)); }

    public string FilterStartYearText { get => _filterStartYearText; set { if (SetField(ref _filterStartYearText, value)) OnPropertiesChanged(nameof(HasOrganizeFilter), nameof(OrganizeYearFilterError)); } }
    public string FilterEndYearText   { get => _filterEndYearText;   set { if (SetField(ref _filterEndYearText, value)) OnPropertiesChanged(nameof(HasOrganizeFilter), nameof(OrganizeYearFilterError)); } }
    public AudioQualityFilter QualityFilter { get => _qualityFilter; set { if (SetField(ref _qualityFilter, value)) OnPropertyChanged(nameof(HasOrganizeFilter)); } }
    public int MinRating { get => _minRating; set { if (SetField(ref _minRating, value)) OnPropertyChanged(nameof(HasOrganizeFilter)); } }
    public bool HasOrganizeFilter => !string.IsNullOrWhiteSpace(_filterStartYearText) || !string.IsNullOrWhiteSpace(_filterEndYearText) || _qualityFilter != AudioQualityFilter.All || _minRating > 0;

    public string OrganizeYearFilterError
    {
        get
        {
            int? from = null, to = null;
            if (!string.IsNullOrWhiteSpace(_filterStartYearText))
            {
                if (!int.TryParse(_filterStartYearText.Trim(), out var y) || y < 1000 || y > 9999)
                    return "開始年は 4 桁の西暦（例: 2020）で入力してください";
                from = y;
            }
            if (!string.IsNullOrWhiteSpace(_filterEndYearText))
            {
                if (!int.TryParse(_filterEndYearText.Trim(), out var y) || y < 1000 || y > 9999)
                    return "終了年は 4 桁の西暦（例: 2025）で入力してください";
                to = y;
            }
            if (from.HasValue && to.HasValue && from.Value > to.Value)
                return "開始年が終了年より後になっています";
            return string.Empty;
        }
    }

    // オーディオマニア向けオプションプロパティ
    public bool IncludeLyricsSidecars    { get => _includeLyricsSidecars;    set => SetField(ref _includeLyricsSidecars, value); }
    public bool ExportEmbeddedLyrics     { get => _exportEmbeddedLyrics;     set => SetField(ref _exportEmbeddedLyrics, value); }
    public bool IncludeAlbumCompanions   { get => _includeAlbumCompanions;   set => SetField(ref _includeAlbumCompanions, value); }
    public bool IncludeAllFolderImages   { get => _includeAllFolderImages;   set => SetField(ref _includeAllFolderImages, value); }
    public bool ExportEmbeddedCoverArt   { get => _exportEmbeddedCoverArt;   set => SetField(ref _exportEmbeddedCoverArt, value); }
    public bool StandardizeCoverFileName { get => _standardizeCoverFileName; set => SetField(ref _standardizeCoverFileName, value); }
    public string CoverArtBaseName       { get => _coverArtBaseName;         set => SetField(ref _coverArtBaseName, value); }

    public bool VerifyCopies             { get => _verifyCopies;             set => SetField(ref _verifyCopies, value); }
    public bool DetectDuplicates         { get => _detectDuplicates;         set => SetField(ref _detectDuplicates, value); }
    public bool UseMetadataCache         { get => _useMetadataCache;         set => SetField(ref _useMetadataCache, value); }
    public bool CleanEmptySourceFolders  { get => _cleanEmptySourceFolders;  set => SetField(ref _cleanEmptySourceFolders, value); }
    public bool AllowInPlaceMove         { get => _allowInPlaceMove;         set => SetField(ref _allowInPlaceMove, value); }
    public bool FastDirectMove           { get => _fastDirectMove;           set => SetField(ref _fastDirectMove, value); }
    public bool UseNoMetadataFolder      { get => _useNoMetadataFolder;      set => SetField(ref _useNoMetadataFolder, value); }
    public string NoMetadataFolderName   { get => _noMetadataFolderName;     set => SetField(ref _noMetadataFolderName, value); }
    public bool VerboseLog               { get => _verboseLog;               set => SetField(ref _verboseLog, value); }

    public bool IsRunning
    {
        get => _isRunning;
        private set
        {
            if (SetField(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(IsIdle));
                NotifyTaskStateChanged();
            }
        }
    }
    public bool IsIdle => !IsRunning;

    public string StartButtonText => OperationMode switch
    {
        OperationMode.DryRun => "DRY_RUN を実行",
        OperationMode.Copy   => "COPY を実行",
        OperationMode.Move   => "MOVE を実行",
        _ => "実行",
    };

    public string AppVersion => BuildVersionText(Assembly.GetExecutingAssembly()) + (AppPaths.IsPortable ? " (Portable)" : "");

    /// <summary>
    /// 「v1.0.0 (abc1234)」のように、ビルド元のコミットも表示する（同じ版番号のビルドを見分けられるように）。
    /// コミットは SDK がビルド時に InformationalVersion へ「+コミット」として埋め込む。
    /// </summary>
    public static string BuildVersionText(Assembly assembly)
    {
        var version = assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var info = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var plus = info?.IndexOf('+') ?? -1;
        if (info == null || plus < 0 || plus + 1 >= info.Length) return $"v{version}";
        var commit = info[(plus + 1)..];
        return $"v{version} ({(commit.Length > 7 ? commit[..7] : commit)})";
    }
    public string DataDirectory => AppPaths.DataDirectory;

    // テンプレートプレビュー（ハイレゾ FLAC サンプル）
    private static readonly TrackAsset SampleTrack = new()
    {
        SourcePath = @"C:\Downloads\01_So_What.flac",
        NormalizedArtist = "Miles Davis",
        NormalizedAlbumArtist = "Miles Davis",
        NormalizedGenre = "Jazz",
        NormalizedLabel = "Columbia",
        Metadata = new AudioMetadata
        {
            Title = "So What",
            Artist = "Miles Davis",
            AlbumArtist = "Miles Davis",
            Album = "Kind of Blue",
            TrackNumber = 1,
            TrackTotal = 5,
            DiscNumber = 1,
            DiscTotal = 1,
            Year = 1959,
            OriginalYear = 1959,
            Genre = "Jazz",
            Composer = "Miles Davis",
            Label = "Columbia",
            CatalogNumber = "CS 8163",
            Rating = 5,
            FormatLabel = "FLAC",
            SampleRate = 192000,
            BitDepth = 24,
            Channels = 2,
            IsLossless = true,
        },
    };

    public string TemplatePreview
    {
        get
        {
            var root = string.IsNullOrWhiteSpace(OutputDirectory) ? @"D:\Music" : OutputDirectory;
            var path = _pathResolver.Resolve(SampleTrack, new PathOptions(root, FolderTemplate, FileNameTemplate));
            return $"例: {path}";
        }
    }

    public string TemplateProblem
    {
        get
        {
            var unknown = _pathResolver.FindUnknownVariables(FolderTemplate)
                .Concat(_pathResolver.FindUnknownVariables(FileNameTemplate))
                .Distinct().ToList();
            return unknown.Count > 0 ? $"使えない変数があります: {string.Join(" ", unknown)}" : string.Empty;
        }
    }

    // 進捗プロパティ
    public bool IsIndeterminate { get => _isIndeterminate; private set => SetField(ref _isIndeterminate, value); }
    public double ProgressTotal { get => _progressTotal; private set { if (SetField(ref _progressTotal, value)) OnPropertiesChanged(nameof(ProgressFraction), nameof(ProgressPercentText)); } }
    public double ProgressValue { get => _progressValue; private set { if (SetField(ref _progressValue, value)) OnPropertiesChanged(nameof(ProgressFraction), nameof(ProgressPercentText)); } }
    public double ProgressFraction => ProgressTotal > 0 ? Math.Clamp(ProgressValue / ProgressTotal, 0, 1) : 0;
    public string ProgressPercentText => IsIndeterminate ? "" : $"{ProgressFraction * 100:F0}%";
    public string ProgressMessage { get => _progressMessage; private set => SetField(ref _progressMessage, value); }
    public string CurrentFile { get => _currentFile; private set => SetField(ref _currentFile, value); }
    public string ElapsedText { get => _elapsedText; private set => SetField(ref _elapsedText, value); }
    public string EtaText { get => _etaText; private set => SetField(ref _etaText, value); }
    public string ThroughputText { get => _throughputText; private set => SetField(ref _throughputText, value); }
    public string StatusMessage { get => _statusMessage; private set => SetField(ref _statusMessage, value); }
    public string LastRunText { get => _lastRunText; private set => SetField(ref _lastRunText, value); }
    public TaskbarItemProgressState TaskbarState { get => _taskbarState; private set => SetField(ref _taskbarState, value); }

    public int SummaryScanned    { get => _summaryScanned;    private set => SetField(ref _summaryScanned, value); }
    public int SummaryProcessed  { get => _summaryProcessed;  private set => SetField(ref _summaryProcessed, value); }
    public int SummarySkipped    { get => _summarySkipped;    private set => SetField(ref _summarySkipped, value); }
    public int SummaryDuplicates { get => _summaryDuplicates; private set => SetField(ref _summaryDuplicates, value); }
    public int SummaryFiltered   { get => _summaryFiltered;   private set => SetField(ref _summaryFiltered, value); }
    public int SummaryErrors     { get => _summaryErrors;     private set => SetField(ref _summaryErrors, value); }
    public string ProcessedLabel { get => _processedLabel;    private set => SetField(ref _processedLabel, value); }

    // ログ・ファイル一覧フィルタプロパティ
    public LogLevel LogFilterLevel { get => _logFilterLevel; set { if (SetField(ref _logFilterLevel, value)) LogView.Refresh(); } }
    public string LogSearch        { get => _logSearch;      set { if (SetField(ref _logSearch, value)) LogView.Refresh(); } }
    public bool AutoScroll         { get => _autoScroll;     set => SetField(ref _autoScroll, value); }
    public string AssetFilter      { get => _assetFilter;    set { if (SetField(ref _assetFilter, value)) { AssetsView.Refresh(); OnPropertyChanged(nameof(AssetCountText)); } } }
    public string AssetSearch      { get => _assetSearch;    set { if (SetField(ref _assetSearch, value)) { AssetsView.Refresh(); OnPropertyChanged(nameof(AssetCountText)); } } }
    public string AssetCountText   => Assets.Count == 0 ? "" : $"{AssetsView.Cast<object>().Count():N0} / {Assets.Count:N0} 曲";

    public string DuplicateSummary
    {
        get
        {
            if (DuplicateGroups.Count == 0) return "重複ファイルはありません";
            int extra = DuplicateGroups.Sum(g => g.Files.Count(f => f.CanRecycle));
            long wasted = DuplicateGroups.Sum(g => g.Files.Count > 0 ? g.Files[0].Asset.FileSize * g.Files.Count(f => f.CanRecycle) : 0);
            return $"{DuplicateGroups.Count:N0} グループ / 余分なファイル {extra:N0} 件（削減できる容量: {FileSizeConverter.Format(wasted)}）";
        }
    }

    public AppSettings BuildSettings() => new()
    {
        InputDirectory              = InputDirectory.Trim(),
        OutputDirectory             = OutputDirectory.Trim(),
        TrashDirectory              = TrashDirectory.Trim(),
        FolderTemplate              = FolderTemplate.Trim(),
        FileNameTemplate            = FileNameTemplate.Trim(),
        Mode                        = OperationMode,
        MaxDegreeOfParallelism      = MaxParallelism,
        FilterStartYear             = int.TryParse(FilterStartYearText.Trim(), out var ys) && ys is >= 1000 and <= 9999 ? ys : null,
        FilterEndYear               = int.TryParse(FilterEndYearText.Trim(), out var ye) && ye is >= 1000 and <= 9999 ? ye : null,
        QualityFilter               = QualityFilter,
        MinRating                   = MinRating,
        IncludeLyricsSidecars       = IncludeLyricsSidecars,
        ExportEmbeddedLyrics        = ExportEmbeddedLyrics,
        IncludeAlbumCompanions      = IncludeAlbumCompanions,
        IncludeAllFolderImages      = IncludeAllFolderImages,
        ExportEmbeddedCoverArt      = ExportEmbeddedCoverArt,
        StandardizeCoverFileName    = StandardizeCoverFileName,
        CoverArtBaseName            = CoverArtBaseName.Trim(),
        VerifyCopies                = VerifyCopies,
        DetectDuplicates            = DetectDuplicates,
        UseMetadataCache            = UseMetadataCache,
        CleanEmptySourceFolders     = CleanEmptySourceFolders,
        AllowInPlaceMove            = AllowInPlaceMove,
        FastDirectMove              = FastDirectMove,
        NoMetadataFolderName        = UseNoMetadataFolder ? NoMetadataFolderName.Trim() : string.Empty,
        VerboseLog                  = VerboseLog,
        PreferredDuplicateKeepPaths = _preferredDuplicateKeepPaths.Count > 0 ? [.. _preferredDuplicateKeepPaths] : [],
    };

    private void AppendLogsSafe(IReadOnlyList<LogEntry> entries)
    {
        if (entries.Count == 0) return;
        if (_dispatcher.CheckAccess())
        {
            Logs.AddRange(entries);
            LogAppended?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                Logs.AddRange(entries);
                LogAppended?.Invoke(this, EventArgs.Empty);
            }));
        }
    }

    private void ReportExternalActivity(string? message, double value, double total, bool indeterminate)
    {
        void Apply()
        {
            _externalActivityMessage = message;
            _externalActivityValue = value;
            _externalActivityTotal = total > 0 ? total : 1;
            _externalActivityIndeterminate = indeterminate;
            NotifyActivityChanged();
            if (!IsRunning)
            {
                TaskbarState = string.IsNullOrEmpty(message)
                    ? TaskbarItemProgressState.None
                    : indeterminate
                        ? TaskbarItemProgressState.Indeterminate
                        : TaskbarItemProgressState.Normal;
            }
        }

        if (_dispatcher.CheckAccess()) Apply();
        else _dispatcher.BeginInvoke(new Action(Apply));
    }

    private void NotifyTaskStateChanged()
    {
        OnPropertiesChanged(nameof(IsAnyTaskRunning), nameof(ShowActivityBar));
        NotifyActivityChanged();
        Library.NotifyTagHistoryChanged();
        CommandManager.InvalidateRequerySuggested();
    }

    private void NotifyActivityChanged()
    {
        OnPropertiesChanged(
            nameof(ShowActivityBar),
            nameof(ActivityMessage),
            nameof(ActivityProgressValue),
            nameof(ActivityProgressTotal),
            nameof(ActivityIsIndeterminate),
            nameof(ActivityPercentText));
    }

    public void StopAll()
    {
        Stop();
        Player.Stop();
        TagManager.Stop();
        Health.Stop();
    }

    private void ToggleTheme() => Theme = AppTheme.IsDark ? ThemeChoice.Light : ThemeChoice.Dark;

    /// <summary>ライブラリタブからフォルダを選んで直接スキャン（DRY_RUN）し、ライブラリへ登録して表示する</summary>
    public async Task ScanFolderToLibraryAsync()
    {
        if (IsRunning) return;
        var picked = Dialogs.PickFolder("ライブラリへ読み込む音楽フォルダを選択", InputDirectory);
        if (string.IsNullOrWhiteSpace(picked)) return;

        InputDirectory = picked;
        SavePreferences();

        var settings = BuildSettings();
        settings.InputDirectory = picked;
        settings.Mode = OperationMode.DryRun;

        await ExecuteOrganizeAsync(settings, reloadLibraryImmediately: true);
    }

    public async Task StartAsync()
    {
        if (IsRunning) return;
        if (!string.IsNullOrEmpty(OrganizeYearFilterError))
        {
            Dialogs.Error(OrganizeYearFilterError, "発売年フィルタを確認してください");
            return;
        }
        var settings = BuildSettings();
        var validation = SettingsValidator.Validate(settings, _pathResolver);
        if (!validation.IsValid)
        {
            Dialogs.Error(string.Join("\n", validation.Errors), "設定を確認してください");
            return;
        }
        if (validation.Warnings.Count > 0
            && !Dialogs.Confirm(string.Join("\n", validation.Warnings) + "\n\nこのまま続行しますか？", "注意", warning: true))
            return;

        // 高速直接移動は検証・ディスク同期を省くため、設定に関係なく必ず警告する
        if (settings.Mode == OperationMode.Move && (Preferences.ConfirmBeforeDestructiveOperation || settings.FastDirectMove))
        {
            var fastNote = settings.FastDirectMove
                ? "\n※「高速直接移動（検証・ディスク同期省略・自己責任）」が有効です。"
                : "";
            if (!Dialogs.Confirm(
                $"MOVE モードで実行します。\n元の場所からファイルが直接移動されます。{fastNote}\n\n入力: {settings.InputDirectory}\n保存先: {settings.OutputDirectory}\n\n実行しますか？",
                "MOVE モードの確認", warning: true))
                return;
        }

        SavePreferences();
        await ExecuteOrganizeAsync(settings, reloadLibraryImmediately: false);
    }

    private async Task ExecuteOrganizeAsync(AppSettings settings, bool reloadLibraryImmediately)
    {
        IsRunning = true;
        _cts = new CancellationTokenSource();
        _runTimer.Restart();
        _phaseTimer.Restart();
        _lastPhase = null;

        Logs.Clear();
        Assets.Clear();
        DuplicateGroups.Clear();
        SummaryScanned = SummaryProcessed = SummarySkipped = SummaryDuplicates = SummaryFiltered = SummaryErrors = 0;
        ProcessedLabel = settings.Mode == OperationMode.DryRun ? "整理予定" : OrganizeUseCase.ModeLabel(settings.Mode);
        IsIndeterminate = true;
        ProgressTotal = 1;
        ProgressValue = 0;
        ProgressMessage = reloadLibraryImmediately ? "音楽フォルダをスキャンしてライブラリへ登録中..." : "開始しています...";
        CurrentFile = ElapsedText = EtaText = ThroughputText = StatusMessage = string.Empty;
        TaskbarState = TaskbarItemProgressState.Indeterminate;
        NotifyActivityChanged();

        var progress = new Progress<OrganizeProgress>(OnProgress);
        var log = new Progress<LogEntry>(EnqueueLog);

        try
        {
            var result = await _useCase.ExecuteAsync(settings, progress, log, _cts.Token);
            FlushPendingLogs();
            _lastResult = result;

            SummaryScanned    = result.TotalScanned;
            SummaryProcessed  = result.TotalProcessed;
            SummarySkipped    = result.TotalSkipped;
            SummaryDuplicates = result.TotalDuplicates;
            SummaryFiltered   = result.TotalFiltered;
            SummaryErrors     = result.TotalErrors;
            LastRunText       = $"最終実行: {DateTime.Now:HH:mm:ss} ({OrganizeUseCase.ModeLabel(result.Mode)})";

            Assets.ReplaceAll(result.Assets.Select(a =>
            {
                var presence = FindAssetPresence(a, Player.LastSummary);
                return new TrackAssetViewModel(a, presence);
            }));
            OnPropertyChanged(nameof(AssetCountText));

            bool allowChangeKept = result.Mode == OperationMode.DryRun;
            foreach (var g in result.DuplicateGroups)
                DuplicateGroups.Add(new DuplicateGroupViewModel(g, allowChangeKept));
            OnPropertyChanged(nameof(DuplicateSummary));

            Statistics.Update(result.Statistics);
            Statistics.LoadHistory(_history);
            Library.MarkDirty();
            TagManager.MarkDirty();
            Health.MarkDirty();

            if (reloadLibraryImmediately)
                await Library.ReloadAsync();

            TaskbarState = result.TotalErrors > 0 ? TaskbarItemProgressState.Error : TaskbarItemProgressState.None;
            StatusMessage = $"{OrganizeUseCase.ModeLabel(result.Mode)} 完了（{OrganizeUseCase.FormatElapsed(result.Elapsed)}）";
        }
        catch (OperationCanceledException)
        {
            FlushPendingLogs();
            TaskbarState = TaskbarItemProgressState.None;
            StatusMessage = "処理を中断しました";
            ProgressMessage = "中断しました";
        }
        catch (FileReservationConflictException ex)
        {
            TaskbarState = TaskbarItemProgressState.None;
            StatusMessage = "同じファイルを使う処理が実行中のため、整理を始めませんでした";
            Dialogs.Info(ex.Message, FileReservations.ConflictTitle);
        }
        catch (Exception ex)
        {
            TaskbarState = TaskbarItemProgressState.Error;
            Dialogs.Error($"処理中にエラーが発生しました:\n{ex.Message}");
        }
        finally
        {
            _runTimer.Stop();
            _phaseTimer.Stop();
            _lastPhase = null;
            IsRunning = false;
            IsIndeterminate = false;
            _cts?.Dispose();
            _cts = null;
            NotifyActivityChanged();
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private void OnPlayerComparisonUpdated(PlayerComparisonSummary? summary)
    {
        Library.ApplyDeviceComparison(summary);
        foreach (var vm in Assets)
            vm.ApplyDevicePresence(FindAssetPresence(vm.Asset, summary));
        AssetsView.Refresh();
        OnPropertyChanged(nameof(AssetCountText));
    }

    private static DevicePresence FindAssetPresence(TrackAsset a, PlayerComparisonSummary? summary)
    {
        if (summary == null) return DevicePresence.Empty;
        if (!string.IsNullOrEmpty(a.OutputPath))
        {
            var byOut = summary.FindPresence(a.OutputPath, a.FileSize);
            if (byOut.IsTransferred) return byOut;
        }
        return summary.FindPresence(a.SourcePath, a.FileSize);
    }

    private void OnProgress(OrganizeProgress p)
    {
        if (_lastPhase != p.Phase)
        {
            _lastPhase = p.Phase;
            _phaseTimer.Restart();
            ThroughputText = string.Empty;
            EtaText = string.Empty;
        }

        ProgressMessage = p.Message;
        CurrentFile = p.CurrentFile;
        ElapsedText = $"経過 {OrganizeUseCase.FormatElapsed(_runTimer.Elapsed)}";

        if (p.Total > 0)
        {
            IsIndeterminate = false;
            ProgressTotal = p.Total;
            ProgressValue = p.Done;
            TaskbarState = TaskbarItemProgressState.Normal;

            double phaseSec = _phaseTimer.Elapsed.TotalSeconds;
            if (p.Phase == RunPhase.Transferring && p.ProcessedBytes > 0 && phaseSec > 0.5)
            {
                double mbps = p.ProcessedBytes / (1024.0 * 1024.0) / phaseSec;
                ThroughputText = $"{mbps:F1} MB/s";
            }
            if (p.Done > 0 && p.Done < p.Total && phaseSec > 1.0)
            {
                double rem = phaseSec * (p.Total - p.Done) / p.Done;
                EtaText = $"残り約 {OrganizeUseCase.FormatElapsed(TimeSpan.FromSeconds(rem))}";
            }
            else EtaText = string.Empty;
        }
        else
        {
            IsIndeterminate = p.Phase != RunPhase.Completed;
            TaskbarState = IsIndeterminate ? TaskbarItemProgressState.Indeterminate : TaskbarItemProgressState.None;
            EtaText = ThroughputText = string.Empty;
        }
        NotifyActivityChanged();
    }

    private void EnqueueLog(LogEntry entry)
    {
        bool schedule = false;
        lock (_logBufferLock)
        {
            _pendingLogs.Add(entry);
            if (!_logFlushScheduled)
            {
                _logFlushScheduled = true;
                schedule = true;
            }
        }
        if (schedule)
            _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushPendingLogs));
    }

    private void FlushPendingLogs()
    {
        List<LogEntry> batch;
        lock (_logBufferLock)
        {
            _logFlushScheduled = false;
            if (_pendingLogs.Count == 0) return;
            batch = [.. _pendingLogs];
            _pendingLogs.Clear();
        }
        Logs.AddRange(batch);
        LogAppended?.Invoke(this, EventArgs.Empty);
    }

    private void Stop()
    {
        if (_cts != null && !_cts.IsCancellationRequested)
        {
            _cts.Cancel();
            ProgressMessage = "中断しています...";
            NotifyActivityChanged();
        }
    }

    private bool CanUndoLastRun() =>
        !IsRunning && Statistics.History.Any(h => h.CanUndo);

    private async Task UndoLastRunAsync()
    {
        var target = Statistics.History.FirstOrDefault(h => h.CanUndo);
        if (target != null) await UndoSpecificRunAsync(target);
    }

    private async Task UndoSpecificRunAsync(object? param)
    {
        if (IsRunning) return;
        if (param is not RunHistoryItem item || !item.CanUndo || item.Record.RunId == null) return;
        if (!Dialogs.Confirm(
            $"実行（{item.RunAt} / {item.Mode} / 操作 {item.Record.OperationCount:N0} 件）を元に戻しますか？\n\n・コピーおよび自動書き出ししたファイルは、内容が変わっていないものだけ削除されます\n・移動したファイルは元の場所へ戻されます",
            "元に戻す確認", warning: true))
            return;

        IsRunning = true;
        _cts = new CancellationTokenSource();
        ProgressMessage = "元に戻しています...";
        IsIndeterminate = true;
        TaskbarState = TaskbarItemProgressState.Indeterminate;
        NotifyActivityChanged();
        try
        {
            var res = await _undoService.UndoAsync(item.Record.RunId, item.Record.OutputDirectory, _cts.Token);
            AppendLogsSafe(res.Log);
            Statistics.LoadHistory(_history);
            Library.MarkDirty();
            TagManager.MarkDirty();
            Health.MarkDirty();
            StatusMessage = $"取り消し完了: 復元 {res.Restored:N0} / スキップ {res.Skipped:N0} / 失敗 {res.Failed:N0}";
            Dialogs.Info(StatusMessage, "元に戻しました");
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "取り消しを中断しました";
            Dialogs.Info("取り消し処理を中断しました。", "中断");
        }
        catch (FileReservationConflictException ex)
        {
            StatusMessage = "同じファイルを使う処理が実行中のため、取り消しを始めませんでした";
            Dialogs.Info(ex.Message, FileReservations.ConflictTitle);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"取り消し中にエラーが発生しました:\n{ex.Message}");
        }
        finally
        {
            IsRunning = false;
            IsIndeterminate = false;
            ProgressMessage = "待機中";
            TaskbarState = TaskbarItemProgressState.None;
            _cts?.Dispose();
            _cts = null;
            NotifyActivityChanged();
        }
    }

    private bool FilterLog(object obj)
    {
        if (obj is not LogEntry e) return false;
        if (e.Level < LogFilterLevel) return false;
        if (!string.IsNullOrWhiteSpace(LogSearch) && !e.Message.Contains(LogSearch.Trim(), StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    private bool FilterAsset(object obj) =>
        obj is TrackAssetViewModel vm && vm.Matches(AssetFilter, AssetSearch);

    private void ClearOrganizeFilter()
    {
        FilterStartYearText = string.Empty;
        FilterEndYearText   = string.Empty;
        QualityFilter       = AudioQualityFilter.All;
        MinRating           = 0;
    }

    private void OpenMappings()
    {
        try
        {
            var path = _mappings.Path ?? MappingConfig.DefaultPath;
            if (!File.Exists(path)) MappingConfig.CreateDefault().Save(path);
            Shell.OpenInNotepad(path);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"マッピング設定を開けませんでした:\n{ex.Message}");
        }
    }

    private void OpenPreferencesFile()
    {
        try
        {
            SavePreferences();
            Shell.OpenInNotepad(UserPreferences.DefaultPath);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"設定ファイルを開けませんでした:\n{ex.Message}");
        }
    }

    private void OpenLicenseFile(object? param)
    {
        if (param is not string name) return;
        var path = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(path)) Shell.OpenInNotepad(path);
        else Dialogs.Info($"ファイルが見つかりませんでした:\n{path}");
    }

    private void InsertVariable(object? param)
    {
        if (param is not TemplateVariable v) return;
        FolderTemplate = string.IsNullOrWhiteSpace(FolderTemplate)
            ? v.Token
            : FolderTemplate.TrimEnd('/') + "/" + v.Token;
    }

    private void SaveLog()
    {
        var path = Dialogs.SaveFile("ログを保存", "テキストファイル|*.txt", $"musicexplorer_log_{DateTime.Now:yyyyMMdd_HHmm}.txt");
        if (path == null) return;
        try
        {
            File.WriteAllLines(path, Logs.Select(l => l.ToString()));
            StatusMessage = $"ログを保存しました: {path}";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"ログを保存できませんでした:\n{ex.Message}");
        }
    }

    private void ExportCsv()
    {
        var path = Dialogs.SaveFile("ファイル一覧を CSV で保存", "CSV ファイル|*.csv", $"musicexplorer_files_{DateTime.Now:yyyyMMdd_HHmm}.csv");
        if (path == null) return;
        try
        {
            CsvExporter.Export(path, AssetsView.Cast<TrackAssetViewModel>().Select(v => v.Asset));
            StatusMessage = $"CSV を保存しました: {path}";
        }
        catch (Exception ex)
        {
            Dialogs.Error($"CSV を保存できませんでした:\n{ex.Message}");
        }
    }

    private void ClearHistory()
    {
        // 「元に戻す」に必要なジャーナルを消す操作なので、設定に関係なく必ず確認する
        if (!Dialogs.Confirm("これまでの実行履歴と操作ジャーナルをすべて削除しますか？\n（削除すると過去の実行を「元に戻す」ことはできなくなります）", "履歴の削除", warning: true))
            return;
        _history.ClearHistory();
        Statistics.LoadHistory(_history);
        CommandManager.InvalidateRequerySuggested();
        StatusMessage = "実行履歴を削除しました";
    }

    private void OpenAssetFile(object? param)
    {
        var path = param switch
        {
            TrackAssetViewModel vm => !string.IsNullOrEmpty(vm.OutputPath) && File.Exists(vm.OutputPath) ? vm.OutputPath : vm.SourcePath,
            DuplicateFileViewModel d => d.Path,
            _ => null,
        };
        if (path != null) Shell.OpenWithDefaultApp(path);
    }

    private void ShowAssetInExplorer(object? param)
    {
        var path = param switch
        {
            TrackAssetViewModel vm => vm.SourcePath,
            DuplicateFileViewModel d => d.Path,
            _ => null,
        };
        if (path != null) Shell.ShowInExplorer(path);
    }

    private void ShowAssetOutputInExplorer(object? param)
    {
        if (param is TrackAssetViewModel vm && !string.IsNullOrEmpty(vm.OutputPath))
            Shell.ShowInExplorer(vm.OutputPath);
    }

    private void KeepDuplicate(object? param)
    {
        if (param is DuplicateFileViewModel { CanSetKept: true } file)
        {
            file.Group.SetKept(file);
            foreach (var f in file.Group.Files)
                _preferredDuplicateKeepPaths.Remove(f.Path);
            _preferredDuplicateKeepPaths.Add(file.Path);

            var groupPaths = file.Group.Files.Select(f => f.Path).ToHashSet(PathUtil.Comparer);
            foreach (var vm in Assets)
            {
                if (groupPaths.Contains(vm.SourcePath))
                    vm.NotifyStatusChanged();
            }
            AssetsView.Refresh();
            OnPropertyChanged(nameof(DuplicateSummary));
            CommandManager.InvalidateRequerySuggested();
            StatusMessage = $"残すファイルを変更しました（次回の COPY / MOVE に反映されます）: {file.FileName}";
        }
    }

    private void RecycleDuplicate(object? param)
    {
        if (param is not DuplicateFileViewModel file || !file.CanRecycle) return;
        if (Preferences.ConfirmBeforeDestructiveOperation
            && !Dialogs.Confirm($"次の重複ファイルを Windows のごみ箱へ送りますか？\n\n{file.Path}", "ごみ箱へ移動"))
            return;
        using var reservation = FileReservations.TryReserve("重複のごみ箱移動", FileAccessKind.Relocate, [file.Path]);
        if (reservation == null) return;
        try
        {
            Shell.SendToRecycleBin(file.Path);
            file.IsRemoved = true;
            file.Group.NotifyChanged();
            OnPropertyChanged(nameof(DuplicateSummary));
            CommandManager.InvalidateRequerySuggested();
        }
        catch (Exception ex) { Dialogs.Error(ex.Message); }
    }

    private void RecycleAllDuplicates()
    {
        var targets = DuplicateGroups.SelectMany(g => g.Files).Where(f => f.CanRecycle).ToList();
        if (targets.Count == 0) return;
        if (Preferences.ConfirmBeforeDestructiveOperation
            && !Dialogs.Confirm($"余分な重複ファイル {targets.Count:N0} 件をすべて Windows のごみ箱へ送りますか？\n（ごみ箱から元に戻せます）", "重複をごみ箱へ", warning: true))
            return;
        using var reservation = FileReservations.TryReserve("重複のごみ箱移動", FileAccessKind.Relocate, targets.Select(t => t.Path));
        if (reservation == null) return;

        int ok = 0, ng = 0;
        foreach (var f in targets)
        {
            try
            {
                Shell.SendToRecycleBin(f.Path);
                f.IsRemoved = true;
                f.Group.NotifyChanged();
                ok++;
            }
            catch { ng++; }
        }
        OnPropertyChanged(nameof(DuplicateSummary));
        CommandManager.InvalidateRequerySuggested();
        StatusMessage = ng == 0 ? $"{ok:N0} 件をごみ箱へ移動しました" : $"{ok:N0} 件をごみ箱へ移動（失敗 {ng:N0} 件）";
    }

    public void SetDroppedFolder(string target, string path)
    {
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(dir)) return;
        switch (target)
        {
            case "Input":  InputDirectory = dir; break;
            case "Output": OutputDirectory = dir; break;
            case "Trash":  TrashDirectory = dir; break;
        }
    }

    private void ApplyPreferences(UserPreferences p)
    {
        _inputDirectory           = p.InputDirectory;
        _outputDirectory          = p.OutputDirectory;
        _trashDirectory           = p.TrashDirectory;
        _folderTemplate           = string.IsNullOrWhiteSpace(p.FolderTemplate) ? "{albumartist}/{year} - {album}/{disc_folder}" : p.FolderTemplate;
        _fileNameTemplate         = p.FileNameTemplate;
        _operationMode            = p.Mode;
        _maxParallelism           = Math.Clamp(p.MaxParallelism, 1, 16);
        _filterStartYearText      = p.FilterStartYear?.ToString() ?? string.Empty;
        _filterEndYearText        = p.FilterEndYear?.ToString() ?? string.Empty;
        _qualityFilter            = p.QualityFilter;
        _minRating                = p.MinRating;
        _includeLyricsSidecars    = p.IncludeLyricsSidecars;
        _exportEmbeddedLyrics     = p.ExportEmbeddedLyrics;
        _includeAlbumCompanions   = p.IncludeAlbumCompanions;
        _includeAllFolderImages   = p.IncludeAllFolderImages;
        _exportEmbeddedCoverArt   = p.ExportEmbeddedCoverArt;
        _standardizeCoverFileName = p.StandardizeCoverFileName;
        _coverArtBaseName         = string.IsNullOrWhiteSpace(p.CoverArtBaseName) ? "cover" : p.CoverArtBaseName;
        _verifyCopies             = p.VerifyCopies;
        _detectDuplicates         = p.DetectDuplicates;
        _useMetadataCache         = p.UseMetadataCache;
        _cleanEmptySourceFolders  = p.CleanEmptySourceFolders;
        _allowInPlaceMove         = p.AllowInPlaceMove;
        _fastDirectMove           = p.FastDirectMove;
        _useNoMetadataFolder      = p.UseNoMetadataFolder;
        _noMetadataFolderName     = string.IsNullOrWhiteSpace(p.NoMetadataFolderName) ? "_Untagged" : p.NoMetadataFolderName;
        _verboseLog               = p.VerboseLog;
    }

    public void SavePreferences()
    {
        var p = Preferences;
        p.InputDirectory           = InputDirectory;
        p.OutputDirectory          = OutputDirectory;
        p.TrashDirectory           = TrashDirectory;
        p.FolderTemplate           = FolderTemplate;
        p.FileNameTemplate         = FileNameTemplate;
        p.Mode                     = OperationMode;
        p.MaxParallelism           = MaxParallelism;
        p.FilterStartYear          = int.TryParse(FilterStartYearText.Trim(), out var ys) && ys is >= 1000 and <= 9999 ? ys : null;
        p.FilterEndYear            = int.TryParse(FilterEndYearText.Trim(), out var ye) && ye is >= 1000 and <= 9999 ? ye : null;
        p.QualityFilter            = QualityFilter;
        p.MinRating                = MinRating;
        p.IncludeLyricsSidecars    = IncludeLyricsSidecars;
        p.ExportEmbeddedLyrics     = ExportEmbeddedLyrics;
        p.IncludeAlbumCompanions   = IncludeAlbumCompanions;
        p.IncludeAllFolderImages   = IncludeAllFolderImages;
        p.ExportEmbeddedCoverArt   = ExportEmbeddedCoverArt;
        p.StandardizeCoverFileName = StandardizeCoverFileName;
        p.CoverArtBaseName         = CoverArtBaseName;
        p.VerifyCopies             = VerifyCopies;
        p.DetectDuplicates         = DetectDuplicates;
        p.UseMetadataCache         = UseMetadataCache;
        p.CleanEmptySourceFolders  = CleanEmptySourceFolders;
        p.AllowInPlaceMove         = AllowInPlaceMove;
        p.FastDirectMove           = FastDirectMove;
        p.UseNoMetadataFolder      = UseNoMetadataFolder;
        p.NoMetadataFolderName     = NoMetadataFolderName;
        p.VerboseLog               = VerboseLog;
        p.Save();
    }
}
