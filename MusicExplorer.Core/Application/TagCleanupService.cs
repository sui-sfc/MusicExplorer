using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

/// <summary>
/// アニソン・ゲーソン向けライブラリ整理サービス。
/// 1) 名字・名前のスペース有無や「キャラ名 (CV.声優名)」の表記揺れ自動検出＆統一提案
/// 2) AlbumArtist の分裂（アルバムが複数に分かれて表示される問題）や Various Artists 乱立の診断＆一括修正候補提案
/// </summary>
public sealed partial class TagCleanupService
{
    // 例: "雪ノ下雪乃 (CV.早見沙織)", "雪ノ下雪乃(CV: 早見 沙織)", "雪ノ下雪乃（CV：早見沙織）"
    [GeneratedRegex(@"^(?<chara>.+?)\s*[\(（\[]\s*(?:CV|C\.V|ＣＶ)[\.\:：\s]+(?<va>[^\)）\]]+?)\s*[\)）\]]$", RegexOptions.IgnoreCase)]
    private static partial Regex CharaCvRegex();

    // 括弧で括られた作品名（例: 「鬼滅の刃」オリジナルサウンドトラック / 『ぼっち・ざ・ろっく！』...）
    [GeneratedRegex(@"[「『](?<work>[^」』]{2,40})[」』]")]
    private static partial Regex QuotedWorkTitleRegex();

    // OST / キャラソン / テーマソング等のサフィックスを削って作品名を抽出
    [GeneratedRegex(@"\s*(?:オリジナル[・\s]*サウンドトラック|Original\s+Sound\s*track|OST|Soundtrack|キャラクターソング|キャラソン|テーマソング|Theme\s+Songs?|ボーカルコレクション|Vocal\s+Collection|コンプリートベスト|Complete\s+Best|Best\s+Album|Image\s+Album|Drama\s+CD|Single\s+Collection|Mini\s+Album).*$", RegexOptions.IgnoreCase)]
    private static partial Regex AlbumSuffixRegex();

    [GeneratedRegex(@"^(?:TV\s*アニメ|テレビアニメ|アニメ|劇場版|映画|ゲーム|OVA|Webアニメ)\s*", RegexOptions.IgnoreCase)]
    private static partial Regex MediaPrefixRegex();

    private static readonly HashSet<string> VariousMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "various artists", "various", "various artist", "va", "v.a.", "v.a", "v/a",
        "omnibus", "オムニバス", "コンピレーション", "compilation", "サウンドトラック", "soundtrack",
    };

    /// <summary>「キャラ名 (CV.声優名)」を分解する。該当しなければ (trimmed, null) を返す。</summary>
    public static (string CharacterOrRaw, string? VoiceActor) ParseCharacterAndCv(string raw)
    {
        var s = raw.Trim();
        var m = CharaCvRegex().Match(s);
        if (!m.Success) return (s, null);
        var chara = m.Groups["chara"].Value.Trim();
        var va = m.Groups["va"].Value.Trim();
        if (string.IsNullOrWhiteSpace(chara) || string.IsNullOrWhiteSpace(va)) return (s, null);
        return (chara, va);
    }

    /// <summary>
    /// 表記揺れ比較用の正規化キーを生成（NFKC・小文字化・半角/全角スペースおよび記号除去）。
    /// 例: "神前 暁" / "神前　暁" / "神前暁" → すべて同じキーになる。
    /// </summary>
    public static string NormalizeLooseKey(string raw)
    {
        var nfkc = raw.Normalize(NormalizationForm.FormKC).Trim().ToLowerInvariant();
        var sb = new StringBuilder(nfkc.Length);
        foreach (var ch in nfkc)
        {
            if (char.IsWhiteSpace(ch) || ch is '　' or '・' or '･' or '.' or '．' or ':' or '：' or '-' or '‐' or '－' or '_' or '＿')
                continue;
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>日本語姓名のスペースを除去する（英字同士の間のスペースは保持）</summary>
    public static string RemoveJapaneseSpaces(string raw)
    {
        var s = raw.Normalize(NormalizationForm.FormKC).Trim();
        var sb = new StringBuilder(s.Length);
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c is ' ' or '　')
            {
                bool prevAsciiWord = i > 0 && IsAsciiLetterOrDigit(s[i - 1]);
                bool nextAsciiWord = i + 1 < s.Length && IsAsciiLetterOrDigit(s[i + 1]);
                if (prevAsciiWord && nextAsciiWord)
                    sb.Append(' ');
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    /// <summary>ライブラリ全体から表記揺れグループを検出する</summary>
    public IReadOnlyList<SpellingVariantGroup> DetectSpellingVariants(
        IReadOnlyList<LibraryTrack> tracks,
        TagFieldKind field,
        SpellingUnifyStrategy strategy = SpellingUnifyStrategy.MostFrequent)
    {
        // 生タグ値ごとにファイル一覧を集計
        var rawToPaths = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in tracks)
        {
            if (!t.Exists) continue;
            var raw = GetFieldValue(t, field);
            if (string.IsNullOrWhiteSpace(raw) || raw.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                continue;
            if (!rawToPaths.TryGetValue(raw, out var list))
            {
                list = [];
                rawToPaths[raw] = list;
            }
            list.Add(t.CurrentPath);
        }

        if (rawToPaths.Count < 2) return [];

        var distinctValues = rawToPaths.Keys.ToList();
        var uf = new UnionFind(distinctValues.Count);
        var keyToFirstIdx = new Dictionary<string, int>(StringComparer.Ordinal);
        var charaKeyToIndices = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var vaKeyToIndices = new Dictionary<string, List<int>>(StringComparer.Ordinal);
        var hasCvLink = new bool[distinctValues.Count];
        var hasSpaceLink = new bool[distinctValues.Count];

        for (int i = 0; i < distinctValues.Count; i++)
        {
            var raw = distinctValues[i];
            var (chara, va) = ParseCharacterAndCv(raw);

            // 1. 全体キー一致（スペース有無・全半角・記号揺れ）
            var fullKey = NormalizeLooseKey(raw);
            if (fullKey.Length > 0)
            {
                if (keyToFirstIdx.TryGetValue(fullKey, out var first))
                {
                    uf.Union(first, i);
                    hasSpaceLink[first] = true;
                    hasSpaceLink[i] = true;
                }
                else
                {
                    keyToFirstIdx[fullKey] = i;
                }
            }

            // 2. キャラ名キー（"雪ノ下雪乃" と "雪ノ下雪乃 (CV.早見沙織)" を結ぶ）
            var charaKey = NormalizeLooseKey(chara);
            if (charaKey.Length >= 2)
            {
                if (!charaKeyToIndices.TryGetValue(charaKey, out var idxList))
                {
                    idxList = [];
                    charaKeyToIndices[charaKey] = idxList;
                }
                idxList.Add(i);
            }

            // 3. 声優名キー（PreferVoiceActor 時は同一声優の別キャラもまとめる）
            if (va != null)
            {
                var vaKey = NormalizeLooseKey(va);
                if (vaKey.Length >= 2)
                {
                    if (!vaKeyToIndices.TryGetValue(vaKey, out var idxList))
                    {
                        idxList = [];
                        vaKeyToIndices[vaKey] = idxList;
                    }
                    idxList.Add(i);
                }
            }
        }

        // キャラ名ベースで結合（例: "雪ノ下雪乃" と "雪ノ下雪乃 (CV.早見沙織)" / "雪ノ下 雪乃(CV:早見 沙織)"）
        foreach (var (_, indices) in charaKeyToIndices)
        {
            if (indices.Count < 2) continue;
            bool anyHasCv = indices.Any(idx => ParseCharacterAndCv(distinctValues[idx]).VoiceActor != null);
            for (int k = 1; k < indices.Count; k++)
            {
                uf.Union(indices[0], indices[k]);
                if (anyHasCv)
                {
                    hasCvLink[indices[0]] = true;
                    hasCvLink[indices[k]] = true;
                }
                else
                {
                    hasSpaceLink[indices[0]] = true;
                    hasSpaceLink[indices[k]] = true;
                }
            }
        }

        // 声優名ベースでの結合（"早見沙織" 単体と "○○ (CV.早見沙織)" の統一）
        if (strategy == SpellingUnifyStrategy.PreferVoiceActor)
        {
            foreach (var (vaKey, indices) in vaKeyToIndices)
            {
                var all = new List<int>(indices);
                if (keyToFirstIdx.TryGetValue(vaKey, out var standaloneVaIdx))
                    all.Add(standaloneVaIdx);

                if (all.Count < 2) continue;
                for (int k = 1; k < all.Count; k++)
                {
                    uf.Union(all[0], all[k]);
                    hasCvLink[all[0]] = true;
                    hasCvLink[all[k]] = true;
                }
            }
        }

        // クラスタを組み立て、2種類以上の表記があるグループだけ抽出
        var clusters = new Dictionary<int, List<int>>();
        for (int i = 0; i < distinctValues.Count; i++)
        {
            int root = uf.Find(i);
            if (!clusters.TryGetValue(root, out var list))
            {
                list = [];
                clusters[root] = list;
            }
            list.Add(i);
        }

        var groups = new List<SpellingVariantGroup>();
        foreach (var (_, memberIndices) in clusters)
        {
            if (memberIndices.Count < 2) continue;

            var variants = memberIndices
                .Select(idx =>
                {
                    var raw = distinctValues[idx];
                    var paths = rawToPaths[raw];
                    return new SpellingVariantItem(raw, paths.Count, paths);
                })
                .OrderByDescending(v => v.TrackCount)
                .ThenBy(v => v.RawValue, StringComparer.Ordinal)
                .ToList();

            bool cvGroup = memberIndices.Any(i => hasCvLink[i]);
            bool spaceGroup = memberIndices.Any(i => hasSpaceLink[i]);
            var reason = (cvGroup, spaceGroup) switch
            {
                (true, true)  => "キャラ名/CV表記 ＋ スペース揺れ",
                (true, false) => "キャラ名 / CV.声優名",
                _             => "スペース・全半角・記号揺れ",
            };

            var suggested = PickSuggestedTarget(variants, strategy);
            groups.Add(new SpellingVariantGroup
            {
                Field           = field,
                GroupKey        = NormalizeLooseKey(suggested),
                Reason          = reason,
                SuggestedTarget = suggested,
                Variants        = variants,
            });
        }

        return groups
            .OrderByDescending(g => g.TotalTrackCount)
            .ThenBy(g => g.SuggestedTarget, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>統一方針に応じてグループのおすすめ表記を決定する</summary>
    public static string PickSuggestedTarget(IReadOnlyList<SpellingVariantItem> variants, SpellingUnifyStrategy strategy)
    {
        if (variants.Count == 0) return string.Empty;
        var mostFrequent = variants.OrderByDescending(v => v.TrackCount).ThenBy(v => v.RawValue.Length).First().RawValue;

        switch (strategy)
        {
            case SpellingUnifyStrategy.RemoveJapaneseSpaces:
                return RemoveJapaneseSpaces(mostFrequent);

            case SpellingUnifyStrategy.PreferVoiceActor:
            {
                var vas = variants
                    .Select(v => (Item: v, Parsed: ParseCharacterAndCv(v.RawValue)))
                    .Where(x => x.Parsed.VoiceActor != null)
                    .ToList();
                if (vas.Count > 0)
                {
                    var topVa = vas.OrderByDescending(x => x.Item.TrackCount).First().Parsed.VoiceActor!;
                    return RemoveJapaneseSpaces(topVa);
                }
                return RemoveJapaneseSpaces(mostFrequent);
            }

            case SpellingUnifyStrategy.PreferCharacterName:
            {
                var topChara = variants
                    .Select(v => (Item: v, Chara: ParseCharacterAndCv(v.RawValue).CharacterOrRaw))
                    .OrderByDescending(x => x.Item.TrackCount)
                    .First().Chara;
                return RemoveJapaneseSpaces(topChara);
            }

            case SpellingUnifyStrategy.StandardizeCvFormat:
            {
                var withCv = variants
                    .Select(v => (Item: v, Parsed: ParseCharacterAndCv(v.RawValue)))
                    .Where(x => x.Parsed.VoiceActor != null)
                    .OrderByDescending(x => x.Item.TrackCount)
                    .FirstOrDefault();
                if (withCv.Parsed.VoiceActor != null)
                    return $"{RemoveJapaneseSpaces(withCv.Parsed.CharacterOrRaw)} (CV.{RemoveJapaneseSpaces(withCv.Parsed.VoiceActor)})";
                return RemoveJapaneseSpaces(mostFrequent);
            }

            default:
                return mostFrequent;
        }
    }

    /// <summary>
    /// アルバムフォルダ単位で AlbumArtist の整合性を診断し、
    /// 「分裂危険」「Various Artists 乱立」「未設定」を一覧化＋おすすめ候補を提案する。
    /// </summary>
    public IReadOnlyList<AlbumArtistIssue> AnalyzeAlbumArtists(
        IReadOnlyList<LibraryTrack> tracks,
        bool includeOk = false)
    {
        var byDir = tracks
            .Where(t => t.Exists)
            .GroupBy(t => Path.GetDirectoryName(t.CurrentPath) ?? string.Empty, PathUtil.Comparer);

        var issues = new List<AlbumArtistIssue>();

        foreach (var g in byDir)
        {
            var list = g.ToList();
            if (list.Count == 0) continue;

            var albumName = list
                .Select(t => t.Asset.Metadata?.Album)
                .Where(a => !string.IsNullOrWhiteSpace(a))
                .GroupBy(a => a!, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x => x.Count())
                .Select(x => x.First())
                .FirstOrDefault()
                ?? Path.GetFileName(g.Key);

            var rawAlbumArtists = list
                .Select(t => t.Asset.Metadata?.AlbumArtist?.Trim())
                .Select(v => string.IsNullOrWhiteSpace(v) ? "(空)" : v!)
                .ToList();

            var distinctAa = rawAlbumArtists
                .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(x => x.Count())
                .Select(x => (Value: x.First(), Count: x.Count()))
                .ToList();

            AlbumArtistIssueKind kind;
            if (distinctAa.Count == 1 && distinctAa[0].Value == "(空)")
                kind = AlbumArtistIssueKind.Missing;
            else if (distinctAa.Count > 1)
                kind = AlbumArtistIssueKind.SplitAcrossTracks;
            else if (IsVariousMarker(distinctAa[0].Value))
                kind = AlbumArtistIssueKind.VariousArtists;
            else
                kind = AlbumArtistIssueKind.Ok;

            if (kind == AlbumArtistIssueKind.Ok && !includeOk)
                continue;

            var candidates = BuildAlbumArtistCandidates(list, albumName, distinctAa.Select(x => x.Value));
            var summary = string.Join(" / ", distinctAa.Take(4).Select(x => $"{x.Value} ({x.Count})"));
            if (distinctAa.Count > 4) summary += $" ほか{distinctAa.Count - 4}種";

            issues.Add(new AlbumArtistIssue
            {
                AlbumDirectory       = g.Key,
                AlbumName            = albumName ?? "(不明)",
                TrackCount           = list.Count,
                IssueKind            = kind,
                CurrentSummary       = summary,
                SuggestedAlbumArtist = candidates.FirstOrDefault() ?? "Various Artists",
                Candidates           = candidates,
                TrackPaths           = list.Select(t => t.CurrentPath).ToList(),
            });
        }

        return issues
            .OrderBy(i => i.IssueKind switch
            {
                AlbumArtistIssueKind.SplitAcrossTracks => 0,
                AlbumArtistIssueKind.Missing           => 1,
                AlbumArtistIssueKind.VariousArtists    => 2,
                _                                      => 3,
            })
            .ThenByDescending(i => i.TrackCount)
            .ThenBy(i => i.AlbumName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>アルバム名から作品名・シリーズ名を推測する（アニソン・ゲーソン向け）</summary>
    public static string? GuessWorkOrSeriesName(string? albumName)
    {
        if (string.IsNullOrWhiteSpace(albumName)) return null;
        var s = albumName.Trim();

        // 「〇〇」や『〇〇』で囲まれた作品名があれば最優先
        var quoted = QuotedWorkTitleRegex().Match(s);
        if (quoted.Success)
        {
            var w = quoted.Groups["work"].Value.Trim();
            if (w.Length >= 2) return w;
        }

        // OST / キャラソン等の後ろを削る
        var stripped = AlbumSuffixRegex().Replace(s, "").Trim(' ', '-', '–', '—', '・', ':', '：', '/', '「', '」', '『', '』');
        stripped = MediaPrefixRegex().Replace(stripped, "").Trim(' ', '-', '–', '—', '・', ':', '：', '「', '」', '『', '』');

        if (!string.IsNullOrWhiteSpace(stripped)
            && stripped.Length >= 2
            && !string.Equals(stripped, s, StringComparison.OrdinalIgnoreCase))
            return stripped;

        return null;
    }

    public static bool IsVariousMarker(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        return VariousMarkers.Contains(value.Trim());
    }

    private static List<string> BuildAlbumArtistCandidates(
        List<LibraryTrack> tracks,
        string? albumName,
        IEnumerable<string> existingAlbumArtists)
    {
        var candidates = new List<string>();
        void Add(string? v)
        {
            if (string.IsNullOrWhiteSpace(v) || v == "(空)" || v.Equals("Unknown", StringComparison.OrdinalIgnoreCase))
                return;
            var clean = v.Trim();
            if (!candidates.Contains(clean, StringComparer.OrdinalIgnoreCase))
                candidates.Add(clean);
        }

        // 1. トラック Artist が 60% 以上で共通しているなら最有力候補
        var artistCounts = tracks
            .Select(t => t.Asset.Metadata?.Artist?.Trim())
            .Where(a => !string.IsNullOrWhiteSpace(a) && !IsVariousMarker(a))
            .Select(a => a!)
            .GroupBy(a => a, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ToList();

        if (artistCounts.Count > 0 && artistCounts[0].Count() >= Math.Ceiling(tracks.Count * 0.6))
            Add(RemoveJapaneseSpaces(artistCounts[0].First()));

        // 2. OST 向けに、作曲家 (Composer) が 60% 以上共通なら有力候補（例: 澤野弘之 / 梶浦由記 / 目黒将司）
        var composerCounts = tracks
            .Select(t => t.Asset.Metadata?.Composer?.Trim())
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c!)
            .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .ToList();

        if (composerCounts.Count > 0 && composerCounts[0].Count() >= Math.Ceiling(tracks.Count * 0.6))
            Add(RemoveJapaneseSpaces(composerCounts[0].First()));

        // 3. アルバム名から推測した作品名・シリーズ名（キャラソン集や作品 OST の「Various 多すぎ問題」を解消！）
        var guessedWork = GuessWorkOrSeriesName(albumName);
        if (!string.IsNullOrWhiteSpace(guessedWork))
            Add(guessedWork);

        // 4. 既存の非 Various な AlbumArtist 値
        foreach (var ex in existingAlbumArtists)
        {
            if (ex != "(空)" && !IsVariousMarker(ex))
                Add(ex);
        }

        // 5. 最多トラック Artist（60% 未満でも候補に含める）
        foreach (var ac in artistCounts.Take(2))
            Add(RemoveJapaneseSpaces(ac.First()));

        // 6. 最多作曲家
        foreach (var cc in composerCounts.Take(1))
            Add(RemoveJapaneseSpaces(cc.First()));

        // 7. 最後の標準フォールバック
        Add("Various Artists");
        return candidates;
    }

    private static string? GetFieldValue(LibraryTrack t, TagFieldKind field) => field switch
    {
        TagFieldKind.Artist      => t.Asset.Metadata?.Artist,
        TagFieldKind.AlbumArtist => t.Asset.Metadata?.AlbumArtist,
        TagFieldKind.Composer    => t.Asset.Metadata?.Composer,
        TagFieldKind.Arranger    => t.Asset.Metadata?.Arranger,
        TagFieldKind.Lyricist    => t.Asset.Metadata?.Lyricist,
        _                        => null,
    };

    private static bool IsAsciiLetterOrDigit(char c) =>
        (c is >= 'A' and <= 'Z') || (c is >= 'a' and <= 'z') || (c is >= '0' and <= '9');

    private sealed class UnionFind
    {
        private readonly int[] _parent;
        public UnionFind(int n)
        {
            _parent = new int[n];
            for (int i = 0; i < n; i++) _parent[i] = i;
        }
        public int Find(int x) => _parent[x] == x ? x : (_parent[x] = Find(_parent[x]));
        public void Union(int a, int b)
        {
            int ra = Find(a), rb = Find(b);
            if (ra != rb) _parent[rb] = ra;
        }
    }
}
