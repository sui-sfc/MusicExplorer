using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Application;

/// <summary>スキャン結果の統計</summary>
public sealed class ScanStatistics
{
    public int TotalFiles  { get; init; }
    public long TotalBytes { get; init; }
    public double TotalDurationSeconds { get; init; }
    public int AlbumCount  { get; init; }

    public int DsdCount      { get; init; }
    public int HiResCount    { get; init; }
    public int LosslessCount { get; init; }
    public int LossyCount    { get; init; }

    public int WithCoreTags   { get; init; }
    public int WithAnyArt     { get; init; }
    public int WithExternalArt { get; init; }
    public int WithAnyLyrics  { get; init; }
    public int WithExternalLyrics { get; init; }
    public int WithReplayGain { get; init; }
    public int WithCueOrLog   { get; init; }

    /// <summary>絞り込みで除外された件数</summary>
    public int Filtered { get; init; }

    public int? EarliestYear { get; init; }
    public int? LatestYear   { get; init; }

    public IReadOnlyList<(string Label, int Count)> ArtistBreakdown    { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> GenreBreakdown     { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> FormatBreakdown    { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> QualityBreakdown   { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> SpecBreakdown      { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> DecadeBreakdown    { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> LabelBreakdown     { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> ComposerBreakdown  { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> ArrangerBreakdown  { get; init; } = [];
    public IReadOnlyList<(string Label, int Count)> CompanionBreakdown { get; init; } = [];

    public static ScanStatistics Build(IReadOnlyCollection<TrackAsset> assets, int filteredOut, int topN = 15)
    {
        static List<(string, int)> Top(IEnumerable<string> keys, int n) => keys
            .GroupBy(k => k, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .Take(n)
            .Select(g => (g.First(), g.Count()))
            .ToList();

        var years = assets
            .Select(a => a.Metadata?.EffectiveYear)
            .Where(y => y is >= 1900 and <= 2100)
            .Select(y => y!.Value)
            .ToList();

        var albums = assets
            .Where(a => !string.IsNullOrWhiteSpace(a.Metadata?.Album))
            .Select(a => $"{a.NormalizedAlbumArtist ?? a.NormalizedArtist ?? "Unknown"}|{a.Metadata!.Album}")
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        int dsd      = assets.Count(a => a.QualityTier == AudioQualityTier.Dsd);
        int hiRes    = assets.Count(a => a.QualityTier == AudioQualityTier.HiRes);
        int lossless = assets.Count(a => a.QualityTier == AudioQualityTier.Lossless);
        int lossy    = assets.Count(a => a.QualityTier == AudioQualityTier.Lossy);

        int withAnyArt      = assets.Count(a => a.HasAnyArtwork);
        int withExtArt      = assets.Count(a => a.HasExternalArtwork);
        int withAnyLyrics   = assets.Count(a => a.HasAnyLyrics);
        int withExtLyrics   = assets.Count(a => a.HasExternalLyrics);
        int withReplayGain  = assets.Count(a => !string.IsNullOrWhiteSpace(a.Metadata?.ReplayGainTrackGain)
                                             || !string.IsNullOrWhiteSpace(a.Metadata?.ReplayGainAlbumGain));
        int withCueOrLog    = assets.Count(a => a.HasCueSheet || a.HasRipLog);

        var qualityChart = new List<(string, int)>();
        if (dsd > 0)      qualityChart.Add(("DSD", dsd));
        if (hiRes > 0)    qualityChart.Add(("ハイレゾ (24bit / 88.2kHz+)", hiRes));
        if (lossless > 0) qualityChart.Add(("ロスレス (CD音質)", lossless));
        if (lossy > 0)    qualityChart.Add(("ロッシー (MP3/AAC等)", lossy));

        var companionChart = new List<(string, int)>
        {
            ("ジャケットあり（埋込/外部）", withAnyArt),
            ("外部ジャケットあり", withExtArt),
            ("歌詞あり（埋込/外部）", withAnyLyrics),
            ("歌詞ファイルあり (.lrc/.txt)", withExtLyrics),
            ("ReplayGain あり", withReplayGain),
            ("CUE / リッピングログあり", withCueOrLog),
        };

        return new ScanStatistics
        {
            TotalFiles           = assets.Count,
            TotalBytes           = assets.Sum(a => a.FileSize),
            TotalDurationSeconds = assets.Sum(a => a.Metadata?.DurationSeconds ?? 0),
            AlbumCount           = albums,
            DsdCount             = dsd,
            HiResCount           = hiRes,
            LosslessCount        = lossless,
            LossyCount           = lossy,
            WithCoreTags         = assets.Count(a => a.HasCoreTags),
            WithAnyArt           = withAnyArt,
            WithExternalArt      = withExtArt,
            WithAnyLyrics        = withAnyLyrics,
            WithExternalLyrics   = withExtLyrics,
            WithReplayGain       = withReplayGain,
            WithCueOrLog         = withCueOrLog,
            Filtered             = filteredOut,
            EarliestYear         = years.Count > 0 ? years.Min() : null,
            LatestYear           = years.Count > 0 ? years.Max() : null,

            ArtistBreakdown = Top(assets
                .Select(a => a.NormalizedAlbumArtist ?? a.NormalizedArtist)
                .Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown")!, topN),
            GenreBreakdown = Top(assets
                .Select(a => a.NormalizedGenre)
                .Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown")!, topN),
            FormatBreakdown = Top(assets.Select(a => a.FormatLabel), topN),
            QualityBreakdown = qualityChart,
            SpecBreakdown = Top(assets
                .Select(a => a.SpecDisplay)
                .Where(v => v != "Unknown"), topN),
            DecadeBreakdown = years
                .GroupBy(y => $"{(y / 10) * 10}s")
                .OrderBy(g => g.Key)
                .Select(g => (g.Key, g.Count()))
                .ToList(),
            LabelBreakdown = Top(assets
                .Select(a => a.NormalizedLabel)
                .Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown")!, topN),
            ComposerBreakdown = Top(assets
                .Select(a => a.Metadata?.Composer)
                .Where(v => !string.IsNullOrWhiteSpace(v))!, topN),
            ArrangerBreakdown = Top(assets
                .Select(a => a.Metadata?.Arranger)
                .Where(v => !string.IsNullOrWhiteSpace(v))!, topN),
            CompanionBreakdown = companionChart.Where(x => x.Item2 > 0).ToList(),
        };
    }
}
