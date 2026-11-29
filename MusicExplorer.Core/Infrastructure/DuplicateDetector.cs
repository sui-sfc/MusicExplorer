using System.Text.RegularExpressions;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.Services;

namespace MusicExplorer.Infrastructure;

/// <summary>
/// サイズ → 先頭64KBのハッシュ → 全体のSHA-256 の3段階で重複を検出する。
/// オーディオマニア向けの優先度（歌詞サイドカー付き・アルバム付属ファイル付き・タグ充実を優先して残す）。
/// </summary>
public sealed partial class DuplicateDetector : IDuplicateDetector
{
    [GeneratedRegex(@"(\(\d+\)|コピー|copy|複製|_\d{3}$)", RegexOptions.IgnoreCase)]
    private static partial Regex CopyLikeNameRegex();

    [GeneratedRegex(@"(^|[\\/])(backup|バックアップ|copy|コピー|old|tmp|temp|dup|重複)([\\/]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex BackupFolderRegex();

    public async Task DetectDuplicatesAsync(
        IReadOnlyList<TrackAsset> assets,
        int maxDegreeOfParallelism = 4,
        IProgress<(int Done, int Total)>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var parallel = new ParallelOptions
        {
            MaxDegreeOfParallelism = Math.Max(1, maxDegreeOfParallelism),
            CancellationToken = cancellationToken,
        };

        // 1. 同じサイズのファイルだけが候補
        var sizeCandidates = assets
            .Where(a => a.FileSize > 0)
            .GroupBy(a => a.FileSize)
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

        // 2. 先頭64KBのハッシュ
        int done = 0;
        int total = sizeCandidates.Count;
        progress?.Report((0, total));
        await Parallel.ForEachAsync(sizeCandidates, parallel, async (asset, ct) =>
        {
            if (asset.PartialHash == null)
            {
                try { asset.PartialHash = await FileHasher.ComputePartialAsync(asset.SourcePath, ct).ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { asset.PartialHash = null; }
            }
            progress?.Report((Interlocked.Increment(ref done), total));
        }).ConfigureAwait(false);

        var partialCandidates = sizeCandidates
            .Where(a => a.PartialHash != null)
            .GroupBy(a => (a.FileSize, a.PartialHash))
            .Where(g => g.Count() > 1)
            .SelectMany(g => g)
            .ToList();

        // 3. 全体のハッシュ
        done = 0;
        total = partialCandidates.Count;
        progress?.Report((0, total));
        await Parallel.ForEachAsync(partialCandidates, parallel, async (asset, ct) =>
        {
            if (asset.FullHash == null)
            {
                if (asset.FileSize <= FileHasher.PartialHashBytes)
                    asset.FullHash = asset.PartialHash;
                else
                {
                    try { asset.FullHash = await FileHasher.ComputeFullAsync(asset.SourcePath, ct).ConfigureAwait(false); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { asset.FullHash = null; }
                }
            }
            progress?.Report((Interlocked.Increment(ref done), total));
        }).ConfigureAwait(false);

        var groups = partialCandidates
            .Where(a => a.FullHash != null)
            .GroupBy(a => (a.FileSize, a.FullHash))
            .Where(g => g.Count() > 1);

        foreach (var g in groups)
        {
            var ordered = g.OrderBy(KeepPriority)
                           .ThenBy(a => a.SourcePath.Length)
                           .ThenBy(a => a.SourcePath, StringComparer.OrdinalIgnoreCase)
                           .ToList();
            var groupId = ordered[0].FullHash![..12].ToLowerInvariant();

            for (int i = 0; i < ordered.Count; i++)
            {
                ordered[i].DuplicateGroupId = groupId;
                ordered[i].IsKeptInDuplicateGroup = i == 0;
                if (i > 0) ordered[i].Status = AssetStatus.Duplicate;
            }
        }
    }

    /// <summary>残すファイルの優先度（小さいほど優先）</summary>
    private static int KeepPriority(TrackAsset a)
    {
        int p = 0;
        if (CopyLikeNameRegex().IsMatch(Path.GetFileNameWithoutExtension(a.SourcePath))) p += 4;
        if (BackupFolderRegex().IsMatch(Path.GetDirectoryName(a.SourcePath) ?? "")) p += 2;
        if (!a.HasExternalLyrics) p += 2;  // 歌詞サイドカー付きを優先
        if (!a.HasExternalArtwork && !a.HasCueSheet && !a.HasRipLog) p += 1; // アルバム付属ありフォルダを優先
        if (!a.HasAlbumTags) p += 1;
        return p;
    }
}
