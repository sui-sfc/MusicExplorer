using System.Text.RegularExpressions;
using MusicExplorer.Domain.Services;

namespace MusicExplorer.Infrastructure;

/// <summary>アーティスト・ジャンル・レーベル名の表記ゆれを正規化し、安全なパス名に変換する</summary>
public sealed partial class Normalizer : INormalizer
{
    private readonly MappingConfigProvider _mappings;

    private static readonly Dictionary<string, string> BuiltinGenreMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["JPOP"]        = "J-Pop",
        ["J-POP"]       = "J-Pop",
        ["J Pop"]       = "J-Pop",
        ["KPOP"]        = "K-Pop",
        ["K-POP"]       = "K-Pop",
        ["R&B/Soul"]    = "R&B",
        ["Hip Hop"]     = "Hip-Hop",
        ["HipHop"]      = "Hip-Hop",
        ["Soundtrack"]  = "Soundtrack",
        ["OST"]         = "Soundtrack",
        ["アニメ"]       = "Anime",
        ["クラシック"]   = "Classical",
        ["ジャズ"]       = "Jazz",
    };

    private static readonly KeyValuePair<string, string>[] BuiltinGenreByLength =
        BuiltinGenreMap.OrderByDescending(p => p.Key.Length).ToArray();

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private const int MaxSegmentLength = 120;

    [GeneratedRegex(@"[\\/:*?""<>|\x00-\x1F]+")]
    private static partial Regex InvalidCharsRegex();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex MultipleSpacesRegex();

    public Normalizer(MappingConfigProvider mappings) => _mappings = mappings;

    public Normalizer(MappingConfig? mappings = null)
        : this(MappingConfigProvider.Fixed(mappings ?? new MappingConfig())) { }

    public string NormalizeArtist(string? rawArtist)
    {
        if (string.IsNullOrWhiteSpace(rawArtist)) return "Unknown";
        var trimmed = rawArtist.Trim();
        var cfg = _mappings.Current;
        return Lookup(trimmed, cfg.Artist, cfg.GetArtistByLength(), null, null) ?? trimmed;
    }

    public string NormalizeGenre(string? rawGenre)
    {
        if (string.IsNullOrWhiteSpace(rawGenre)) return "Unknown";
        var trimmed = rawGenre.Trim();
        var cfg = _mappings.Current;
        return Lookup(trimmed, cfg.Genre, cfg.GetGenreByLength(), BuiltinGenreMap, BuiltinGenreByLength) ?? trimmed;
    }

    public string NormalizeLabel(string? rawLabel)
    {
        if (string.IsNullOrWhiteSpace(rawLabel)) return "Unknown";
        var trimmed = rawLabel.Trim();
        var cfg = _mappings.Current;
        return Lookup(trimmed, cfg.Label, cfg.GetLabelByLength(), null, null) ?? trimmed;
    }

    private static string? Lookup(
        string name,
        Dictionary<string, string> custom,
        KeyValuePair<string, string>[] customByLength,
        Dictionary<string, string>? builtin,
        KeyValuePair<string, string>[]? builtinByLength)
    {
        if (custom.Count > 0)
        {
            if (custom.TryGetValue(name, out var exact)) return exact.Trim();
            foreach (var (key, value) in customByLength)
                if (ContainsAtWordBoundary(name, key)) return value.Trim();
        }

        if (builtin != null && builtin.TryGetValue(name, out var bExact)) return bExact;
        if (builtinByLength != null)
        {
            foreach (var (key, value) in builtinByLength)
                if (ContainsAtWordBoundary(name, key)) return value;
        }
        return null;
    }

    /// <summary>
    /// 部分一致を判定する。キーの両端が ASCII 英数字のときは単語境界を要求し、
    /// "Post-Rock" が "OST" に誤一致するような誤爆を防ぐ。
    /// </summary>
    private static bool ContainsAtWordBoundary(string text, string key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > text.Length) return false;
        bool checkStart = IsAsciiAlphaNum(key[0]);
        bool checkEnd = IsAsciiAlphaNum(key[^1]);

        int index = 0;
        while ((index = text.IndexOf(key, index, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            bool startOk = !checkStart || index == 0 || !IsAsciiAlphaNum(text[index - 1]);
            int after = index + key.Length;
            bool endOk = !checkEnd || after >= text.Length || !IsAsciiAlphaNum(text[after]);
            if (startOk && endOk) return true;
            index++;
        }
        return false;
    }

    private static bool IsAsciiAlphaNum(char c) =>
        (c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9');

    /// <summary>
    /// 音楽フォルダ・ファイル名ではスペースを残す文化（"Miles Davis", "01 - So What"）が一般的なため、
    /// パス禁止文字だけを "_" に置換してスペースは自然な 1 個に整える。
    /// </summary>
    public string SanitizeForPath(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Unknown";
        var s = InvalidCharsRegex().Replace(value, "_");
        s = MultipleSpacesRegex().Replace(s, " ").Trim();
        return FinishSegment(s);
    }

    public static string SanitizeLiteralSegment(string value)
    {
        var s = InvalidCharsRegex().Replace(value, "_");
        s = MultipleSpacesRegex().Replace(s, " ").Trim();
        return FinishSegment(s);
    }

    private static string FinishSegment(string s)
    {
        // Windows では末尾のドット・空白は使えない
        s = s.TrimEnd('.', ' ');
        if (s.Length > MaxSegmentLength) s = s[..MaxSegmentLength].TrimEnd('.', ' ', '_');
        if (s.Length == 0 || s.All(c => c == '.')) return "Unknown";
        var stem = s.Split('.')[0];
        if (ReservedNames.Contains(stem)) s = "_" + s;
        return s;
    }
}
