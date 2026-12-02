using System.Text;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

/// <summary>音質違い重複の足切り方針</summary>
public enum QualityPrunePolicy
{
    /// <summary>ロッシー（MP3 / AAC / Ogg 等）のみ足切りし、CD（ロスレス）とハイレゾ / DSD は両方残す</summary>
    LossyOnlyKeepCdAndHiRes,
    /// <summary>指定ビットレート以下のロッシーのみ足切り（例: 256kbps 以下）</summary>
    LowBitrateLossyOnly,
    /// <summary>最上位音質 1 曲だけ残す（ハイレゾがあれば CD 音質も足切り対象にする）</summary>
    KeepHighestOnly,
}

public sealed class QualityDuplicateItem
{
    public LibraryTrack Track         { get; init; } = null!;
    public long QualityScore          { get; init; }
    public bool IsHighestQuality      { get; init; }
    public bool RecommendedPrune      { get; init; }
    public string ActionReason        { get; init; } = string.Empty;
}

public sealed class QualityDuplicateGroup
{
    public string GroupTitle          { get; init; } = string.Empty;
    public string Artist              { get; init; } = string.Empty;
    public IReadOnlyList<QualityDuplicateItem> Items { get; init; } = [];
    public int PruneCandidateCount => Items.Count(i => i.RecommendedPrune);
}

public sealed class AlbumIntegrityIssue
{
    public string AlbumDirectory      { get; init; } = string.Empty;
    public string AlbumName           { get; init; } = string.Empty;
    public int TrackCount             { get; init; }
    public IReadOnlyList<string> Problems { get; init; } = [];
    public bool HasMissingTracks      { get; init; }
    public bool HasArtworkProblem     { get; init; }
    public bool HasBrokenCue          { get; init; }
    public string ProblemSummary => string.Join(" ／ ", Problems);
}

public sealed class MojibakeCandidate
{
    public LibraryTrack Track         { get; init; } = null!;
    public TagPatch FixedPatch        { get; init; } = new();
    public string DiffSummary         { get; init; } = string.Empty;
}

public sealed class SeriesGroupingSuggestion
{
    public string AlbumDirectory      { get; init; } = string.Empty;
    public string AlbumName           { get; init; } = string.Empty;
    public int TrackCount             { get; init; }
    public string CurrentGrouping     { get; init; } = string.Empty;
    public string SuggestedSeries     { get; init; } = string.Empty;
    public IReadOnlyList<string> TrackPaths { get; init; } = [];
}

/// <summary>
/// オーディオマニア＆アニソン・ゲーソン向け「ライブラリ健康診断」サービス。
/// 1) 音質違いの同一曲（アップグレード重複）検出＋足切りライン判定
/// 2) アルバム完全性チェック（トラック欠番・低解像度/プログレッシブジャケ・CUE参照切れ）
/// 3) Shift-JIS / UTF-8 文字化けタグ検出＆修復候補生成
/// 4) 作品名 / シリーズ（Grouping）自動推測＆一括付与候補生成
/// </summary>
public sealed class LibraryHealthService
{
    private static readonly Lazy<Encoding> ShiftJisEncoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    });

    private static readonly Lazy<Encoding> Cp1252Encoding = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(1252);
    });

    /// <summary>
    /// 曲名＋アーティスト（＋曲長 ±6秒）が一致し、音質・形式が異なる同一曲グループを検出し、
    /// 指定した足切りポリシーに従って「残す / 足切り対象」を判定する。
    /// </summary>
    public IReadOnlyList<QualityDuplicateGroup> DetectQualityDuplicates(
        IReadOnlyList<LibraryTrack> tracks,
        QualityPrunePolicy policy = QualityPrunePolicy.LossyOnlyKeepCdAndHiRes,
        int maxPruneBitrateKbps = 256)
    {
        var existing = tracks.Where(t => t.Exists && !string.IsNullOrWhiteSpace(t.Title)).ToList();
        var buckets = new Dictionary<string, List<LibraryTrack>>(StringComparer.Ordinal);

        foreach (var t in existing)
        {
            var titleKey = TagCleanupService.NormalizeLooseKey(t.Title);
            if (titleKey.Length < 2) continue;

            // CV 括弧の揺れがあっても同一曲として拾う（Off Vocal とボーカル曲はタイトルキーが違うので自然に分離される）
            var (_, va) = TagCleanupService.ParseCharacterAndCv(t.Artist);
            var artistKey = TagCleanupService.NormalizeLooseKey(va ?? t.Artist);
            var key = $"{titleKey}|{artistKey}";
            if (!buckets.TryGetValue(key, out var list))
            {
                list = [];
                buckets[key] = list;
            }
            list.Add(t);
        }

        var groups = new List<QualityDuplicateGroup>();

        foreach (var (_, list) in buckets)
        {
            if (list.Count < 2) continue;

            // 曲長が ±6秒以内のサブクラスタに分ける（TV Size と Full Ver を誤って重複扱いしない！）
            var subClusters = SplitByDuration(list, toleranceSeconds: 6.0);
            foreach (var cluster in subClusters)
            {
                if (cluster.Count < 2) continue;

                // まったく同一バイナリ（同一 FullHash）だけのグループは完全一致重複タブの担当なのでスキップ
                var distinctFormatsOrQuality = cluster
                    .Select(t => (t.QualityTier, t.Format, t.Asset.Metadata?.SampleRate ?? 0, t.Asset.Metadata?.BitDepth ?? 0, t.Asset.Metadata?.Bitrate ?? 0))
                    .Distinct()
                    .Count();
                if (distinctFormatsOrQuality < 2) continue;

                var ranked = cluster
                    .Select(t => (Track: t, Score: ComputeQualityScore(t)))
                    .OrderByDescending(x => x.Score)
                    .ThenByDescending(x => x.Track.Asset.FileSize)
                    .ToList();

                var topScore = ranked[0].Score;
                var items = new List<QualityDuplicateItem>(ranked.Count);
                for (int i = 0; i < ranked.Count; i++)
                {
                    var (tr, score) = ranked[i];
                    bool isTop = i == 0;
                    var (prune, reason) = EvaluatePrunePolicy(tr, isTop, topScore, policy, maxPruneBitrateKbps);
                    items.Add(new QualityDuplicateItem
                    {
                        Track            = tr,
                        QualityScore     = score,
                        IsHighestQuality = isTop,
                        RecommendedPrune = prune,
                        ActionReason     = reason,
                    });
                }

                groups.Add(new QualityDuplicateGroup
                {
                    GroupTitle = ranked[0].Track.Title,
                    Artist     = ranked[0].Track.Artist,
                    Items      = items,
                });
            }
        }

        return groups
            .OrderByDescending(g => g.PruneCandidateCount)
            .ThenBy(g => g.Artist, StringComparer.OrdinalIgnoreCase)
            .ThenBy(g => g.GroupTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static (bool Prune, string Reason) EvaluatePrunePolicy(
        LibraryTrack tr,
        bool isTop,
        long topScore,
        QualityPrunePolicy policy,
        int maxPruneBitrateKbps)
    {
        if (isTop) return (false, "最高音質（残す）");

        var tier = tr.QualityTier;
        var bitrate = tr.Asset.Metadata?.Bitrate ?? 0;

        switch (policy)
        {
            case QualityPrunePolicy.LossyOnlyKeepCdAndHiRes:
                if (tier == AudioQualityTier.Lossy)
                    return (true, $"ロッシー足切り対象 ({tr.Format} {tr.Spec})");
                return (false, $"{AudioFormats.QualityDisplayName(tier)} のため保持");

            case QualityPrunePolicy.LowBitrateLossyOnly:
                if (tier == AudioQualityTier.Lossy && bitrate > 0 && bitrate <= maxPruneBitrateKbps)
                    return (true, $"{maxPruneBitrateKbps}kbps 以下のため足切り対象 ({bitrate}kbps)");
                if (tier == AudioQualityTier.Lossy)
                    return (false, $"高ビットレートロッシーのため保持 ({bitrate}kbps)");
                return (false, $"{AudioFormats.QualityDisplayName(tier)} のため保持");

            case QualityPrunePolicy.KeepHighestOnly:
                if (ComputeQualityScore(tr) < topScore)
                    return (true, $"下位音質のため足切り対象 ({tr.Format} {tr.Spec})");
                return (false, "同等音質のため保持");

            default:
                return (false, "保持");
        }
    }

    public static long ComputeQualityScore(LibraryTrack t)
    {
        var m = t.Asset.Metadata;
        long tierBase = t.QualityTier switch
        {
            AudioQualityTier.Dsd      => 4_000_000_000L,
            AudioQualityTier.HiRes    => 3_000_000_000L,
            AudioQualityTier.Lossless => 2_000_000_000L,
            _                         => 1_000_000_000L,
        };

        if (t.QualityTier == AudioQualityTier.Lossy)
            return tierBase + (m?.Bitrate ?? 0) * 1000L;

        long sr = m?.SampleRate ?? 44100;
        long bd = m?.BitDepth ?? 16;
        return tierBase + sr * bd;
    }

    private static List<List<LibraryTrack>> SplitByDuration(List<LibraryTrack> tracks, double toleranceSeconds)
    {
        var clusters = new List<List<LibraryTrack>>();
        foreach (var t in tracks.OrderBy(x => x.Asset.Metadata?.DurationSeconds ?? 0))
        {
            var dur = t.Asset.Metadata?.DurationSeconds ?? 0;
            var matched = clusters.FirstOrDefault(c =>
            {
                var rep = c[0].Asset.Metadata?.DurationSeconds ?? 0;
                return dur <= 0 || rep <= 0 || Math.Abs(dur - rep) <= toleranceSeconds;
            });
            if (matched != null) matched.Add(t);
            else clusters.Add([t]);
        }
        return clusters;
    }

    /// <summary>
    /// アルバムフォルダ単位で完全性（トラック欠番・低解像度/プログレッシブ/欠落ジャケ・CUE 参照切れ）を診断する。
    /// </summary>
    public IReadOnlyList<AlbumIntegrityIssue> AnalyzeAlbumIntegrity(
        IReadOnlyList<LibraryTrack> tracks,
        IMetadataExtractor metadataExtractor,
        int minCoverResolutionPx = 500)
    {
        var byDir = tracks
            .Where(t => t.Exists)
            .GroupBy(t => Path.GetDirectoryName(t.CurrentPath) ?? string.Empty, PathUtil.Comparer);

        var issues = new List<AlbumIntegrityIssue>();

        foreach (var g in byDir)
        {
            var dir = g.Key;
            var list = g.ToList();
            if (list.Count == 0) continue;

            var albumName = list.Select(t => t.Asset.Metadata?.Album).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
                            ?? Path.GetFileName(dir);
            var problems = new List<string>();
            bool missingTracks = false, artProblem = false, brokenCue = false;

            // 1. トラック番号欠番チェック（ディスク単位）
            var byDisc = list.GroupBy(t => t.Asset.Metadata?.DiscNumber ?? 1).OrderBy(d => d.Key);
            foreach (var disc in byDisc)
            {
                var nums = disc
                    .Select(t => t.Asset.Metadata?.TrackNumber ?? 0)
                    .Where(n => n > 0)
                    .Distinct()
                    .OrderBy(n => n)
                    .ToList();
                if (nums.Count == 0) continue;

                int expectedMax = Math.Max(nums[^1], disc.Max(t => t.Asset.Metadata?.TrackTotal ?? 0));
                if (expectedMax > 200) expectedMax = nums[^1];

                var numSet = nums.ToHashSet();
                var missing = new List<int>();
                for (int n = 1; n <= expectedMax; n++)
                {
                    if (!numSet.Contains(n)) missing.Add(n);
                }

                if (missing.Count > 0)
                {
                    missingTracks = true;
                    var preview = string.Join(", ", missing.Take(5).Select(n => $"#{n}"));
                    if (missing.Count > 5) preview += $" ほか{missing.Count - 5}曲";
                    problems.Add(byDisc.Count() > 1 ? $"Disc {disc.Key} トラック欠番: {preview}" : $"トラック欠番: {preview}");
                }
            }

            // 2. ジャケット有無・解像度・プログレッシブ JPEG チェック
            var extCover = list.Select(t => t.CoverImagePath).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));
            byte[]? artBytes = null;
            string artLabel = "ジャケット";
            if (extCover != null && File.Exists(extCover))
            {
                artLabel = Path.GetFileName(extCover);
                try
                {
                    // ヘッダ解析用に先頭 64KB だけ読む（超高速）
                    using var fs = new FileStream(extCover, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    var len = (int)Math.Min(fs.Length, 65536);
                    artBytes = new byte[len];
                    fs.ReadExactly(artBytes, 0, len);
                }
                catch { }
            }
            else if (list.Any(t => t.Asset.Metadata?.HasEmbeddedArt == true))
            {
                artLabel = "埋込ジャケット";
                var firstWithArt = list.First(t => t.Asset.Metadata?.HasEmbeddedArt == true);
                artBytes = metadataExtractor.TryExtractCoverArt(firstWithArt.CurrentPath)?.Data;
            }

            if (artBytes == null)
            {
                artProblem = true;
                problems.Add("ジャケットなし");
            }
            else
            {
                var dims = AudioFormats.ReadImageDimensions(artBytes);
                if (dims != null)
                {
                    var (w, h, isProg) = dims.Value;
                    if (Math.Min(w, h) < minCoverResolutionPx)
                    {
                        artProblem = true;
                        problems.Add($"低解像度 {artLabel} ({w}x{h}px)");
                    }
                    if (isProg)
                    {
                        artProblem = true;
                        problems.Add($"プログレッシブ JPEG ({artLabel} — 一部 DAP 非対応)");
                    }
                }
            }

            // 3. CUE シートの参照切れチェック
            if (Directory.Exists(dir))
            {
                try
                {
                    foreach (var cuePath in Directory.EnumerateFiles(dir, "*.cue"))
                    {
                        var missingRefs = CueSheetUpdater.FindMissingReferencedFiles(cuePath);
                        if (missingRefs.Count > 0)
                        {
                            brokenCue = true;
                            problems.Add($"CUE 参照切れ ({Path.GetFileName(cuePath)}: {string.Join(", ", missingRefs.Take(2))})");
                        }
                    }
                }
                catch { }
            }

            if (problems.Count > 0)
            {
                issues.Add(new AlbumIntegrityIssue
                {
                    AlbumDirectory    = dir,
                    AlbumName         = albumName ?? "(不明)",
                    TrackCount        = list.Count,
                    Problems          = problems,
                    HasMissingTracks  = missingTracks,
                    HasArtworkProblem = artProblem,
                    HasBrokenCue      = brokenCue,
                });
            }
        }

        return issues
            .OrderByDescending(i => i.HasMissingTracks)
            .ThenByDescending(i => i.HasBrokenCue)
            .ThenBy(i => i.AlbumName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Shift-JIS → Latin-1 / CP1252 誤読および UTF-8 誤読の文字化けタグを検出する</summary>
    public IReadOnlyList<MojibakeCandidate> DetectMojibake(IReadOnlyList<LibraryTrack> tracks)
    {
        var results = new List<MojibakeCandidate>();
        foreach (var t in tracks)
        {
            if (!t.Exists || t.Asset.Metadata == null) continue;
            var m = t.Asset.Metadata;

            var fixedTitle  = TryRepairMojibake(m.Title);
            var fixedArtist = TryRepairMojibake(m.Artist);
            var fixedAa     = TryRepairMojibake(m.AlbumArtist);
            var fixedAlbum  = TryRepairMojibake(m.Album);
            var fixedComp   = TryRepairMojibake(m.Composer);
            var fixedGenre  = TryRepairMojibake(m.Genre);

            var diffs = new List<string>();
            if (fixedTitle  != null) diffs.Add($"曲名: {m.Title} → {fixedTitle}");
            if (fixedArtist != null) diffs.Add($"アーティスト: {m.Artist} → {fixedArtist}");
            if (fixedAa     != null) diffs.Add($"AlbumArtist: {m.AlbumArtist} → {fixedAa}");
            if (fixedAlbum  != null) diffs.Add($"アルバム: {m.Album} → {fixedAlbum}");
            if (fixedComp   != null) diffs.Add($"作曲: {m.Composer} → {fixedComp}");
            if (fixedGenre  != null) diffs.Add($"ジャンル: {m.Genre} → {fixedGenre}");

            if (diffs.Count == 0) continue;

            results.Add(new MojibakeCandidate
            {
                Track = t,
                FixedPatch = new TagPatch
                {
                    Title       = fixedTitle,
                    Artist      = fixedArtist,
                    AlbumArtist = fixedAa,
                    Album       = fixedAlbum,
                    Composer    = fixedComp,
                    Genre       = fixedGenre,
                },
                DiffSummary = string.Join(" ／ ", diffs),
            });
        }
        return results;
    }

    /// <summary>単一文字列が Shift-JIS / UTF-8 誤読の文字化けであれば正しい日本語へ復元して返す（正常なら null）</summary>
    public static string? TryRepairMojibake(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        // 既にちゃんとした日本語文字を含み、文字化け特有の記号群が無ければ対象外
        if (MusicBrainzClient.ContainsJapanese(raw) && !HasMojibakeArtifacts(raw))
            return null;

        // Latin-1 / CP1252 の上位バイト帯（0x80〜0xFF 相当）を含まない純 ASCII は対象外
        if (raw.All(c => c < 0x80)) return null;

        // 1. UTF-8 を Latin-1 / CP1252 誤読したケース（例: "ã‚¢ãƒ‹ãƒ¡" → "アニメ"）
        var utf8Decoded = TryReDecode(raw, Cp1252Encoding.Value, Encoding.UTF8)
                       ?? TryReDecode(raw, Encoding.Latin1, Encoding.UTF8);
        if (IsHighConfidenceJapanese(utf8Decoded, raw))
            return utf8Decoded;

        // 2. Shift-JIS を CP1252 / Latin-1 誤読したケース（例: "ƒAƒjƒ " → "アニメ"）
        var sjisDecoded = TryReDecode(raw, Cp1252Encoding.Value, ShiftJisEncoding.Value)
                       ?? TryReDecode(raw, Encoding.Latin1, ShiftJisEncoding.Value);
        if (IsHighConfidenceJapanese(sjisDecoded, raw))
            return sjisDecoded;

        return null;
    }

    /// <summary>アルバムフォルダ単位で作品名・シリーズ (`Grouping`) の一括付与候補を生成する</summary>
    public IReadOnlyList<SeriesGroupingSuggestion> AnalyzeSeriesGrouping(
        IReadOnlyList<LibraryTrack> tracks,
        bool onlyMissing = true)
    {
        var byDir = tracks
            .Where(t => t.Exists)
            .GroupBy(t => Path.GetDirectoryName(t.CurrentPath) ?? string.Empty, PathUtil.Comparer);

        var list = new List<SeriesGroupingSuggestion>();
        foreach (var g in byDir)
        {
            var members = g.ToList();
            if (members.Count == 0) continue;

            var existingGroupings = members
                .Select(t => t.Asset.Metadata?.Grouping?.Trim())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (onlyMissing && existingGroupings.Count > 0) continue;

            var albumName = members.Select(t => t.Asset.Metadata?.Album).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a))
                            ?? Path.GetFileName(g.Key)
                            ?? "(不明)";
            var guessed = TagCleanupService.GuessWorkOrSeriesName(albumName) ?? albumName;

            list.Add(new SeriesGroupingSuggestion
            {
                AlbumDirectory  = g.Key,
                AlbumName       = albumName,
                TrackCount      = members.Count,
                CurrentGrouping = existingGroupings.Count > 0 ? string.Join(" / ", existingGroupings) : "(未設定)",
                SuggestedSeries = existingGroupings.FirstOrDefault() ?? guessed,
                TrackPaths      = members.Select(t => t.CurrentPath).ToList(),
            });
        }

        return list.OrderBy(x => x.AlbumName, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? TryReDecode(string raw, Encoding sourceByteEncoding, Encoding targetEncoding)
    {
        try
        {
            var enc = Encoding.GetEncoding(
                sourceByteEncoding.CodePage,
                EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback);
            var bytes = enc.GetBytes(raw);
            var dec = Encoding.GetEncoding(
                targetEncoding.CodePage,
                EncoderFallback.ExceptionFallback,
                DecoderFallback.ExceptionFallback);
            return dec.GetString(bytes).Trim();
        }
        catch
        {
            return null;
        }
    }

    private static bool HasMojibakeArtifacts(string s)
    {
        int suspect = 0;
        foreach (var c in s)
        {
            if (c is (>= '\u0080' and <= '\u00FF') or 'ƒ' or '‚' or '„' or '†' or '‡' or '‰' or 'Š' or '‹' or 'Œ' or 'Ž' or '‘' or '’' or '“' or '”' or '•' or '–' or '—' or '˜' or '™' or 'š' or '›' or 'œ' or 'ž' or 'Ÿ')
                suspect++;
        }
        return suspect >= 2;
    }

    private static bool IsHighConfidenceJapanese(string? decoded, string original)
    {
        if (string.IsNullOrWhiteSpace(decoded) || decoded == original) return false;
        if (decoded.Contains('\uFFFD')) return false;

        int jpChars = 0, controlOrBad = 0;
        foreach (var c in decoded)
        {
            if (c is (>= '\u3041' and <= '\u3096') or (>= '\u30A1' and <= '\u30FA') or (>= '\u4E00' and <= '\u9FFF') or 'ー' or '！' or '？')
                jpChars++;
            else if (char.IsControl(c) || (c >= '\u0080' && c <= '\u009F'))
                controlOrBad++;
        }
        return jpChars >= 2 && controlOrBad == 0;
    }
}
