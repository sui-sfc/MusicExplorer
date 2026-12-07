using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

/// <summary>自分で用意した歌詞ファイルを曲に設定した結果</summary>
/// <param name="RunId">「元に戻す」に使う操作ジャーナルの実行 ID（何も変えなかったときは null）</param>
/// <param name="LyricsPath">曲の隣に置いた歌詞ファイル</param>
/// <param name="MovedAway">それまでの歌詞ファイルの退避先</param>
/// <param name="Unchanged">同じ歌詞が既に設定済みで、何も変えなかった</param>
public sealed record CustomLyricsResult(string? RunId, string LyricsPath, IReadOnlyList<string> MovedAway, bool Unchanged);

/// <summary>
/// 自分で作った歌詞ファイル（.lrc / .txt など）を曲に設定する。
/// 曲の隣に「曲と同じ名前 + 拡張子」でコピーし、プレイヤー転送・歌詞表示でそのまま使えるようにする。
/// ・元の歌詞ファイルは上書き・削除せず、退避フォルダへ移す（同じ曲に複数の歌詞があると別のものが使われるため、
///   同じ曲名の歌詞ファイルはすべて退避する）
/// ・移動とコピーはジャーナルに記録し、UndoService で元に戻せる
/// </summary>
public sealed class CustomLyricsService
{
    /// <summary>設定できる歌詞ファイルの種類（曲の歌詞として読み込む順）</summary>
    public static readonly IReadOnlyList<string> Extensions = [".lrc", ".krc", ".srt", ".vtt", ".txt"];

    private readonly OperationJournal? _journal;
    private readonly FileOperator _fileOperator;

    public CustomLyricsService(OperationJournal? journal, FileOperator? fileOperator = null)
    {
        _journal = journal;
        _fileOperator = fileOperator ?? new FileOperator();
    }

    public static bool IsSupported(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>歌詞ファイルを置く場所（曲と同じフォルダ・同じ名前 + 選んだファイルの拡張子）</summary>
    public static string TargetPathFor(string trackPath, string lyricsSourcePath) =>
        Path.Combine(Path.GetDirectoryName(trackPath) ?? "",
            Path.GetFileNameWithoutExtension(trackPath) + Path.GetExtension(lyricsSourcePath).ToLowerInvariant());

    /// <summary>今この曲の歌詞として読まれうるファイル（曲名.lrc / 曲名.flac.lrc など）</summary>
    public static IReadOnlyList<string> ExistingLyricsFiles(string trackPath)
    {
        var dir = Path.GetDirectoryName(trackPath) ?? "";
        var stem = Path.GetFileNameWithoutExtension(trackPath);
        var name = Path.GetFileName(trackPath);
        var found = new List<string>();
        foreach (var ext in Extensions)
        {
            foreach (var candidate in new[] { Path.Combine(dir, stem + ext), Path.Combine(dir, name + ext) })
            {
                if (File.Exists(candidate) && !found.Contains(candidate, PathUtil.Comparer))
                    found.Add(candidate);
            }
        }
        return found;
    }

    public async Task<CustomLyricsResult> AttachAsync(
        string trackPath, string lyricsSourcePath, string backupRoot, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(trackPath)) throw new FileNotFoundException("曲のファイルが見つかりません。", trackPath);
        if (!File.Exists(lyricsSourcePath)) throw new FileNotFoundException("歌詞ファイルが見つかりません。", lyricsSourcePath);
        if (!IsSupported(lyricsSourcePath))
            throw new InvalidOperationException($"歌詞ファイルとして使えるのは {string.Join(" / ", Extensions)} です。");

        var target = TargetPathFor(trackPath, lyricsSourcePath);
        var sourceFull = Path.GetFullPath(lyricsSourcePath);
        var existing = ExistingLyricsFiles(trackPath)
            .Where(p => !PathUtil.Comparer.Equals(Path.GetFullPath(p), sourceFull))
            .ToList();

        // 選んだファイルが既に曲の歌詞として置かれている／同じ内容の歌詞が既にあり他に歌詞がない → 何もしない
        if (PathUtil.Comparer.Equals(Path.GetFullPath(target), sourceFull) && existing.Count == 0)
            return new CustomLyricsResult(null, target, [], Unchanged: true);
        if (existing.Count == 1 && PathUtil.Comparer.Equals(existing[0], target)
            && await SameContentAsync(target, lyricsSourcePath, cancellationToken).ConfigureAwait(false))
            return new CustomLyricsResult(null, target, [], Unchanged: true);

        var runId = Guid.NewGuid().ToString("N");
        var backupDir = Path.Combine(backupRoot, $"{DateTime.Now:yyyyMMdd_HHmmss}_{runId[..8]}");
        var movedAway = new List<string>();

        // 1) それまでの歌詞ファイルを退避（上書き・削除はしない）
        foreach (var old in existing)
        {
            cancellationToken.ThrowIfCancellationRequested();
            long size = new FileInfo(old).Length;
            var r = await _fileOperator.MoveAsync(old, Path.Combine(backupDir, Path.GetFileName(old)), verify: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            if (r.Outcome != FileOpOutcome.Done)
                throw new IOException($"それまでの歌詞ファイルを退避できませんでした: {old}");
            _journal?.Record(runId, OperationKind.Move, old, r.Path, r.Hash, size);
            movedAway.Add(r.Path);
        }

        // 2) 選んだ歌詞を曲の隣へコピー（選んだファイル自体はそのまま残す）
        if (!PathUtil.Comparer.Equals(Path.GetFullPath(target), sourceFull))
        {
            var c = await _fileOperator.CopyAsync(lyricsSourcePath, target, verify: true, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            if (c.Outcome == FileOpOutcome.Done)
                _journal?.Record(runId, OperationKind.Copy, lyricsSourcePath, c.Path, c.Hash, new FileInfo(lyricsSourcePath).Length);
            target = c.Path;
        }

        return new CustomLyricsResult(runId, target, movedAway, Unchanged: false);
    }

    private static async Task<bool> SameContentAsync(string a, string b, CancellationToken ct)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        var ha = await FileHasher.ComputeFullAsync(a, ct).ConfigureAwait(false);
        var hb = await FileHasher.ComputeFullAsync(b, ct).ConfigureAwait(false);
        return string.Equals(ha, hb, StringComparison.OrdinalIgnoreCase);
    }
}
