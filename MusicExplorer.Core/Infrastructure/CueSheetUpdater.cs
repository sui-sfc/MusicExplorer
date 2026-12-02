using System.Text;
using System.Text.RegularExpressions;

namespace MusicExplorer.Infrastructure;

/// <summary>
/// CUE シートの参照ファイル検証および、楽曲リネーム時の FILE "..." 行自動追従を行うユーティリティ。
/// UTF-8 / UTF-8 BOM / Shift-JIS (CP932) に自動対応する。
/// </summary>
public static partial class CueSheetUpdater
{
    [GeneratedRegex(@"^(\s*FILE\s+"")([^""]+)(""\s+.*)$", RegexOptions.IgnoreCase)]
    private static partial Regex CueFileLineRegex();

    private static readonly Lazy<Encoding> ShiftJis = new(() =>
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return Encoding.GetEncoding(932);
    });

    /// <summary>CUE シート内の FILE "..." が参照しているファイルのうち、同フォルダに存在しない一覧を返す</summary>
    public static IReadOnlyList<string> FindMissingReferencedFiles(string cuePath)
    {
        if (!File.Exists(cuePath)) return [];
        var dir = Path.GetDirectoryName(cuePath) ?? string.Empty;
        var (text, _) = ReadCueText(cuePath);
        var missing = new List<string>();

        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            var m = CueFileLineRegex().Match(line);
            if (!m.Success) continue;
            var refName = m.Groups[2].Value.Trim();
            if (string.IsNullOrWhiteSpace(refName)) continue;

            var candidate = Path.Combine(dir, refName);
            if (!File.Exists(candidate))
            {
                // サブパス付き記載のフォールバック（ファイル名のみで存在チェック）
                var byFileName = Path.Combine(dir, Path.GetFileName(refName));
                if (!File.Exists(byFileName))
                    missing.Add(refName);
            }
        }
        return missing;
    }

    /// <summary>
    /// 整理先へ配置した CUE ファイル内の FILE "旧ファイル名" を "新ファイル名" へ書き換える。
    /// 変更があった場合のみ上書きし、置換件数を返す。
    /// </summary>
    public static int RewriteFileReferences(string cuePath, IReadOnlyDictionary<string, string> oldToNewFileName) =>
        RewriteFileReferences(cuePath, oldToNewFileName, write: true);

    /// <summary>書き換えが必要な FILE 行の数（ファイルは変更しない）</summary>
    public static int CountRewritableReferences(string cuePath, IReadOnlyDictionary<string, string> oldToNewFileName) =>
        RewriteFileReferences(cuePath, oldToNewFileName, write: false);

    private static int RewriteFileReferences(string cuePath, IReadOnlyDictionary<string, string> oldToNewFileName, bool write)
    {
        if (!File.Exists(cuePath) || oldToNewFileName.Count == 0) return 0;

        var (text, encoding) = ReadCueText(cuePath);
        var newline = text.Contains("\r\n") ? "\r\n" : "\n";
        var lines = text.Replace("\r\n", "\n").Split('\n');
        int replaced = 0;

        for (int i = 0; i < lines.Length; i++)
        {
            var m = CueFileLineRegex().Match(lines[i]);
            if (!m.Success) continue;
            var oldRef = m.Groups[2].Value.Trim();
            var oldFileName = Path.GetFileName(oldRef);

            if (oldToNewFileName.TryGetValue(oldRef, out var newName)
                || oldToNewFileName.TryGetValue(oldFileName, out newName))
            {
                if (!string.Equals(oldRef, newName, StringComparison.Ordinal))
                {
                    lines[i] = m.Groups[1].Value + newName + m.Groups[3].Value;
                    replaced++;
                }
            }
        }

        if (replaced > 0 && write)
            File.WriteAllText(cuePath, string.Join(newline, lines), encoding);

        return replaced;
    }

    private static (string Text, Encoding Encoding) ReadCueText(string path)
    {
        var bytes = File.ReadAllBytes(path);
        // UTF-8 BOM
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return (Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        // 厳密 UTF-8 として読めるなら UTF-8、ダメなら日本の CD リッピングで多い Shift-JIS
        try
        {
            var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return (strictUtf8.GetString(bytes), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            return (ShiftJis.Value.GetString(bytes), ShiftJis.Value);
        }
    }
}
