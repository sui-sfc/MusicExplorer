using System.Globalization;
using System.Text.RegularExpressions;
using MusicExplorer.Domain.Entities;

namespace MusicExplorer.Infrastructure;

/// <summary>
/// VGMdb の Notes 欄・Wikipedia・CD 公式サイト等のクレジットテキストをオフライン解析し、
/// トラックごとの 作曲 (Composer) / 編曲 (Arranger) / 作詞 (Lyricist) / 歌唱 (Artist) へ分解するパーサ。
/// </summary>
public static partial class CreditTextParser
{
    // 例: "M-01", "M01", "Tr.01", "Track 1", "01.", "1-01", "Disc 2 - 03", "M-01~05", "M-01, 03, 05"
    [GeneratedRegex(@"^(?:(?:Disc\s*(?<disc>\d+)\s*[-:]?\s*)?(?:M-?|Tr\.?|Track\s*|#)?(?<nums>\d{1,3}(?:\s*[-~〜]\s*\d{1,3}|\s*,\s*\d{1,3})*)(?:[\.:\)]|\s+|$))(?<rest>.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex TrackPrefixRegex();

    [GeneratedRegex(@"^(?<disc>\d+)-(?<track>\d{1,3})[\.\:\)\s]+(?<rest>.*)$")]
    private static partial Regex DiscDashTrackRegex();

    [GeneratedRegex(@"^Disc\s*(?<disc>\d+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DiscHeaderRegex();

    // 役割ラベル（日本語・英語両対応。英語の "Composed by ..." 等はコロン省略にも対応）
    [GeneratedRegex(@"(?:^|[\s/／・\|,、;；【\[（\(])(?:(?<label>Composed\s*(?:&|and)\s*Arranged\s*by|Composed\s*by|Arranged\s*by|Lyrics?\s*by|Words\s*by|Vocals?\s*by)\s*[:：=]?\s*|(?<label>作詞・作曲・編曲|作詞・作曲|作曲・編曲|作編曲|作詞|作曲|編曲|歌|ボーカル|歌唱|Vocal(?:s)?|Music\s*(?:&|and)\s*Arrangement|Composer|Music|Arranger|Arrangement|Lyricist|Words)\s*[:：=]\s*)(?<val>[^/／\|;；\r\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex RoleSegmentRegex();

    // 役割先頭行 + トラック一覧（例: "Composed by Shoji Meguro: 01, 02, 05-08" / "作曲：神前暁 (M-01, 03)"）
    [GeneratedRegex(@"^(?<label>作詞・作曲・編曲|作詞・作曲|作曲・編曲|作編曲|作詞|作曲|編曲|Composed\s*(?:&|and)\s*Arranged\s*by|Composed\s*by|Composer|Arranged\s*by|Arranger|Arrangement|Lyrics?\s*by|Lyricist)\s*[:：]\s*(?<name>[^(\[（:：]+?)\s*(?:[\(\[（](?<tracks>[^)\]）]+)[\)\]）]|[:：]\s*(?<tracks2>[\d\s,\-~〜MTr\.]+))$", RegexOptions.IgnoreCase)]
    private static partial Regex RoleFirstWithTracksRegex();

    /// <summary>貼り付けたテキストからトラック別クレジット候補を生成する</summary>
    public static OnlineReleaseCandidate Parse(string text, string albumTitle = "貼り付けクレジット")
    {
        var map = new Dictionary<(int Disc, int Track), MutableCredit>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return new OnlineReleaseCandidate
            {
                Source = CreditLookupSource.PastedText,
                ExternalId = "pasted",
                Title = albumTitle,
                Tracks = [],
            };
        }

        int currentDisc = 1;
        var activeTracks = new List<(int Disc, int Track)>();
        var lines = text.Replace("\r\n", "\n").Split('\n');

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            // "Disc 2" 単独ヘッダ
            var discHdr = DiscHeaderRegex().Match(line);
            if (discHdr.Success && line.Length <= 16 && int.TryParse(discHdr.Groups["disc"].Value, out var dh))
            {
                currentDisc = dh;
                activeTracks.Clear();
                continue;
            }

            // パターン A: "作曲: 目黒将司 (01, 02, 05-08)" のように役割＋名前＋トラック番号リストが1行にある形式
            var roleFirst = RoleFirstWithTracksRegex().Match(line);
            if (roleFirst.Success)
            {
                var label = roleFirst.Groups["label"].Value;
                var name = CleanValue(roleFirst.Groups["name"].Value);
                var trSpec = roleFirst.Groups["tracks"].Success ? roleFirst.Groups["tracks"].Value : roleFirst.Groups["tracks2"].Value;
                var nums = ParseTrackNumberList(trSpec);
                if (nums.Count > 0 && !string.IsNullOrWhiteSpace(name))
                {
                    foreach (var n in nums)
                    {
                        var target = GetOrAdd(map, (currentDisc, n));
                        AssignRole(target, label, name);
                    }
                    continue;
                }
            }

            // パターン B: "1-01 タイトル ..."
            var discDash = DiscDashTrackRegex().Match(line);
            if (discDash.Success
                && int.TryParse(discDash.Groups["disc"].Value, out var dNum)
                && int.TryParse(discDash.Groups["track"].Value, out var tNum))
            {
                currentDisc = dNum;
                activeTracks = [(dNum, tNum)];
                var rest = discDash.Groups["rest"].Value.Trim();
                ParseRestIntoTargets(map, activeTracks, rest);
                continue;
            }

            // パターン C: "M-01 ..." / "01. ..." / "M-01~05 ..."
            var pref = TrackPrefixRegex().Match(line);
            if (pref.Success)
            {
                if (pref.Groups["disc"].Success && int.TryParse(pref.Groups["disc"].Value, out var explicitDisc))
                    currentDisc = explicitDisc;

                var nums = ParseTrackNumberList(pref.Groups["nums"].Value);
                if (nums.Count > 0)
                {
                    activeTracks = nums.Select(n => (currentDisc, n)).ToList();
                    var rest = pref.Groups["rest"].Value.Trim();
                    ParseRestIntoTargets(map, activeTracks, rest);
                    continue;
                }
            }

            // パターン D: 直前のトラック行に続くインデント済みクレジット行（例: "  作詞：畑亜貴 / 作曲・編曲：神前暁"）
            if (activeTracks.Count > 0)
            {
                var roles = RoleSegmentRegex().Matches(line);
                if (roles.Count > 0)
                {
                    foreach (Match m in roles)
                    {
                        var val = CleanValue(m.Groups["val"].Value);
                        if (string.IsNullOrWhiteSpace(val)) continue;
                        foreach (var key in activeTracks)
                            AssignRole(GetOrAdd(map, key), m.Groups["label"].Value, val);
                    }
                }
            }
        }

        var resultTracks = map
            .OrderBy(kv => kv.Key.Disc)
            .ThenBy(kv => kv.Key.Track)
            .Select(kv => new OnlineTrackCredit
            {
                DiscNumber  = kv.Key.Disc,
                TrackNumber = kv.Key.Track,
                Title       = kv.Value.Title,
                Artist      = JoinDistinct(kv.Value.Artists),
                Composer    = JoinDistinct(kv.Value.Composers),
                Arranger    = JoinDistinct(kv.Value.Arrangers),
                Lyricist    = JoinDistinct(kv.Value.Lyricists),
            })
            .ToList();

        return new OnlineReleaseCandidate
        {
            Source     = CreditLookupSource.PastedText,
            ExternalId = "pasted",
            Title      = albumTitle,
            TrackCount = resultTracks.Count,
            Tracks     = resultTracks,
        };
    }

    private static void ParseRestIntoTargets(
        Dictionary<(int Disc, int Track), MutableCredit> map,
        List<(int Disc, int Track)> targets,
        string rest)
    {
        if (string.IsNullOrWhiteSpace(rest)) return;

        var roles = RoleSegmentRegex().Matches(rest);
        if (roles.Count > 0)
        {
            // 最初の役割ラベルより前にタイトルがあれば（単一トラック時）取得
            if (targets.Count == 1 && roles[0].Index > 0)
            {
                var maybeTitle = rest[..roles[0].Index].Trim(' ', '-', '–', '—', '/', '／', '「', '」', '"');
                if (!string.IsNullOrWhiteSpace(maybeTitle))
                {
                    var mc = GetOrAdd(map, targets[0]);
                    mc.Title ??= maybeTitle;
                }
            }

            foreach (Match m in roles)
            {
                var val = CleanValue(m.Groups["val"].Value);
                if (string.IsNullOrWhiteSpace(val)) continue;
                foreach (var key in targets)
                    AssignRole(GetOrAdd(map, key), m.Groups["label"].Value, val);
            }
        }
        else if (targets.Count == 1)
        {
            // 役割ラベルが無い単一トラック行はタイトル行とみなす
            var cleanTitle = rest.Trim(' ', '"', '「', '」');
            if (!string.IsNullOrWhiteSpace(cleanTitle))
            {
                var mc = GetOrAdd(map, targets[0]);
                mc.Title ??= cleanTitle;
            }
        }
    }

    private static void AssignRole(MutableCredit target, string rawLabel, string value)
    {
        var label = rawLabel.Trim().ToLowerInvariant();
        if (label.Contains("作詞") || label.Contains("lyric") || label.Contains("word"))
            target.Lyricists.Add(value);
        if (label.Contains("作曲") || label.Contains("作編曲") || label.Contains("compos") || label.Contains("music"))
            target.Composers.Add(value);
        if (label.Contains("編曲") || label.Contains("作編曲") || label.Contains("arrang"))
            target.Arrangers.Add(value);
        if (label is "歌" or "ボーカル" or "歌唱" || label.Contains("vocal"))
            target.Artists.Add(value);
    }

    internal static List<int> ParseTrackNumberList(string spec)
    {
        var nums = new List<int>();
        var cleaned = Regex.Replace(spec, @"(?:M-?|Tr\.?|Track\s*)", "", RegexOptions.IgnoreCase);
        foreach (var part in cleaned.Split([',', '、', '&'], StringSplitOptions.RemoveEmptyEntries))
        {
            var p = part.Trim();
            var rangeParts = p.Split(['-', '~', '〜'], StringSplitOptions.RemoveEmptyEntries);
            if (rangeParts.Length == 2
                && int.TryParse(rangeParts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var start)
                && int.TryParse(rangeParts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var end)
                && start > 0 && end >= start && end - start <= 200)
            {
                for (int n = start; n <= end; n++) nums.Add(n);
            }
            else if (int.TryParse(p, NumberStyles.Integer, CultureInfo.InvariantCulture, out var single) && single > 0)
            {
                nums.Add(single);
            }
        }
        return nums.Distinct().ToList();
    }

    private static string CleanValue(string raw)
    {
        var s = raw.Trim().TrimEnd('.', '。', ',', '、').Trim();
        // 括弧が閉じすぎている場合のみ末尾の閉じ括弧を削る（"千石撫子 (CV.花澤香菜)" のような対応括弧は保持）
        while (s.Length > 0)
        {
            char last = s[^1];
            if (last == ')' && s.Count(c => c == ')') > s.Count(c => c == '(')) s = s[..^1].TrimEnd();
            else if (last == '）' && s.Count(c => c == '）') > s.Count(c => c == '（')) s = s[..^1].TrimEnd();
            else if (last == ']' && s.Count(c => c == ']') > s.Count(c => c == '[')) s = s[..^1].TrimEnd();
            else if (last == '】' && s.Count(c => c == '】') > s.Count(c => c == '【')) s = s[..^1].TrimEnd();
            else break;
        }
        return s.Trim();
    }

    private static MutableCredit GetOrAdd(Dictionary<(int Disc, int Track), MutableCredit> map, (int Disc, int Track) key)
    {
        if (!map.TryGetValue(key, out var c))
        {
            c = new MutableCredit();
            map[key] = c;
        }
        return c;
    }

    private static string? JoinDistinct(List<string> items)
    {
        var distinct = items.Where(x => !string.IsNullOrWhiteSpace(x))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return distinct.Count > 0 ? string.Join(" / ", distinct) : null;
    }

    private sealed class MutableCredit
    {
        public string? Title { get; set; }
        public List<string> Artists   { get; } = [];
        public List<string> Composers { get; } = [];
        public List<string> Arrangers { get; } = [];
        public List<string> Lyricists { get; } = [];
    }
}
