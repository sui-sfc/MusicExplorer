using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Media;
using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.Converters;
using MusicExplorer.Presentation.Services;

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

    public LibraryTrack Track { get; }

    public LibraryItemViewModel(LibraryTrack track, Func<int> decodeWidth, Domain.Entities.DevicePresence? devicePresence = null)
    {
        Track = track;
        _decodeWidth = decodeWidth;
        _devicePresence = devicePresence ?? Domain.Entities.DevicePresence.Empty;
    }

    public Domain.Entities.DevicePresence DevicePresence => _devicePresence;
    public DeviceSyncStatus DeviceSyncStatus => _devicePresence.SyncStatus;
    public bool IsTransferredOnDevice => _devicePresence.IsTransferred;
    public bool IsDuplicatedOnDevice => _devicePresence.IsDuplicatedAcrossStorages;
    public string DeviceBadgeText => _devicePresence.BadgeText;

    public string Title => Track.Title;
    public string FileName => Track.FileName;
    public string CurrentPath => Track.CurrentPath;
    public bool Exists => Track.Exists;
    public AudioQualityTier QualityTier => Track.QualityTier;

    public string QualityBadge => Track.QualityTier switch
    {
        AudioQualityTier.Dsd      => Track.Spec,
        AudioQualityTier.HiRes    => $"HI-RES {Track.Format}",
        AudioQualityTier.Lossless => Track.Format,
        _                         => Track.Format,
    };

    public string Caption => $"{Track.AlbumArtist} — {Track.Album}";

    public string SubCaption
    {
        get
        {
            var badges = new List<string> { Track.Spec };
            if (Track.HasAnyLyrics) badges.Add("歌詞");
            if (Track.HasCueSheet) badges.Add("CUE");
            return string.Join(" · ", badges);
        }
    }

    public string Stars => Track.Rating > 0 ? new string('★', Track.Rating) : string.Empty;

    public string Tooltip =>
        $"{Track.Title}\n{Track.AlbumArtist} / {Track.Album}\n{Track.Format} {Track.Spec}"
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

/// <summary>「ライブラリ」タブの ViewModel</summary>
public sealed class LibraryViewModel : ViewModelBase
{
    private readonly LibraryService _service;
    private IReadOnlyList<LibraryTrack> _all = [];
    private List<LibraryItemViewModel> _filtered = [];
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
    private bool _onlyWithoutArtwork;
    private bool _hideOffVocal;
    private bool _includeDuplicates;
    private bool _includeMissing;
    private string _deviceFilter = "プレイヤー: すべて";
    private Domain.Entities.PlayerComparisonSummary? _deviceSummary;

    private LibraryItemViewModel? _selected;
    private ImageSource? _preview;
    private IReadOnlyList<KeyValuePair<string, string>> _selectedDetails = [];
    private string _selectedLyrics = string.Empty;
    private string _selectedLyricsSource = string.Empty;
    private string _status = "タブを開くと整理済みの楽曲を読み込みます";
    private CancellationTokenSource? _previewCts;

    public LibraryViewModel(LibraryService service)
    {
        _service = service;

        ReloadCommand       = new AsyncRelayCommand(ReloadAsync);
        ClearFiltersCommand = new RelayCommand(ClearFilters);
        ClearCacheCommand   = new RelayCommand(ClearCache);
        ExportCsvCommand    = new RelayCommand(ExportCsv, () => _filtered.Count > 0);
        SelectCommand       = new RelayCommand(p => { if (p is LibraryItemViewModel item) Selected = item; });
        OpenCommand         = new RelayCommand(OpenItem, CanOpenItem);
        ShowInExplorerCommand = new RelayCommand(ShowItemInExplorer, CanOpenItem);
        OpenLyricsCommand   = new RelayCommand(OpenLyrics, () => HasSelectedExternalLyrics);
        CopyPathCommand     = new RelayCommand(CopyItemPath, CanOpenItem);
    }

    public RangeObservableCollection<IReadOnlyList<LibraryItemViewModel>> Rows { get; } = [];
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
    public ICommand OpenCommand { get; }
    public ICommand ShowInExplorerCommand { get; }
    public ICommand OpenLyricsCommand { get; }
    public ICommand CopyPathCommand { get; }

    public FacetChoice<string?>? Artist { get => _artist; set { if (SetField(ref _artist, value)) ApplyFilters(); } }
    public FacetChoice<string?>? Album  { get => _album;  set { if (SetField(ref _album, value)) ApplyFilters(); } }
    public FacetChoice<string?>? Genre  { get => _genre;  set { if (SetField(ref _genre, value)) ApplyFilters(); } }
    public FacetChoice<string?>? Series { get => _series; set { if (SetField(ref _series, value)) ApplyFilters(); } }
    public FacetChoice<AudioQualityTier?>? Quality { get => _quality; set { if (SetField(ref _quality, value)) ApplyFilters(); } }
    public FacetChoice<string?>? Format { get => _format; set { if (SetField(ref _format, value)) ApplyFilters(); } }
    public FacetChoice<int>? Rating     { get => _rating; set { if (SetField(ref _rating, value)) ApplyFilters(); } }
    public LibrarySort Sort             { get => _sort;   set { if (SetField(ref _sort, value)) ApplyFilters(); } }
    public string DeviceFilter          { get => _deviceFilter; set { if (SetField(ref _deviceFilter, value)) ApplyFilters(); } }
    public string YearFromText          { get => _yearFromText; set { if (SetField(ref _yearFromText, value)) ApplyFilters(); } }
    public string YearToText            { get => _yearToText;   set { if (SetField(ref _yearToText, value)) ApplyFilters(); } }
    public string Search                { get => _search; set { if (SetField(ref _search, value)) ApplyFilters(); } }
    public bool OnlyWithLyrics          { get => _onlyWithLyrics; set { if (SetField(ref _onlyWithLyrics, value)) ApplyFilters(); } }
    public bool OnlyWithoutArtwork      { get => _onlyWithoutArtwork; set { if (SetField(ref _onlyWithoutArtwork, value)) ApplyFilters(); } }
    public bool HideOffVocal            { get => _hideOffVocal; set { if (SetField(ref _hideOffVocal, value)) ApplyFilters(); } }
    public bool IncludeDuplicates       { get => _includeDuplicates; set { if (SetField(ref _includeDuplicates, value)) ApplyFilters(); } }
    public bool IncludeMissing          { get => _includeMissing; set { if (SetField(ref _includeMissing, value)) ApplyFilters(); } }
    public bool HasDeviceComparison     => _deviceSummary != null;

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
    public bool HasSelection => _selected != null;
    public bool HasSelectedLyrics => !string.IsNullOrWhiteSpace(_selectedLyrics);
    public bool HasSelectedExternalLyrics => _selected?.Track.LyricsFilePath != null && File.Exists(_selected.Track.LyricsFilePath);
    public string Status { get => _status; private set => SetField(ref _status, value); }
    public ImageSource? Preview { get => _preview; private set => SetField(ref _preview, value); }
    public IReadOnlyList<KeyValuePair<string, string>> SelectedDetails { get => _selectedDetails; private set => SetField(ref _selectedDetails, value); }
    public string SelectedLyrics { get => _selectedLyrics; private set => SetField(ref _selectedLyrics, value); }
    public string SelectedLyricsSource { get => _selectedLyricsSource; private set => SetField(ref _selectedLyricsSource, value); }

    public LibraryItemViewModel? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(_selected, value)) return;
            if (_selected != null) _selected.IsSelected = false;
            _selected = value;
            if (_selected != null) _selected.IsSelected = true;
            OnPropertiesChanged(nameof(Selected), nameof(HasSelection), nameof(HasSelectedExternalLyrics));
            _ = LoadPreviewAndLyricsAsync(_selected);
            CommandManager.InvalidateRequerySuggested();
        }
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
            PopulateFacets();
            ApplyFilters();
        }
        finally
        {
            _isLoading = false;
        }
    }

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

            var visible = _all.Where(t => (_includeMissing || t.Exists) && (_includeDuplicates || t.Asset.Status != AssetStatus.Duplicate)).ToList();

            ResetChoices(Artists,    "すべてのアーティスト", LibraryService.Facet(visible, t => t.AlbumArtist), prevArtist, out _artist);
            ResetChoices(Albums,     "すべてのアルバム",     LibraryService.Facet(visible, t => t.Album),       prevAlbum,  out _album);
            ResetChoices(Genres,     "すべてのジャンル",     LibraryService.Facet(visible, t => t.Genre),       prevGenre,  out _genre);
            ResetChoices(SeriesList, "すべての作品・シリーズ", LibraryService.Facet(visible, t => string.IsNullOrWhiteSpace(t.Series) ? null : t.Series), prevSeries, out _series);
            ResetChoices(Formats,    "すべてのフォーマット", LibraryService.Facet(visible, t => t.Format),      prevFormat, out _format);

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

        int? yFrom = int.TryParse(_yearFromText.Trim(), out var yf) ? yf : null;
        int? yTo   = int.TryParse(_yearToText.Trim(), out var yt) ? yt : null;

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
            OnlyWithoutArtwork = _onlyWithoutArtwork,
            HideOffVocal       = _hideOffVocal,
            IncludeDuplicates  = _includeDuplicates,
            IncludeMissing     = _includeMissing,
            Sort               = _sort,
        };

        var matched = LibraryService.Filter(_all, criteria);
        var prevPath = _selected?.CurrentPath;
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
                "未転送のみ"                 => items.Where(i => !i.IsTransferredOnDevice),
                "複数ストレージ重複のみ"     => items.Where(i => i.IsDuplicatedOnDevice),
                _ => items,
            };
        }

        _filtered = items.ToList();
        RebuildRows();

        var totalBytes = _filtered.Sum(i => i.Track.Asset.FileSize);
        var totalSec = _filtered.Sum(i => i.Track.Asset.Metadata?.DurationSeconds ?? 0);
        int transferredShown = _deviceSummary != null ? _filtered.Count(i => i.IsTransferredOnDevice) : 0;
        var playerNote = _deviceSummary != null ? $" / 転送済み {transferredShown:N0} 曲" : "";

        Status = _all.Count == 0
            ? "まだ楽曲がありません。DRY_RUN または COPY / MOVE を実行するとここに表示されます。"
            : _filtered.Count == 0
                ? $"条件に一致する楽曲がありません（全 {_all.Count:N0} 曲）"
                : $"{_filtered.Count:N0} / {_all.Count:N0} 曲  （{FileSizeConverter.Format(totalBytes)} / 合計 {AudioFormats.FormatTotalDuration(totalSec)}{playerNote}）";

        Selected = prevPath != null ? _filtered.FirstOrDefault(x => string.Equals(x.CurrentPath, prevPath, StringComparison.OrdinalIgnoreCase)) : null;
        OnPropertyChanged(nameof(HasTracks));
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

    public IReadOnlyList<LibraryItemViewModel>? MoveSelection(int delta)
    {
        if (_filtered.Count == 0) return null;
        int idx = _selected != null ? _filtered.IndexOf(_selected) : -1;
        int next = idx < 0 ? 0 : Math.Clamp(idx + delta, 0, _filtered.Count - 1);
        Selected = _filtered[next];
        return RowContaining(next);
    }

    public IReadOnlyList<LibraryItemViewModel>? MoveSelectionRow(int rowDelta) =>
        MoveSelection(rowDelta * Math.Max(1, _columns));

    private IReadOnlyList<LibraryItemViewModel>? RowContaining(int index)
    {
        int row = index / Math.Max(1, _columns);
        return row >= 0 && row < Rows.Count ? Rows[row] : null;
    }

    private async Task LoadPreviewAndLyricsAsync(LibraryItemViewModel? item)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = null;

        if (item == null)
        {
            Preview = null;
            SelectedDetails = [];
            SelectedLyrics = string.Empty;
            SelectedLyricsSource = string.Empty;
            OnPropertyChanged(nameof(HasSelectedLyrics));
            return;
        }

        var t = item.Track;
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
            details.Add(new("プレイヤー転送", item.DevicePresence.DetailText));
        details.Add(new("場所", t.CurrentPath));

        SelectedDetails = details;
        Preview = item.Thumbnail;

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
            _artist  = Artists.FirstOrDefault();
            _album   = Albums.FirstOrDefault();
            _genre   = Genres.FirstOrDefault();
            _series  = SeriesList.FirstOrDefault();
            _quality = Qualities.FirstOrDefault();
            _format  = Formats.FirstOrDefault();
            _rating  = Ratings.FirstOrDefault();
            _deviceFilter = "プレイヤー: すべて";
            _yearFromText = string.Empty;
            _yearToText   = string.Empty;
            _search       = string.Empty;
            _onlyWithLyrics     = false;
            _onlyWithoutArtwork = false;
            _hideOffVocal       = false;
            _includeDuplicates  = false;
            _includeMissing     = false;
            OnPropertiesChanged(nameof(Artist), nameof(Album), nameof(Genre), nameof(Series), nameof(Quality), nameof(Format),
                nameof(Rating), nameof(DeviceFilter), nameof(YearFromText), nameof(YearToText), nameof(Search),
                nameof(OnlyWithLyrics), nameof(OnlyWithoutArtwork), nameof(HideOffVocal), nameof(IncludeDuplicates), nameof(IncludeMissing));
        }
        finally
        {
            _suppressApply = false;
        }
        ApplyFilters();
    }

    private void ClearCache()
    {
        var bytes = ArtworkLoader.DiskCacheBytes();
        if (!Dialogs.Confirm($"ジャケット画像のサムネイルキャッシュ（{FileSizeConverter.Format(bytes)}）を削除しますか？\n（楽曲やジャケット本体は消えません）", "キャッシュの削除"))
            return;
        ArtworkLoader.ClearDiskCache();
        Status = "サムネイルキャッシュを削除しました";
    }

    private void ExportCsv()
    {
        var path = Dialogs.SaveFile("ライブラリを CSV で保存", "CSV ファイル|*.csv", $"music_library_{DateTime.Now:yyyyMMdd_HHmm}.csv");
        if (path == null) return;
        CsvExporter.Export(path, _filtered.Select(x => x.Track.Asset));
        Status = $"CSV を保存しました: {path}";
    }

    private LibraryItemViewModel? ResolveItem(object? p) => p as LibraryItemViewModel ?? Selected;
    private bool CanOpenItem(object? p) => ResolveItem(p) is { Exists: true };
    private void OpenItem(object? p) { if (ResolveItem(p) is { Exists: true } item) Shell.OpenWithDefaultApp(item.CurrentPath); }
    private void ShowItemInExplorer(object? p) { if (ResolveItem(p) is { } item) Shell.ShowInExplorer(item.CurrentPath); }
    private void OpenLyrics() { if (_selected?.Track.LyricsFilePath is { } lp && File.Exists(lp)) Shell.OpenWithDefaultApp(lp); }
    private void CopyItemPath(object? p) { if (ResolveItem(p) is { } item) System.Windows.Clipboard.SetText(item.CurrentPath); }
}
