using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace MusicExplorer.Infrastructure;

public sealed record LrclibResult(
    string? SyncedLyrics,
    string? PlainLyrics,
    bool IsInstrumental,
    string? MatchedTrackName,
    string? MatchedArtistName)
{
    public bool HasLyrics => !string.IsNullOrWhiteSpace(SyncedLyrics) || !string.IsNullOrWhiteSpace(PlainLyrics);
}

public interface ILyricsFetcher
{
    Task<LrclibResult?> FetchAsync(
        string title,
        string? artist,
        string? album,
        double durationSeconds,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// LRCLIB 公式 API クライアント（無料・API キー不要・同期歌詞 .lrc / 非同期歌詞対応）。
/// アニソン特有の「キャラ名 (CV.声優名)」や「(TV Size)」等を自動クレンジングして検索ヒット率を高める。
/// </summary>
public sealed partial class LrclibClient : ILyricsFetcher
{
    private const string BaseUrl = "https://lrclib.net/api/";
    private const string UserAgent = "MusicExplorer/1.0 ( https://github.com/sui-sfc/MusicExplorer )";
    private readonly HttpClient _http;

    [GeneratedRegex(@"\s*[\(（]\s*(?:CV|cv|ＣＶ)[\.\:：\s]*([^\)）]+)[\)）]", RegexOptions.IgnoreCase)]
    private static partial Regex CvBracketRegex();

    [GeneratedRegex(@"\s*[\(\[（【](?:TV\s*Size|TV\s*Edit|Short\s*Ver\.?|Full\s*Ver\.?|Game\s*Size|Anime\s*Ver\.?|Off\s*Vocal|Instrumental)[^\]\)）】]*[\)\]）】]", RegexOptions.IgnoreCase)]
    private static partial Regex VersionSuffixRegex();

    public LrclibClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        if (!_http.DefaultRequestHeaders.Accept.Any(a => a.MediaType == "application/json"))
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<LrclibResult?> FetchAsync(
        string title,
        string? artist,
        string? album,
        double durationSeconds,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(title)) return null;

        // 1. まずは /api/get で厳密一致を試す
        if (!string.IsNullOrWhiteSpace(artist))
        {
            var exact = await TryGetExactAsync(title, artist!, album, durationSeconds, cancellationToken).ConfigureAwait(false);
            if (exact?.HasLyrics == true) return exact;
        }

        // 2. アニソン特有の CV 括弧や (TV Size) 等を落とした候補で /api/search
        var cleanTitle = CleanTitleForSearch(title);
        var artistCandidates = BuildArtistCandidates(artist);

        foreach (var candArtist in artistCandidates)
        {
            var found = await TrySearchAsync(cleanTitle, candArtist, durationSeconds, cancellationToken).ConfigureAwait(false);
            if (found?.HasLyrics == true) return found;
        }

        // 3. 最後は曲名のみで検索し、曲長が近い候補だけ採用
        return await TrySearchAsync(cleanTitle, null, durationSeconds, cancellationToken).ConfigureAwait(false);
    }

    private async Task<LrclibResult?> TryGetExactAsync(
        string title, string artist, string? album, double durationSeconds, CancellationToken ct)
    {
        var q = $"track_name={Uri.EscapeDataString(title.Trim())}&artist_name={Uri.EscapeDataString(artist.Trim())}";
        if (!string.IsNullOrWhiteSpace(album))
            q += $"&album_name={Uri.EscapeDataString(album.Trim())}";
        if (durationSeconds > 1)
            q += $"&duration={((int)Math.Round(durationSeconds)).ToString(CultureInfo.InvariantCulture)}";

        using var resp = await _http.GetAsync($"{BaseUrl}get?{q}", ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseSingleItem(json);
    }

    private async Task<LrclibResult?> TrySearchAsync(
        string title, string? artist, double durationSeconds, CancellationToken ct)
    {
        var q = $"track_name={Uri.EscapeDataString(title.Trim())}";
        if (!string.IsNullOrWhiteSpace(artist))
            q += $"&artist_name={Uri.EscapeDataString(artist.Trim())}";

        using var resp = await _http.GetAsync($"{BaseUrl}search?{q}", ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var json = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return ParseSearchBestMatch(json, title, durationSeconds);
    }

    internal static LrclibResult? ParseSingleItem(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return ExtractItem(doc.RootElement);
    }

    internal static LrclibResult? ParseSearchBestMatch(string json, string expectedTitle, double expectedDurationSeconds)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;

        LrclibResult? best = null;
        double bestScore = double.MinValue;

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            var item = ExtractItem(el);
            if (item == null || !item.HasLyrics) continue;

            double score = 0;
            if (!string.IsNullOrWhiteSpace(item.SyncedLyrics)) score += 30;
            if (string.Equals(item.MatchedTrackName, expectedTitle, StringComparison.OrdinalIgnoreCase)) score += 40;
            else if (item.MatchedTrackName?.Contains(expectedTitle, StringComparison.OrdinalIgnoreCase) == true) score += 15;

            if (expectedDurationSeconds > 1 && el.TryGetProperty("duration", out var dEl) && dEl.ValueKind == JsonValueKind.Number)
            {
                var diff = Math.Abs(dEl.GetDouble() - expectedDurationSeconds);
                if (diff <= 3) score += 35;
                else if (diff <= 8) score += 20;
                else if (diff <= 15) score += 5;
                else score -= 40; // 曲長が大きくズレる別人・別バージョン（TVサイズ vs フル等）は除外寄り
            }

            if (score > bestScore && score >= 10)
            {
                bestScore = score;
                best = item;
            }
        }
        return best;
    }

    private static LrclibResult? ExtractItem(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;
        var synced = GetStr(el, "syncedLyrics");
        var plain  = GetStr(el, "plainLyrics");
        bool inst  = el.TryGetProperty("instrumental", out var i) && i.ValueKind == JsonValueKind.True;
        return new LrclibResult(synced, plain, inst, GetStr(el, "trackName"), GetStr(el, "artistName"));
    }

    internal static string CleanTitleForSearch(string title) =>
        VersionSuffixRegex().Replace(title, "").Trim();

    internal static IReadOnlyList<string> BuildArtistCandidates(string? artist)
    {
        var list = new List<string>();
        if (string.IsNullOrWhiteSpace(artist)) return list;

        var raw = artist.Trim();
        list.Add(raw);

        // 例: "雪ノ下雪乃 (CV.早見沙織)" → 声優名 "早見沙織" と キャラ名 "雪ノ下雪乃" の両方でも試す
        var m = CvBracketRegex().Match(raw);
        if (m.Success)
        {
            var va = m.Groups[1].Value.Trim();
            var chara = CvBracketRegex().Replace(raw, "").Trim();
            if (!string.IsNullOrWhiteSpace(va)) list.Add(va);
            if (!string.IsNullOrWhiteSpace(chara)) list.Add(chara);
        }

        // 日本語姓名のスペース除去版も試す
        var noSpace = raw.Replace(" ", "").Replace("　", "");
        if (noSpace != raw) list.Add(noSpace);

        return list.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim())
            : null;
}
