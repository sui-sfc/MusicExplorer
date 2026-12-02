using System.Globalization;
using System.Text.RegularExpressions;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Services;

namespace MusicExplorer.Infrastructure;

/// <summary>テンプレートを展開して出力先パスを生成する</summary>
public sealed partial class PathResolver : IPathResolver
{
    private readonly INormalizer _normalizer;

    private static readonly HashSet<string> KnownTokens =
        TemplateVariables.All.Select(v => v.Token).ToHashSet(StringComparer.Ordinal);

    [GeneratedRegex(@"\{[^{}]*\}")]
    private static partial Regex TokenRegex();

    public PathResolver(INormalizer normalizer) => _normalizer = normalizer;

    public IReadOnlyList<string> FindUnknownVariables(string template) =>
        TokenRegex().Matches(template ?? string.Empty)
            .Select(m => m.Value)
            .Where(t => !KnownTokens.Contains(t))
            .Distinct()
            .ToList();

    public string Resolve(TrackAsset asset, PathOptions options)
    {
        var values = BuildValues(asset);
        var fileName = BuildFileName(asset, options.FileNameTemplate, values);

        if (!asset.HasAlbumTags && !string.IsNullOrWhiteSpace(options.NoMetadataFolderName))
        {
            var folder = Normalizer.SanitizeLiteralSegment(options.NoMetadataFolderName);
            return Path.Combine(options.OutputRoot, folder, fileName);
        }

        var segments = ExpandSegments(options.FolderTemplate, values);
        if (segments.Count == 0)
            return Path.Combine(options.OutputRoot, fileName);

        return Path.Combine([options.OutputRoot, .. segments, fileName]);
    }

    private Dictionary<string, string> BuildValues(TrackAsset asset)
    {
        var m = asset.Metadata;
        var tier = asset.QualityTier;
        string S(string? v, string fallback = "Unknown") =>
            string.IsNullOrWhiteSpace(v) ? fallback : _normalizer.SanitizeForPath(v);

        var albumArtist = !string.IsNullOrWhiteSpace(asset.NormalizedAlbumArtist) && asset.NormalizedAlbumArtist != "Unknown"
            ? asset.NormalizedAlbumArtist
            : !string.IsNullOrWhiteSpace(asset.NormalizedArtist) ? asset.NormalizedArtist : "Unknown";
        var artist = !string.IsNullOrWhiteSpace(asset.NormalizedArtist) ? asset.NormalizedArtist : albumArtist;
        var genre  = !string.IsNullOrWhiteSpace(asset.NormalizedGenre)  ? asset.NormalizedGenre  : "Unknown";
        var label  = !string.IsNullOrWhiteSpace(asset.NormalizedLabel)  ? asset.NormalizedLabel  : "Unknown";

        int? year = m?.EffectiveYear;
        int? origYear = m?.OriginalYear is > 0 ? m.OriginalYear : year;
        string yearStr = year is > 0 ? year.Value.ToString("D4", CultureInfo.InvariantCulture) : "0000";
        string origYearStr = origYear is > 0 ? origYear.Value.ToString("D4", CultureInfo.InvariantCulture) : "0000";
        string decadeStr = year is > 0 ? $"{(year.Value / 10) * 10}s" : "Unknown";

        int disc = m?.DiscNumber is > 0 ? m.DiscNumber.Value : 1;
        string discFolder = m?.IsMultiDisc == true ? $"Disc {disc}" : string.Empty;
        string trackStr = m?.TrackNumber is > 0
            ? m.TrackNumber.Value.ToString("D2", CultureInfo.InvariantCulture)
            : "00";

        var title = !string.IsNullOrWhiteSpace(m?.Title)
            ? m.Title
            : Path.GetFileNameWithoutExtension(asset.SourcePath);

        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["{albumartist}"] = S(albumArtist),
            ["{artist}"]      = S(artist),
            ["{album}"]       = S(m?.Album),
            ["{title}"]       = S(title),
            ["{year}"]        = yearStr,
            ["{origyear}"]    = origYearStr,
            ["{decade}"]      = decadeStr,
            ["{genre}"]       = S(genre),
            ["{composer}"]    = S(m?.Composer),
            ["{arranger}"]    = S(m?.Arranger),
            ["{lyricist}"]    = S(m?.Lyricist),
            ["{conductor}"]   = S(m?.Conductor),
            ["{label}"]       = S(label),
            ["{catalog}"]     = S(m?.CatalogNumber),
            ["{series}"]      = S(m?.Grouping),
            ["{grouping}"]    = S(m?.Grouping),
            ["{disc}"]        = disc.ToString(CultureInfo.InvariantCulture),
            ["{disc0}"]       = disc.ToString("D2", CultureInfo.InvariantCulture),
            ["{disc_folder}"] = discFolder,
            ["{track}"]       = trackStr,
            ["{format}"]      = S(asset.FormatLabel),
            ["{quality}"]     = AudioFormats.QualityLabel(tier),
            ["{samplerate}"]  = AudioFormats.FormatSampleRate(m?.SampleRate),
            ["{bitdepth}"]    = AudioFormats.FormatBitDepth(m?.BitDepth, tier),
            ["{spec}"]        = AudioFormats.FormatSpec(tier, m?.BitDepth, m?.SampleRate, m?.Bitrate),
            ["{channels}"]    = AudioFormats.FormatChannels(m?.Channels),
            ["{rating}"]      = Math.Clamp(m?.Rating ?? 0, 0, 5).ToString(CultureInfo.InvariantCulture),
            ["{initial}"]     = ExtractInitial(albumArtist),
            ["{ext}"]         = asset.Extension.TrimStart('.'),
            ["{name}"]        = Path.GetFileNameWithoutExtension(asset.SourcePath),
        };
    }

    internal static string ExtractInitial(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name == "Unknown") return "#";
        var s = name.Trim();
        // 先頭の "The " / "A " / "An " を除いた頭文字を使う（例: "The Beatles" → "B"）
        foreach (var article in new[] { "The ", "A ", "An " })
        {
            if (s.Length > article.Length && s.StartsWith(article, StringComparison.OrdinalIgnoreCase))
            {
                s = s[article.Length..].TrimStart();
                break;
            }
        }
        if (s.Length == 0) return "#";
        char c = s[0];
        if (c is >= 'a' and <= 'z') return char.ToUpperInvariant(c).ToString();
        if (c is >= 'A' and <= 'Z') return c.ToString();
        if (char.IsDigit(c)) return "0-9";
        if (c is >= 'ぁ' and <= 'ん' or >= 'ァ' and <= 'ヶ') return KanaRow(c);
        if (c >= 0x4E00 && c <= 0x9FFF) return "漢字";
        return "#";
    }

    private static string KanaRow(char c)
    {
        // カタカナをひらがなへ寄せて行判定
        if (c is >= 'ァ' and <= 'ヶ') c = (char)(c - 0x60);
        return c switch
        {
            <= 'お' => "あ",
            <= 'ご' => "か",
            <= 'ぞ' => "さ",
            <= 'ど' => "た",
            <= 'の' => "な",
            <= 'ぽ' => "は",
            <= 'も' => "ま",
            <= 'よ' => "や",
            <= 'ろ' => "ら",
            _       => "わ",
        };
    }

    private static string Expand(string text, Dictionary<string, string> values) =>
        TokenRegex().Replace(text, m => values.TryGetValue(m.Value, out var v) ? v : m.Value);

    private static List<string> ExpandSegments(string template, Dictionary<string, string> values)
    {
        var result = new List<string>();
        foreach (var rawSeg in (template ?? string.Empty).Split(new[] { '/', '\\' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var expanded = Expand(rawSeg, values).Trim();
            // {disc_folder} のように単一ディスクで空になるセグメントは丸ごと省略する
            if (string.IsNullOrWhiteSpace(expanded)) continue;
            result.Add(Normalizer.SanitizeLiteralSegment(expanded));
        }
        return result;
    }

    private static string BuildFileName(TrackAsset asset, string? template, Dictionary<string, string> values)
    {
        if (string.IsNullOrWhiteSpace(template)) return asset.FileName;
        var stem = Normalizer.SanitizeLiteralSegment(Expand(template.Replace('/', '_').Replace('\\', '_'), values));
        return stem + Path.GetExtension(asset.SourcePath);
    }
}
