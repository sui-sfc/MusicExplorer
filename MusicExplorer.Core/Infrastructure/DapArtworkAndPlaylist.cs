using System.Text;

namespace MusicExplorer.Infrastructure;

/// <summary>
/// DAP（Walkman / Astell&amp;Kern / カーオーディオ等）向けに、転送時だけジャケット画像を
/// ベースライン JPEG・指定解像度以下へ変換するオプティマイザの抽象。
/// </summary>
public interface ICoverArtOptimizer
{
    /// <summary>
    /// 画像バイト列を指定解像度以下のベースライン JPEG へ変換して返す。
    /// 既に基準内のベースライン JPEG または変換不要/不可の場合は null を返す。
    /// </summary>
    byte[]? OptimizeToBaselineJpeg(byte[] sourceBytes, int maxDimensionPx = 800, int jpegQuality = 90);
}

/// <summary>クロスプラットフォーム用のパススルー実装（Windows WPF 側で WIC ベースライン JPEG 変換を注入する）</summary>
public sealed class NullCoverArtOptimizer : ICoverArtOptimizer
{
    public byte[]? OptimizeToBaselineJpeg(byte[] sourceBytes, int maxDimensionPx = 800, int jpegQuality = 90) => null;
}

public sealed record ConvertedPlaylistResult(
    string PlaylistFileName,
    string Content,
    int MatchedTracks,
    int MissingTracks,
    IReadOnlyList<string> MissingEntries);

/// <summary>
/// PC 側のプレイリスト（.m3u / .m3u8）を DAP 向け相対パス（/ 区切り・UTF-8 BOM なし・LF）へ変換する。
/// </summary>
public static class PlaylistConverter
{
    public static ConvertedPlaylistResult ConvertForDap(
        string sourcePlaylistPath,
        Func<string, string?> resolveDapRelativeMusicPath,
        string playlistSubfolderRelativeToMusicRoot = "")
    {
        var baseDir = Path.GetDirectoryName(sourcePlaylistPath) ?? string.Empty;
        var rawLines = ReadPlaylistLines(sourcePlaylistPath);
        var sb = new StringBuilder();
        sb.Append("#EXTM3U\n");

        int matched = 0, missing = 0;
        var missingEntries = new List<string>();
        string? pendingExtInf = null;

        // プレイリスト配置フォルダから MUSIC ルートまでの "../" プレフィックスを計算
        var depth = string.IsNullOrWhiteSpace(playlistSubfolderRelativeToMusicRoot)
            ? 0
            : playlistSubfolderRelativeToMusicRoot.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries).Length;
        var upPrefix = depth > 0 ? string.Concat(Enumerable.Repeat("../", depth)) : string.Empty;

        foreach (var rawLine in rawLines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;
            if (line.Equals("#EXTM3U", StringComparison.OrdinalIgnoreCase)) continue;
            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                pendingExtInf = line;
                continue;
            }
            if (line.StartsWith('#')) continue;

            // 相対パスならプレイリストのフォルダ基準で絶対パス化
            var resolvedLocal = Path.IsPathRooted(line) ? line : Path.GetFullPath(Path.Combine(baseDir, line));
            var dapRel = resolveDapRelativeMusicPath(resolvedLocal)
                      ?? resolveDapRelativeMusicPath(line);

            if (!string.IsNullOrWhiteSpace(dapRel))
            {
                if (pendingExtInf != null) sb.Append(pendingExtInf).Append('\n');
                var normalized = upPrefix + dapRel!.Replace('\\', '/').TrimStart('/');
                sb.Append(normalized).Append('\n');
                matched++;
            }
            else
            {
                missing++;
                missingEntries.Add(Path.GetFileName(line));
            }
            pendingExtInf = null;
        }

        var outName = Path.GetFileNameWithoutExtension(sourcePlaylistPath) + ".m3u8";
        return new ConvertedPlaylistResult(outName, sb.ToString(), matched, missing, missingEntries);
    }

    private static string[] ReadPlaylistLines(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Replace("\r\n", "\n").Split('\n');

        try
        {
            var strict = new UTF8Encoding(false, throwOnInvalidBytes: true);
            return strict.GetString(bytes).Replace("\r\n", "\n").Split('\n');
        }
        catch
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(932).GetString(bytes).Replace("\r\n", "\n").Split('\n');
        }
    }
}
