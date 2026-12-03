using System.Net.Http.Headers;
using System.Text.Json;
using MusicExplorer.Domain.Entities;

namespace MusicExplorer.Infrastructure;

/// <summary>
/// VocaDB 公式 REST API クライアント（無料・キー不要）。
/// ボカロP提供のアニソン・ゲーソン・音ゲー・同人・歌い手系アルバムの作曲・編曲・作詞クレジット取得に強い。
/// </summary>
public sealed class VocaDbClient : IMusicMetadataClient
{
    private const string BaseUrl = "https://vocadb.net/api/";
    private const string UserAgent = "MusicExplorer/1.0 ( https://github.com/sui-sfc/MusicExplorer )";
    private readonly HttpClient _http;

    public VocaDbClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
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
        var query = !string.IsNullOrWhiteSpace(catalogNumber) ? catalogNumber!.Trim()
                  : !string.IsNullOrWhiteSpace(album) ? album!.Trim()
                  : artist?.Trim();
        if (string.IsNullOrWhiteSpace(query)) return [];

        var url = $"{BaseUrl}albums?query={Uri.EscapeDataString(query)}&maxResults=10&lang=Japanese&fields=MainPicture&nameMatchMode=Auto";
        using var resp = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return [];
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"VocaDB API エラー (HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase})");
        var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseSearchResponse(json);
    }

    public async Task<OnlineReleaseCandidate?> FetchReleaseDetailAsync(
        string externalId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(externalId)) return null;
        var url = $"{BaseUrl}albums/{Uri.EscapeDataString(externalId.Trim())}?fields=Artists,Tracks,MainPicture&songFields=Artists&lang=Japanese";
        using var resp = await _http.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException($"VocaDB API エラー (HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase})");
        var json = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        return ParseDetailResponse(json);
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

    internal static IReadOnlyList<OnlineReleaseCandidate> ParseSearchResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<OnlineReleaseCandidate>();
        foreach (var item in items.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idEl)) continue;
            var id = idEl.ToString();
            var title = GetStr(item, "name") ?? GetStr(item, "defaultName");
            if (string.IsNullOrWhiteSpace(title)) continue;

            int? year = null;
            if (item.TryGetProperty("releaseDate", out var rd) && rd.ValueKind == JsonValueKind.Object
                && rd.TryGetProperty("year", out var yr) && yr.ValueKind == JsonValueKind.Number)
                year = yr.GetInt32();

            string? cover = null;
            if (item.TryGetProperty("mainPicture", out var mp) && mp.ValueKind == JsonValueKind.Object)
                cover = GetStr(mp, "urlOriginal") ?? GetStr(mp, "urlThumb");

            list.Add(new OnlineReleaseCandidate
            {
                Source        = CreditLookupSource.VocaDb,
                ExternalId    = id,
                Title         = title!,
                AlbumArtist   = GetStr(item, "artistString"),
                Year          = year,
                CatalogNumber = GetStr(item, "catalogNumber"),
                Country       = "JP",
                CoverArtUrl   = cover,
                MatchScore    = 80,
            });
        }
        return list;
    }

    internal static OnlineReleaseCandidate? ParseDetailResponse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (!root.TryGetProperty("id", out var idEl)) return null;
        var title = GetStr(root, "name") ?? GetStr(root, "defaultName");
        if (string.IsNullOrWhiteSpace(title)) return null;

        int? year = null;
        if (root.TryGetProperty("releaseDate", out var rd) && rd.ValueKind == JsonValueKind.Object
            && rd.TryGetProperty("year", out var yr) && yr.ValueKind == JsonValueKind.Number)
            year = yr.GetInt32();

        string? cover = null;
        if (root.TryGetProperty("mainPicture", out var mp) && mp.ValueKind == JsonValueKind.Object)
            cover = GetStr(mp, "urlOriginal") ?? GetStr(mp, "urlThumb");

        string? label = null;
        if (root.TryGetProperty("artists", out var albArtists) && albArtists.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in albArtists.EnumerateArray())
            {
                var cats = GetStr(a, "categories") ?? string.Empty;
                if (cats.Contains("Label", StringComparison.OrdinalIgnoreCase))
                {
                    label = GetStr(a, "name");
                    break;
                }
            }
        }

        var tracks = new List<OnlineTrackCredit>();
        if (root.TryGetProperty("tracks", out var trArr) && trArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var tr in trArr.EnumerateArray())
            {
                int disc = tr.TryGetProperty("discNumber", out var dn) && dn.ValueKind == JsonValueKind.Number ? dn.GetInt32() : 1;
                int num = tr.TryGetProperty("trackNumber", out var tn) && tn.ValueKind == JsonValueKind.Number ? tn.GetInt32() : tracks.Count + 1;
                var trTitle = GetStr(tr, "name");

                var composers = new List<string>();
                var arrangers = new List<string>();
                var lyricists = new List<string>();
                string? artistStr = null;
                double? duration = null;

                if (tr.TryGetProperty("song", out var song) && song.ValueKind == JsonValueKind.Object)
                {
                    trTitle ??= GetStr(song, "name");
                    artistStr = GetStr(song, "artistString");
                    if (song.TryGetProperty("lengthSeconds", out var ls) && ls.ValueKind == JsonValueKind.Number && ls.GetDouble() > 0)
                        duration = ls.GetDouble();

                    if (song.TryGetProperty("artists", out var sArtists) && sArtists.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var sa in sArtists.EnumerateArray())
                        {
                            var name = GetStr(sa, "name");
                            if (string.IsNullOrWhiteSpace(name)) continue;
                            var effRoles = GetStr(sa, "effectiveRoles") ?? GetStr(sa, "roles") ?? string.Empty;
                            var cats = GetStr(sa, "categories") ?? string.Empty;

                            if (effRoles.Contains("Composer", StringComparison.OrdinalIgnoreCase)
                                || (effRoles.Equals("Default", StringComparison.OrdinalIgnoreCase) && cats.Contains("Producer", StringComparison.OrdinalIgnoreCase)))
                                composers.Add(name!);
                            if (effRoles.Contains("Arranger", StringComparison.OrdinalIgnoreCase))
                                arrangers.Add(name!);
                            if (effRoles.Contains("Lyricist", StringComparison.OrdinalIgnoreCase))
                                lyricists.Add(name!);
                        }
                    }
                }

                tracks.Add(new OnlineTrackCredit
                {
                    DiscNumber      = disc,
                    TrackNumber     = num,
                    Title           = trTitle,
                    Artist          = artistStr,
                    Composer        = JoinDistinct(composers),
                    Arranger        = JoinDistinct(arrangers),
                    Lyricist        = JoinDistinct(lyricists),
                    DurationSeconds = duration,
                });
            }
        }

        return new OnlineReleaseCandidate
        {
            Source        = CreditLookupSource.VocaDb,
            ExternalId    = idEl.ToString(),
            Title         = title!,
            AlbumArtist   = GetStr(root, "artistString"),
            Year          = year,
            Label         = label,
            CatalogNumber = GetStr(root, "catalogNumber"),
            Country       = "JP",
            TrackCount    = tracks.Count,
            CoverArtUrl   = cover,
            Tracks        = tracks,
        };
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
}
