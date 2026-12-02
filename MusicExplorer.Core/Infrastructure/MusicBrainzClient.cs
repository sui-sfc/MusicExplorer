using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;
using MusicExplorer.Domain.Entities;

namespace MusicExplorer.Infrastructure;

public interface IMusicMetadataClient
{
    Task<IReadOnlyList<OnlineReleaseCandidate>> SearchReleasesAsync(
        string? album,
        string? artist,
        string? catalogNumber = null,
        int? trackCount = null,
        CancellationToken cancellationToken = default);

    Task<OnlineReleaseCandidate?> FetchReleaseDetailAsync(
        string externalId,
        CancellationToken cancellationToken = default);

    Task<byte[]?> DownloadCoverArtAsync(string? coverArtUrl, CancellationToken cancellationToken = default);
}

/// <summary>
/// MusicBrainz API v2 クライアント（無料・API キー不要）。
/// 1 リクエストの inc=recordings+artist-credits+labels+recording-level-rels+work-rels+work-level-rels+artist-rels+aliases で
/// 作曲家・編曲家・作詞家・指揮者・レーベル・品番・日本語表記をまとめて取得する。
/// </summary>
public sealed class MusicBrainzClient : IMusicMetadataClient
{
    private const string BaseUrl = "https://musicbrainz.org/ws/2/";
    private const string UserAgent = "MusicExplorer/1.0 ( https://github.com/sui-sfc/MusicExplorer )";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _rateLock = new(1, 1);
    private DateTime _lastRequestUtc = DateTime.MinValue;

    public MusicBrainzClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        if (!_http.DefaultRequestHeaders.Accept.Any(a => a.MediaType == "application/json"))
            _http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
    }

    public async Task<IReadOnlyList<OnlineReleaseCandidate>> SearchReleasesAsync(
        string? album,
        string? artist,
        string? catalogNumber = null,
        int? trackCount = null,
        CancellationToken cancellationToken = default)
    {
        var queryParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(catalogNumber))
            queryParts.Add($"catno:\"{EscapeLucene(catalogNumber.Trim())}\"");
        if (!string.IsNullOrWhiteSpace(album))
            queryParts.Add($"release:\"{EscapeLucene(album.Trim())}\"");
        if (!string.IsNullOrWhiteSpace(artist) && !IsGenericVarious(artist))
            queryParts.Add($"artist:\"{EscapeLucene(artist.Trim())}\"");

        if (queryParts.Count == 0) return [];

        var url = $"{BaseUrl}release/?query={Uri.EscapeDataString(string.Join(" AND ", queryParts))}&limit=12&fmt=json";
        var json = await GetStringRateLimitedAsync(url, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return [];

        var candidates = ParseSearchResponse(json, trackCount);

        // AND 検索で 0 件だった場合、アルバム名のみの緩い検索へフォールバック（アニソンで Artist がキャラ名の場合に有効）
        if (candidates.Count == 0 && !string.IsNullOrWhiteSpace(album) && queryParts.Count > 1)
        {
            var fallbackUrl = $"{BaseUrl}release/?query={Uri.EscapeDataString($"release:\"{EscapeLucene(album.Trim())}\"")}&limit=12&fmt=json";
            var fallbackJson = await GetStringRateLimitedAsync(fallbackUrl, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(fallbackJson))
                candidates = ParseSearchResponse(fallbackJson, trackCount);
        }

        return candidates;
    }

    public async Task<OnlineReleaseCandidate?> FetchReleaseDetailAsync(
        string releaseMbid,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(releaseMbid)) return null;
        var inc = "recordings+artist-credits+labels+release-groups+recording-level-rels+work-rels+work-level-rels+artist-rels+aliases";
        var url = $"{BaseUrl}release/{Uri.EscapeDataString(releaseMbid.Trim())}?inc={inc}&fmt=json";
        var json = await GetStringRateLimitedAsync(url, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(json)) return null;

        return ParseReleaseDetailResponse(json);
    }

    public async Task<byte[]?> DownloadCoverArtAsync(string? coverArtUrl, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(coverArtUrl)) return null;
        try
        {
            using var resp = await _http.GetAsync(coverArtUrl, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var bytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            return bytes.Length > 0 ? bytes : null;
        }
        catch
        {
            return null;
        }
    }

    internal static IReadOnlyList<OnlineReleaseCandidate> ParseSearchResponse(string json, int? expectedTrackCount = null)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("releases", out var releases) || releases.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<OnlineReleaseCandidate>();
        foreach (var rel in releases.EnumerateArray())
        {
            var id = GetStr(rel, "id");
            var title = GetStr(rel, "title");
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) continue;

            var score = rel.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number ? sc.GetDouble() : 0;
            var country = GetStr(rel, "country");
            var date = GetStr(rel, "date");
            var year = ParseYear(date);
            var albumArtist = ParseArtistCredit(rel);
            var (label, catno) = ParseLabelInfo(rel);
            var count = rel.TryGetProperty("track-count", out var tc) && tc.ValueKind == JsonValueKind.Number ? tc.GetInt32() : 0;

            // 日本盤・トラック数一致を優先してスコア補正
            double adjusted = score;
            if (string.Equals(country, "JP", StringComparison.OrdinalIgnoreCase)) adjusted += 15;
            if (expectedTrackCount is > 0 && count == expectedTrackCount.Value) adjusted += 20;
            if (!string.IsNullOrWhiteSpace(catno)) adjusted += 5;

            list.Add(new OnlineReleaseCandidate
            {
                Source        = CreditLookupSource.MusicBrainz,
                ExternalId    = id!,
                Title         = title!,
                AlbumArtist   = albumArtist,
                Year          = year,
                Label         = label,
                CatalogNumber = catno,
                Country       = country,
                TrackCount    = count,
                MatchScore    = adjusted,
                CoverArtUrl   = $"https://coverartarchive.org/release/{id}/front-500",
            });
        }

        return list.OrderByDescending(c => c.MatchScore).ToList();
    }

    internal static OnlineReleaseCandidate? ParseReleaseDetailResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var id = GetStr(root, "id");
        var title = GetStr(root, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title)) return null;

        var albumArtist = ParseArtistCredit(root);
        var (label, catno) = ParseLabelInfo(root);
        var year = ParseYear(GetStr(root, "date"));
        var country = GetStr(root, "country");

        // リリース全体に紐づくクレジット（アルバム単位の作曲/編曲など）
        var relComposers = new List<string>();
        var relArrangers = new List<string>();
        var relLyricists = new List<string>();
        var relConductors = new List<string>();
        CollectArtistRelations(root, relComposers, relArrangers, relLyricists, relConductors);

        var tracks = new List<OnlineTrackCredit>();
        if (root.TryGetProperty("media", out var media) && media.ValueKind == JsonValueKind.Array)
        {
            int discIdx = 0;
            foreach (var medium in media.EnumerateArray())
            {
                discIdx++;
                int discNo = medium.TryGetProperty("position", out var pos) && pos.ValueKind == JsonValueKind.Number
                    ? pos.GetInt32()
                    : discIdx;

                if (!medium.TryGetProperty("tracks", out var mbTracks) || mbTracks.ValueKind != JsonValueKind.Array)
                    continue;

                int trackIdx = 0;
                foreach (var tr in mbTracks.EnumerateArray())
                {
                    trackIdx++;
                    int trackNo = tr.TryGetProperty("position", out var tp) && tp.ValueKind == JsonValueKind.Number
                        ? tp.GetInt32()
                        : trackIdx;
                    var trTitle = GetStr(tr, "title");
                    var trArtist = ParseArtistCredit(tr);
                    double? durationSec = tr.TryGetProperty("length", out var len) && len.ValueKind == JsonValueKind.Number
                        ? len.GetDouble() / 1000.0
                        : null;

                    var composers = new List<string>();
                    var arrangers = new List<string>();
                    var lyricists = new List<string>();
                    var conductors = new List<string>();

                    if (tr.TryGetProperty("recording", out var rec) && rec.ValueKind == JsonValueKind.Object)
                    {
                        trTitle ??= GetStr(rec, "title");
                        trArtist ??= ParseArtistCredit(rec);
                        if (durationSec == null && rec.TryGetProperty("length", out var rlen) && rlen.ValueKind == JsonValueKind.Number)
                            durationSec = rlen.GetDouble() / 1000.0;

                        // Recording レベルのリレーション（主に arranger / orchestrator / conductor 等）
                        CollectArtistRelations(rec, composers, arrangers, lyricists, conductors);

                        // Recording → Work レベルのリレーション（主に composer / lyricist / arranger）
                        if (rec.TryGetProperty("relations", out var recRels) && recRels.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var r in recRels.EnumerateArray())
                            {
                                if (r.TryGetProperty("work", out var work) && work.ValueKind == JsonValueKind.Object)
                                    CollectArtistRelations(work, composers, arrangers, lyricists, conductors);
                            }
                        }
                    }

                    // トラック個別に無ければリリース全体クレジットをフォールバック
                    if (composers.Count == 0) composers.AddRange(relComposers);
                    if (arrangers.Count == 0) arrangers.AddRange(relArrangers);
                    if (lyricists.Count == 0) lyricists.AddRange(relLyricists);
                    if (conductors.Count == 0) conductors.AddRange(relConductors);

                    tracks.Add(new OnlineTrackCredit
                    {
                        DiscNumber      = discNo,
                        TrackNumber     = trackNo,
                        Title           = trTitle,
                        Artist          = trArtist,
                        Composer        = JoinDistinct(composers),
                        Arranger        = JoinDistinct(arrangers),
                        Lyricist        = JoinDistinct(lyricists),
                        Conductor       = JoinDistinct(conductors),
                        DurationSeconds = durationSec,
                    });
                }
            }
        }

        return new OnlineReleaseCandidate
        {
            Source        = CreditLookupSource.MusicBrainz,
            ExternalId    = id!,
            Title         = title!,
            AlbumArtist   = albumArtist,
            Year          = year,
            Label         = label,
            CatalogNumber = catno,
            Country       = country,
            TrackCount    = tracks.Count,
            CoverArtUrl   = $"https://coverartarchive.org/release/{id}/front-500",
            Tracks        = tracks,
        };
    }

    private static void CollectArtistRelations(
        JsonElement entity,
        List<string> composers,
        List<string> arrangers,
        List<string> lyricists,
        List<string> conductors)
    {
        if (!entity.TryGetProperty("relations", out var rels) || rels.ValueKind != JsonValueKind.Array)
            return;

        foreach (var rel in rels.EnumerateArray())
        {
            var type = GetStr(rel, "type");
            if (string.IsNullOrWhiteSpace(type)) continue;
            if (!rel.TryGetProperty("artist", out var artistObj) || artistObj.ValueKind != JsonValueKind.Object)
                continue;

            var name = ResolvePreferredJapaneseName(artistObj, GetStr(rel, "target-credit"));
            if (string.IsNullOrWhiteSpace(name)) continue;

            var t = type.ToLowerInvariant();
            if (t is "composer" or "writer")
                composers.Add(name!);
            if (t is "arranger" or "instrument arranger" or "vocal arranger" or "orchestrator")
                arrangers.Add(name!);
            if (t is "lyricist" or "librettist")
                lyricists.Add(name!);
            if (t is "conductor")
                conductors.Add(name!);
        }
    }

    /// <summary>
    /// 日本語表記（日本語の target-credit / 日本語名 / locale=="ja" の primary alias）を優先して取得する。
    /// </summary>
    internal static string? ResolvePreferredJapaneseName(JsonElement artistObj, string? creditedAs = null)
    {
        if (!string.IsNullOrWhiteSpace(creditedAs) && ContainsJapanese(creditedAs))
            return creditedAs.Trim();

        var primaryName = GetStr(artistObj, "name");
        if (!string.IsNullOrWhiteSpace(primaryName) && ContainsJapanese(primaryName))
            return primaryName.Trim();

        if (artistObj.TryGetProperty("aliases", out var aliases) && aliases.ValueKind == JsonValueKind.Array)
        {
            string? jaAny = null;
            foreach (var alias in aliases.EnumerateArray())
            {
                var locale = GetStr(alias, "locale");
                var aliasName = GetStr(alias, "name");
                if (string.IsNullOrWhiteSpace(aliasName)) continue;
                bool isPrimary = alias.TryGetProperty("primary", out var pr) && pr.ValueKind == JsonValueKind.True;
                if (string.Equals(locale, "ja", StringComparison.OrdinalIgnoreCase))
                {
                    if (isPrimary) return aliasName.Trim();
                    jaAny ??= aliasName.Trim();
                }
            }
            if (jaAny != null) return jaAny;
        }

        return !string.IsNullOrWhiteSpace(creditedAs) ? creditedAs.Trim() : primaryName?.Trim();
    }

    private static string? ParseArtistCredit(JsonElement obj)
    {
        if (!obj.TryGetProperty("artist-credit", out var credits) || credits.ValueKind != JsonValueKind.Array)
            return null;

        var parts = new List<string>();
        foreach (var item in credits.EnumerateArray())
        {
            var creditName = GetStr(item, "name");
            string? resolved = creditName;
            if (item.TryGetProperty("artist", out var artistObj) && artistObj.ValueKind == JsonValueKind.Object)
                resolved = ResolvePreferredJapaneseName(artistObj, creditName);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                var join = GetStr(item, "joinphrase") ?? string.Empty;
                parts.Add(resolved + join);
            }
        }
        var combined = string.Concat(parts).Trim();
        return combined.Length > 0 ? combined : null;
    }

    private static (string? Label, string? CatalogNumber) ParseLabelInfo(JsonElement obj)
    {
        if (!obj.TryGetProperty("label-info", out var infos) || infos.ValueKind != JsonValueKind.Array)
            return (null, null);

        string? label = null;
        string? catno = null;
        foreach (var info in infos.EnumerateArray())
        {
            catno ??= GetStr(info, "catalog-number");
            if (label == null && info.TryGetProperty("label", out var lObj) && lObj.ValueKind == JsonValueKind.Object)
                label = GetStr(lObj, "name");
        }
        return (label, catno);
    }

    private async Task<string?> GetStringRateLimitedAsync(string url, CancellationToken ct)
    {
        await _rateLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // MusicBrainz の礼儀ルール（1 req / 秒）を厳守
            var elapsed = DateTime.UtcNow - _lastRequestUtc;
            if (elapsed < TimeSpan.FromMilliseconds(1100))
                await Task.Delay(TimeSpan.FromMilliseconds(1100) - elapsed, ct).ConfigureAwait(false);

            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            _lastRequestUtc = DateTime.UtcNow;
            if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            if (!resp.IsSuccessStatusCode)
                throw new HttpRequestException($"MusicBrainz API エラー (HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase})");
            return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            _rateLock.Release();
        }
    }

    internal static bool ContainsJapanese(string? s)
    {
        if (string.IsNullOrEmpty(s)) return false;
        foreach (var c in s)
        {
            if (c is (>= '\u3040' and <= '\u30FF') or (>= '\u4E00' and <= '\u9FFF'))
                return true;
        }
        return false;
    }

    private static bool IsGenericVarious(string s) =>
        s.Trim().ToLowerInvariant() is "various artists" or "various" or "va" or "v.a." or "unknown" or "オムニバス";

    private static int? ParseYear(string? date)
    {
        if (string.IsNullOrWhiteSpace(date) || date.Length < 4) return null;
        return int.TryParse(date[..4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var y) && y is >= 1900 and <= 2100
            ? y
            : null;
    }

    private static string? GetStr(JsonElement el, string prop) =>
        el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String
            ? (string.IsNullOrWhiteSpace(v.GetString()) ? null : v.GetString()!.Trim())
            : null;

    private static string? JoinDistinct(List<string> items)
    {
        var distinct = items.Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return distinct.Count > 0 ? string.Join(" / ", distinct) : null;
    }

    private static string EscapeLucene(string s) =>
        s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
