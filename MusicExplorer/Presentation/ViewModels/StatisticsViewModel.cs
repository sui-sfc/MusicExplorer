using System.Collections.ObjectModel;
using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.Converters;

namespace MusicExplorer.Presentation.ViewModels;

public sealed record RunHistoryItem(RunHistoryRecord Record)
{
    public string RunAt => Record.RunAt.ToString("MM/dd HH:mm");
    public string Mode => Record.Mode;
    public int TotalFiles => Record.TotalFiles;
    public int Processed => Record.Processed;
    public int Skipped => Record.Skipped;
    public int Duplicates => Record.Duplicates;
    public int Errors => Record.Errors;
    public string Elapsed => OrganizeUseCase.FormatElapsed(TimeSpan.FromSeconds(Record.ElapsedSeconds));
    public string Input => Record.InputDirectory;

    public string State =>
        Record.UndoneAt != null ? $"取消済み ({Record.UndoneAt:MM/dd HH:mm})"
        : Record.Cancelled ? "中断"
        : "完了";

    public bool CanUndo =>
        !string.IsNullOrEmpty(Record.RunId)
        && Record.UndoneAt == null
        && Record.OperationCount > 0;
}

/// <summary>「統計」タブの ViewModel</summary>
public sealed class StatisticsViewModel : ViewModelBase
{
    private bool _hasData;
    private int _totalFiles, _hiResDsdCount, _losslessCount, _lossyCount, _albumCount;
    private string _totalSize = "0 B";
    private string _totalDuration = "0分";

    private IReadOnlyList<BarItem> _artistChart = [];
    private IReadOnlyList<BarItem> _genreChart = [];
    private IReadOnlyList<BarItem> _formatChart = [];
    private IReadOnlyList<BarItem> _qualityChart = [];
    private IReadOnlyList<BarItem> _specChart = [];
    private IReadOnlyList<BarItem> _decadeChart = [];
    private IReadOnlyList<BarItem> _labelChart = [];
    private IReadOnlyList<BarItem> _composerChart = [];
    private IReadOnlyList<BarItem> _arrangerChart = [];
    private IReadOnlyList<BarItem> _companionChart = [];
    private IReadOnlyList<BarItem> _artistTotalsChart = [];

    public ObservableCollection<RunHistoryItem> History { get; } = [];

    public bool HasData { get => _hasData; private set => SetField(ref _hasData, value); }
    public int TotalFiles { get => _totalFiles; private set => SetField(ref _totalFiles, value); }
    public string TotalSize { get => _totalSize; private set => SetField(ref _totalSize, value); }
    public int HiResDsdCount { get => _hiResDsdCount; private set => SetField(ref _hiResDsdCount, value); }
    public int LosslessCount { get => _losslessCount; private set => SetField(ref _losslessCount, value); }
    public int LossyCount { get => _lossyCount; private set => SetField(ref _lossyCount, value); }
    public int AlbumCount { get => _albumCount; private set => SetField(ref _albumCount, value); }
    public string TotalDuration { get => _totalDuration; private set => SetField(ref _totalDuration, value); }

    public IReadOnlyList<BarItem> ArtistChart       { get => _artistChart;       private set => SetField(ref _artistChart, value); }
    public IReadOnlyList<BarItem> GenreChart        { get => _genreChart;        private set => SetField(ref _genreChart, value); }
    public IReadOnlyList<BarItem> FormatChart       { get => _formatChart;       private set => SetField(ref _formatChart, value); }
    public IReadOnlyList<BarItem> QualityChart      { get => _qualityChart;      private set => SetField(ref _qualityChart, value); }
    public IReadOnlyList<BarItem> SpecChart         { get => _specChart;         private set => SetField(ref _specChart, value); }
    public IReadOnlyList<BarItem> DecadeChart       { get => _decadeChart;       private set => SetField(ref _decadeChart, value); }
    public IReadOnlyList<BarItem> LabelChart        { get => _labelChart;        private set => SetField(ref _labelChart, value); }
    public IReadOnlyList<BarItem> ComposerChart     { get => _composerChart;     private set => SetField(ref _composerChart, value); }
    public IReadOnlyList<BarItem> ArrangerChart     { get => _arrangerChart;     private set => SetField(ref _arrangerChart, value); }
    public IReadOnlyList<BarItem> CompanionChart    { get => _companionChart;    private set => SetField(ref _companionChart, value); }
    public IReadOnlyList<BarItem> ArtistTotalsChart { get => _artistTotalsChart; private set => SetField(ref _artistTotalsChart, value); }

    public bool HasGenres => GenreChart.Count > 0;
    public bool HasLabels => LabelChart.Count > 0;
    public bool HasComposers => ComposerChart.Count > 0;
    public bool HasArrangers => ArrangerChart.Count > 0;
    public bool HasDecades => DecadeChart.Count > 0;
    public bool HasSpecs => SpecChart.Count > 0;
    public bool HasArtistTotals => ArtistTotalsChart.Count > 0;

    public void Update(ScanStatistics stats)
    {
        HasData       = stats.TotalFiles > 0;
        TotalFiles    = stats.TotalFiles;
        TotalSize     = FileSizeConverter.Format(stats.TotalBytes);
        HiResDsdCount = stats.DsdCount + stats.HiResCount;
        LosslessCount = stats.LosslessCount;
        LossyCount    = stats.LossyCount;
        AlbumCount    = stats.AlbumCount;
        TotalDuration = AudioFormats.FormatTotalDuration(stats.TotalDurationSeconds);

        int total = stats.TotalFiles;
        ArtistChart    = BarItem.Build(stats.ArtistBreakdown,    "#2563EB", total, unit: "曲");
        GenreChart     = BarItem.Build(stats.GenreBreakdown,     "#0891B2", total, unit: "曲");
        FormatChart    = BarItem.Build(stats.FormatBreakdown,    "#16A34A", total, unit: "曲");
        QualityChart   = BarItem.Build(stats.QualityBreakdown,   "#7C3AED", total, unit: "曲");
        SpecChart      = BarItem.Build(stats.SpecBreakdown,      "#D97706", total, unit: "曲");
        DecadeChart    = BarItem.Build(stats.DecadeBreakdown,    "#0F766E", total, unit: "曲");
        LabelChart     = BarItem.Build(stats.LabelBreakdown,     "#4F46E5", total, unit: "曲");
        ComposerChart  = BarItem.Build(stats.ComposerBreakdown,  "#DB2777", total, unit: "曲");
        ArrangerChart  = BarItem.Build(stats.ArrangerBreakdown,  "#0D9488", total, unit: "曲");
        CompanionChart = BarItem.Build(stats.CompanionBreakdown, "#EA580C", total, unit: "曲");

        OnPropertiesChanged(nameof(HasGenres), nameof(HasLabels), nameof(HasComposers), nameof(HasArrangers), nameof(HasDecades), nameof(HasSpecs));
    }

    public void LoadHistory(StatsHistoryRepository repo)
    {
        History.Clear();
        foreach (var r in repo.LoadHistory())
            History.Add(new RunHistoryItem(r));

        ArtistTotalsChart = BarItem.Build(repo.LoadArtistTotals(), "#2563EB", unit: "曲");
        OnPropertyChanged(nameof(HasArtistTotals));
    }
}
