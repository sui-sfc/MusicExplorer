using System.Collections.Concurrent;
using System.IO.Enumeration;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Infrastructure;

public sealed record ScannedTrack(
    string FullPath,
    long FileSize,
    DateTime CreatedAt,
    DateTime ModifiedAt,
    IReadOnlyList<CompanionFile> TrackSidecars,
    IReadOnlyList<CompanionFile> AlbumCompanions);

public sealed record ScanOptions(
    bool IncludeLyricsSidecars = true,
    bool IncludeAlbumCompanions = true,
    bool IncludeAllFolderImages = false,
    IReadOnlyCollection<string>? ExcludedDirectories = null);

public interface IFileScanner
{
    Task<IReadOnlyList<ScannedTrack>> ScanAsync(
        string rootDirectory,
        ScanOptions options,
        IProgress<int>? foundCount = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 対応オーディオファイルおよび付属ファイル（歌詞サイドカー・ジャケット・CUE・リッピングログ・ブックレット等）を
/// 高速並列スキャンで列挙する。
/// </summary>
public sealed class FileScanner : IFileScanner
{
    private readonly record struct DirEntry(
        string FullPath,
        string Name,
        bool IsDirectory,
        long Length,
        DateTime CreatedAt,
        DateTime ModifiedAt);

    public Task<IReadOnlyList<ScannedTrack>> ScanAsync(
        string rootDirectory,
        ScanOptions options,
        IProgress<int>? foundCount = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(rootDirectory))
            throw new DirectoryNotFoundException($"入力フォルダが見つかりません: {rootDirectory}");

        return Task.Run<IReadOnlyList<ScannedTrack>>(() =>
        {
            var excluded = new HashSet<string>(
                (options.ExcludedDirectories ?? [])
                    .Where(d => !string.IsNullOrWhiteSpace(d))
                    .Select(PathUtil.NormalizeDirectory),
                PathUtil.Comparer);

            var rootPath = PathUtil.NormalizeDirectory(rootDirectory);
            if (excluded.Contains(rootPath)) return [];

            var results = new ConcurrentBag<ScannedTrack>();
            var pending = new ConcurrentQueue<(string Path, bool IsRoot)>();
            pending.Enqueue((rootPath, true));

            int activeWorkers = 0;
            int found = 0;
            int maxWorkers = Math.Clamp(Environment.ProcessorCount, 2, 8);
            using var signal = new ManualResetEventSlim(false);
            Exception? fatal = null;

            void Worker()
            {
                try
                {
                    while (true)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Interlocked.Increment(ref activeWorkers);
                        if (!pending.TryDequeue(out var item))
                        {
                            if (Interlocked.Decrement(ref activeWorkers) == 0 && pending.IsEmpty)
                            {
                                signal.Set();
                                break;
                            }
                            signal.Reset();
                            if (!pending.IsEmpty || Volatile.Read(ref activeWorkers) == 0) continue;
                            signal.Wait(50, cancellationToken);
                            continue;
                        }

                        try
                        {
                            int added = ScanOneDirectory(item.Path, options, excluded, results, pending, cancellationToken);
                            if (added > 0)
                            {
                                var total = Interlocked.Add(ref found, added);
                                foundCount?.Report(total);
                            }
                            if (!pending.IsEmpty) signal.Set();
                        }
                        finally
                        {
                            if (Interlocked.Decrement(ref activeWorkers) == 0 && pending.IsEmpty)
                                signal.Set();
                        }
                    }
                }
                catch (Exception ex)
                {
                    Interlocked.CompareExchange(ref fatal, ex, null);
                    signal.Set();
                }
            }

            if (pending.TryDequeue(out var root))
            {
                int added = ScanOneDirectory(root.Path, options, excluded, results, pending, cancellationToken);
                if (added > 0)
                {
                    found = added;
                    foundCount?.Report(found);
                }
            }

            if (!pending.IsEmpty)
            {
                int workerCount = Math.Min(maxWorkers, Math.Max(1, pending.Count));
                if (workerCount == 1)
                {
                    Worker();
                }
                else
                {
                    var tasks = Enumerable.Range(0, workerCount).Select(_ => Task.Run(Worker, CancellationToken.None)).ToArray();
                    Task.WaitAll(tasks);
                }
            }

            if (fatal != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(fatal);

            var sorted = results.ToList();
            sorted.Sort((a, b) => string.Compare(a.FullPath, b.FullPath, StringComparison.OrdinalIgnoreCase));
            return sorted;
        }, cancellationToken);
    }

    private static int ScanOneDirectory(
        string dirPath,
        ScanOptions options,
        HashSet<string> excluded,
        ConcurrentBag<ScannedTrack> results,
        ConcurrentQueue<(string Path, bool IsRoot)> pending,
        CancellationToken cancellationToken)
    {
        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
        };

        var audio = new List<DirEntry>();
        var lyricsCandidates = new List<DirEntry>();
        var otherFiles = new List<DirEntry>();

        try
        {
            var enumerable = new FileSystemEnumerable<DirEntry>(
                dirPath,
                (ref FileSystemEntry entry) => new DirEntry(
                    entry.ToFullPath(),
                    entry.FileName.ToString(),
                    entry.IsDirectory,
                    entry.IsDirectory ? 0 : entry.Length,
                    entry.CreationTimeUtc.LocalDateTime,
                    entry.LastWriteTimeUtc.LocalDateTime),
                enumOptions)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                {
                    if (entry.IsDirectory) return true;
                    var ext = Path.GetExtension(entry.FileName);
                    if (AudioFormats.IsSupportedAudioExtension(ext)) return true;
                    if (options.IncludeLyricsSidecars && AudioFormats.IsLyricsExtension(ext)) return true;
                    if (options.IncludeAlbumCompanions)
                    {
                        var fileName = entry.FileName.ToString();
                        if (AudioFormats.ClassifyAlbumCompanion(fileName, options.IncludeAllFolderImages) != null)
                            return true;
                    }
                    return false;
                },
            };

            foreach (var entry in enumerable)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.IsDirectory)
                {
                    var norm = PathUtil.NormalizeDirectory(entry.FullPath);
                    if (!excluded.Contains(norm))
                        pending.Enqueue((norm, false));
                }
                else
                {
                    var ext = Path.GetExtension(entry.Name.AsSpan());
                    if (AudioFormats.IsSupportedAudioExtension(ext))
                        audio.Add(entry);
                    else if (options.IncludeLyricsSidecars && AudioFormats.IsLyricsExtension(ext))
                        lyricsCandidates.Add(entry);
                    else
                        otherFiles.Add(entry);
                }
            }
        }
        catch (UnauthorizedAccessException) { return 0; }
        catch (IOException) { return 0; }

        if (audio.Count == 0) return 0;

        // 1. トラック単位の歌詞サイドカーをマッチング（例: 01_Song.lrc / 01_Song.flac.lrc / 01_Song.txt）
        var sidecarsByTrack = new Dictionary<string, List<CompanionFile>>(PathUtil.Comparer);
        var claimedLyrics = new HashSet<string>(PathUtil.Comparer);

        if (options.IncludeLyricsSidecars && lyricsCandidates.Count > 0)
        {
            var lyricsByName = new Dictionary<string, DirEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var lc in lyricsCandidates)
                lyricsByName.TryAdd(lc.Name, lc);

            // 拡張子の優先順位: .lrc, .krc, .srt, .vtt, .txt
            string[] lyricExts = [".lrc", ".krc", ".srt", ".vtt", ".txt"];

            // ロスレス/DSD を優先してベース名一致を割り当てる（同名 FLAC + MP3 混在時）
            var orderedAudio = audio
                .OrderBy(a => AudioFormats.IsAlwaysLossyExtension(a.Name) ? 1 : 0)
                .ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var track in orderedAudio)
            {
                var stem = Path.GetFileNameWithoutExtension(track.Name);
                List<CompanionFile>? matched = null;

                foreach (var lext in lyricExts)
                {
                    // 二重拡張子形式（例: 01_Song.flac.lrc）
                    if (lyricsByName.TryGetValue(track.Name + lext, out var exact) && claimedLyrics.Add(exact.FullPath))
                    {
                        matched ??= [];
                        matched.Add(new CompanionFile(exact.FullPath, CompanionKind.Lyrics, IsTrackLevel: true, exact.Length));
                    }
                    // 同ベース名形式（例: 01_Song.lrc）
                    if (lyricsByName.TryGetValue(stem + lext, out var byStem) && claimedLyrics.Add(byStem.FullPath))
                    {
                        matched ??= [];
                        matched.Add(new CompanionFile(byStem.FullPath, CompanionKind.Lyrics, IsTrackLevel: true, byStem.Length));
                    }
                }

                if (matched != null)
                    sidecarsByTrack[track.FullPath] = matched;
            }
        }

        // 2. アルバム付属ファイル（ジャケット画像 / .cue / .log / .accurip / .md5 / .pdf / info.txt / .m3u8 等）
        var albumCompanions = new List<CompanionFile>();
        if (options.IncludeAlbumCompanions)
        {
            // トラック歌詞にマッチしなかった .txt のうち info.txt / credits.txt 等をブックレットとして拾う
            foreach (var lc in lyricsCandidates)
            {
                if (claimedLyrics.Contains(lc.FullPath)) continue;
                var kind = AudioFormats.ClassifyAlbumCompanion(lc.Name, options.IncludeAllFolderImages);
                if (kind != null)
                    albumCompanions.Add(new CompanionFile(lc.FullPath, kind.Value, IsTrackLevel: false, lc.Length));
            }
            foreach (var other in otherFiles)
            {
                var kind = AudioFormats.ClassifyAlbumCompanion(other.Name, options.IncludeAllFolderImages);
                if (kind != null)
                    albumCompanions.Add(new CompanionFile(other.FullPath, kind.Value, IsTrackLevel: false, other.Length));
            }
            albumCompanions.Sort((a, b) => string.Compare(a.FileName, b.FileName, StringComparison.OrdinalIgnoreCase));
        }

        IReadOnlyList<CompanionFile> sharedAlbumList = albumCompanions.Count > 0 ? albumCompanions : [];

        foreach (var f in audio)
        {
            IReadOnlyList<CompanionFile> trackSidecars =
                sidecarsByTrack.TryGetValue(f.FullPath, out var list) ? list : [];
            results.Add(new ScannedTrack(
                f.FullPath, f.Length, f.CreatedAt, f.ModifiedAt,
                trackSidecars, sharedAlbumList));
        }

        return audio.Count;
    }
}
