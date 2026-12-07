using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

public sealed record DeviceTransferProgress(int Done, int Total, string CurrentFile, string Message);

public sealed record DeviceTransferResult(
    string RunId,
    int CopiedTracks,
    int CopiedCompanions,
    int Skipped,
    int Failed,
    IReadOnlyList<LogEntry> Log);

/// <summary>
/// オーディオプレイヤー（内蔵ストレージ＋microSD 等の複数ストレージ）と PC ライブラリを比較し、
/// 転送状況の集約・内蔵ストレージからの PC/microSD コピー・PC からの転送を行うサービス。
/// </summary>
public sealed class PlayerSyncService
{
    private readonly IPathResolver _pathResolver;
    private readonly OperationJournal? _journal;
    private readonly ICoverArtOptimizer _coverArtOptimizer;

    public PlayerSyncService(IPathResolver pathResolver, OperationJournal? journal = null, ICoverArtOptimizer? coverArtOptimizer = null)
    {
        _pathResolver = pathResolver;
        _journal = journal;
        _coverArtOptimizer = coverArtOptimizer ?? new NullCoverArtOptimizer();
    }

    /// <summary>
    /// 指定された複数ストレージ（例: 内蔵 + microSD）をまとめてスキャンし、
    /// PC ライブラリとの突合結果（転送済み / タグ更新あり / 未転送 / 複数ストレージ重複 / プレイヤーのみ）を構築する。
    /// </summary>
    public async Task<PlayerComparisonSummary> CompareAsync(
        IReadOnlyList<LibraryTrack> libraryTracks,
        IReadOnlyList<IDeviceStorage> storages,
        string? libraryRootDirectory = null,
        IProgress<string>? statusProgress = null,
        CancellationToken cancellationToken = default,
        IReadOnlySet<string>? recentlyEditedPaths = null)
    {
        var scannedStorages = new List<DeviceStorageInfo>();
        var trackCountByStorage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var allDeviceFiles = new List<DeviceTrackFile>();

        foreach (var storage in storages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            statusProgress?.Report($"{storage.Info.DeviceName} / {storage.Info.StorageName} をスキャンしています...");
            var countProgress = new Progress<int>(n =>
                statusProgress?.Report($"{storage.Info.StorageName} をスキャン中... {n:N0} 曲"));

            var files = await storage.ScanTracksAsync(countProgress, cancellationToken).ConfigureAwait(false);
            scannedStorages.Add(storage.Info);
            trackCountByStorage[storage.Info.Id] = files.Count;
            allDeviceFiles.AddRange(files);
        }

        statusProgress?.Report("ライブラリとプレイヤーの曲を照合しています...");
        return BuildComparison(libraryTracks, scannedStorages, trackCountByStorage, allDeviceFiles, libraryRootDirectory, recentlyEditedPaths);
    }

    /// <summary>
    /// 前回スキャンしたプレイヤー側ファイル一覧を再利用して、最新の PC ライブラリと即座に再照合する
    /// （タグ編集直後に USB/MTP を再スキャンせずに「タグ更新あり」を反映するため）。
    /// </summary>
    public static PlayerComparisonSummary RecompareFromCache(
        IReadOnlyList<LibraryTrack> libraryTracks,
        PlayerComparisonSummary previousSummary,
        string? libraryRootDirectory = null,
        IReadOnlySet<string>? recentlyEditedPaths = null) =>
        BuildComparison(
            libraryTracks,
            previousSummary.ScannedStorages,
            previousSummary.TrackCountByStorage,
            previousSummary.AllDeviceFiles,
            libraryRootDirectory,
            recentlyEditedPaths);

    /// <summary>
    /// 転送などで変わったファイルだけを前回のスキャン結果へ反映して照合し直す
    /// （プレイヤー全体の再スキャンは起動時・接続時と手動のときだけ行う）。
    /// </summary>
    public static PlayerComparisonSummary RecompareWithChanges(
        IReadOnlyList<LibraryTrack> libraryTracks,
        PlayerComparisonSummary previousSummary,
        DeviceFileChanges changes,
        string? libraryRootDirectory = null,
        IReadOnlySet<string>? recentlyEditedPaths = null)
    {
        var files = changes.ApplyTo(previousSummary.AllDeviceFiles);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in previousSummary.ScannedStorages) counts[s.Id] = 0;
        foreach (var f in files)
            counts[f.StorageId] = counts.TryGetValue(f.StorageId, out var n) ? n + 1 : 1;
        return BuildComparison(libraryTracks, previousSummary.ScannedStorages, counts, files, libraryRootDirectory, recentlyEditedPaths);
    }

    internal static PlayerComparisonSummary BuildComparison(
        IReadOnlyList<LibraryTrack> libraryTracks,
        IReadOnlyList<DeviceStorageInfo> scannedStorages,
        IReadOnlyDictionary<string, int> trackCountByStorage,
        IReadOnlyList<DeviceTrackFile> allDeviceFiles,
        string? libraryRootDirectory = null,
        IReadOnlySet<string>? recentlyEditedPaths = null)
    {
        var storageConnById = scannedStorages.ToDictionary(s => s.Id, s => s.Connection, StringComparer.OrdinalIgnoreCase);

        // インデックス1: 正規化相対パス + ファイルサイズ
        var byRelAndSize = new Dictionary<(string RelNorm, long Size), List<DeviceTrackFile>>();
        // インデックス2: 小文字ファイル名 + ファイルサイズ（フォルダ構成が少し違っても正確に一致させる）
        var byNameAndSize = new Dictionary<(string NameLower, long Size), List<DeviceTrackFile>>();
        // インデックス3: サイズ変化時（タグ編集後）の検出用インデックス
        var byRelOnly = new Dictionary<string, List<DeviceTrackFile>>(StringComparer.Ordinal);
        var byParentAndName = new Dictionary<(string ParentLower, string NameLower), List<DeviceTrackFile>>();

        foreach (var df in allDeviceFiles)
        {
            var relNorm = NormalizeRelative(df.RelativePath);
            var nameLower = df.FileName.ToLowerInvariant();
            var parentLower = ExtractParentFolderLower(relNorm);

            AddToBucket(byRelAndSize, (relNorm, df.FileSize), df);
            AddToBucket(byNameAndSize, (nameLower, df.FileSize), df);
            AddToBucket(byRelOnly, relNorm, df);
            if (!string.IsNullOrEmpty(parentLower))
                AddToBucket(byParentAndName, (parentLower, nameLower), df);
        }

        string? normLibRoot = !string.IsNullOrWhiteSpace(libraryRootDirectory)
            ? PathUtil.NormalizeDirectory(libraryRootDirectory)
            : null;

        // PC ライブラリ側の相対パス・アルバムフォルダ+ファイル名の重複カウント（ユニーク判定用）
        var libRelCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var libParentNameCount = new Dictionary<(string ParentLower, string NameLower), int>();
        var liveStats = new (long Size, DateTime ModifiedAt, string? RelNorm, string ParentLower, string NameLower)[libraryTracks.Count];

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var (size, mtime) = GetLiveFileStats(track);
            string? relNorm = normLibRoot != null && PathUtil.IsSameOrUnder(track.CurrentPath, normLibRoot)
                ? NormalizeRelative(Path.GetRelativePath(normLibRoot, track.CurrentPath))
                : null;
            var nameLower = track.FileName.ToLowerInvariant();
            var parentLower = !string.IsNullOrEmpty(relNorm)
                ? ExtractParentFolderLower(relNorm)
                : ExtractParentFolderLower(track.CurrentPath.Replace('\\', '/'));

            liveStats[i] = (size, mtime, relNorm, parentLower, nameLower);
            if (relNorm != null)
                libRelCount[relNorm] = libRelCount.GetValueOrDefault(relNorm) + 1;
            if (!string.IsNullOrEmpty(parentLower))
                libParentNameCount[(parentLower, nameLower)] = libParentNameCount.GetValueOrDefault((parentLower, nameLower)) + 1;
        }

        var matchedDevicePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var perTrackMatches = new List<DeviceTrackFile>[libraryTracks.Count];
        var perTrackOutdated = new List<DeviceTrackFile>[libraryTracks.Count];
        var perTrackSeenKeys = new HashSet<string>[libraryTracks.Count];

        // Pass 1: 完全一致（相対パス+サイズ、またはファイル名+サイズ）を先に確定
        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var st = liveStats[i];
            var matches = perTrackMatches[i] = [];
            var outdated = perTrackOutdated[i] = [];
            var seen = perTrackSeenKeys[i] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            if (st.RelNorm != null && byRelAndSize.TryGetValue((st.RelNorm, st.Size), out var relHits))
            {
                foreach (var hit in relHits)
                {
                    if (seen.Add(DeviceFileKey(hit)))
                        matches.Add(hit);
                }
            }

            if (byNameAndSize.TryGetValue((st.NameLower, st.Size), out var nameHits))
            {
                foreach (var hit in nameHits)
                {
                    if (seen.Add(DeviceFileKey(hit)))
                        matches.Add(hit);
                }
            }

            bool isRecentlyEdited = recentlyEditedPaths != null && recentlyEditedPaths.Contains(track.CurrentPath);
            foreach (var m in matches)
            {
                matchedDevicePaths.Add(DeviceFileKey(m));
                var conn = storageConnById.GetValueOrDefault(m.StorageId, DeviceConnectionKind.FileSystem);
                bool mtimeOutdated = conn == DeviceConnectionKind.FileSystem
                    && IsPcNewerThanDevice(st.ModifiedAt, m.ModifiedAt);
                if (mtimeOutdated || isRecentlyEdited)
                    outdated.Add(m);
            }
        }

        // Pass 2: タグ編集等でファイルサイズが変わった曲を、まだどの曲とも一致していないプレイヤー側ファイルと突合する。
        // ここで一致させたファイルは「タグ更新を同期」で置き換えられるため、別の曲を取り違えないよう厳しく絞る:
        //   - 1 曲につき 1 ストレージ 1 ファイルまで
        //   - 候補がストレージ内に 1 件だけのときに限る（PC 側でも 1 件だけであること）
        //   - 「Disc 1/01.flac」のような汎用名はアルバムフォルダ名まで含めて比べる
        //   - ファイル名だけでの一致はしない（同名の別の曲を取り違えるため）
        //   - ファイルシステム接続では、プレイヤー側のほうが新しいファイルは対象外
        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var st = liveStats[i];
            var matches = perTrackMatches[i];
            var outdated = perTrackOutdated[i];
            var seen = perTrackSeenKeys[i];
            var matchedStorages = matches.Select(m => m.StorageId).ToHashSet(StringComparer.OrdinalIgnoreCase);

            void TryClaimOutdated(IEnumerable<DeviceTrackFile> candidates)
            {
                foreach (var group in candidates.GroupBy(c => c.StorageId, StringComparer.OrdinalIgnoreCase))
                {
                    if (matchedStorages.Contains(group.Key)) continue;
                    var list = group.ToList();
                    if (list.Count != 1) continue; // 同じストレージに候補が複数 → どれか判断できないので一致させない
                    var hit = list[0];
                    var key = DeviceFileKey(hit);
                    if (matchedDevicePaths.Contains(key)) continue;
                    if (IsDeviceNewerThanPc(hit, st.ModifiedAt, storageConnById)) continue;
                    if (!seen.Add(key)) continue;
                    matches.Add(hit);
                    outdated.Add(hit);
                    matchedDevicePaths.Add(key);
                    matchedStorages.Add(hit.StorageId);
                }
            }

            // 2.1 正規化相対パス一致（サイズ違い）
            if (st.RelNorm != null && libRelCount.GetValueOrDefault(st.RelNorm) == 1
                && byRelOnly.TryGetValue(st.RelNorm, out var relCandidates))
                TryClaimOutdated(relCandidates);

            // 2.2 アルバムフォルダ名 + ファイル名一致（ライブラリルート未指定やアーティスト階層差にも対応）
            if (!string.IsNullOrEmpty(st.ParentLower)
                && libParentNameCount.GetValueOrDefault((st.ParentLower, st.NameLower)) == 1
                && byParentAndName.TryGetValue((st.ParentLower, st.NameLower), out var parentCandidates))
            {
                TryClaimOutdated(parentCandidates);
            }
        }

        var presenceByPath = new Dictionary<string, DevicePresence>(PathUtil.Comparer);
        var presenceByNameAndSize = new Dictionary<(string, long), DevicePresence>();
        var items = new List<PlayerComparisonItem>(libraryTracks.Count);

        int transferred = 0, needsUpdate = 0, notTransferred = 0, duplicatedAcross = 0;

        for (int i = 0; i < libraryTracks.Count; i++)
        {
            var track = libraryTracks[i];
            var st = liveStats[i];
            var matches = perTrackMatches[i];
            var outdated = perTrackOutdated[i];

            var presence = matches.Count > 0
                ? new DevicePresence(matches, outdatedMatches: outdated)
                : DevicePresence.Empty;
            presenceByPath[track.CurrentPath] = presence;
            if (presence.IsTransferred)
            {
                presenceByNameAndSize[(st.NameLower, st.Size)] = presence;
                if (track.Asset.FileSize != st.Size)
                    presenceByNameAndSize[(st.NameLower, track.Asset.FileSize)] = presence;
            }

            var status = presence.SyncStatus;
            if (status == DeviceSyncStatus.NotTransferred) notTransferred++;
            else
            {
                transferred++;
                if (presence.NeedsUpdate) needsUpdate++;
                if (presence.IsDuplicatedAcrossStorages) duplicatedAcross++;
            }

            items.Add(new PlayerComparisonItem(status, track, presence, DeviceOnlyFile: null));
        }

        // ファイル一覧タブの照合用: PC ライブラリ未登録でもデバイス上にある (fileName, size) を保持
        foreach (var (key, list) in byNameAndSize)
        {
            if (!presenceByNameAndSize.ContainsKey(key))
                presenceByNameAndSize[key] = new DevicePresence(list);
        }

        // プレイヤーにのみ存在する曲（内蔵ストレージ等からの取り込み候補）
        int deviceOnly = 0;
        foreach (var df in allDeviceFiles)
        {
            if (matchedDevicePaths.Contains(DeviceFileKey(df))) continue;
            deviceOnly++;
            var presence = new DevicePresence([df]);
            items.Add(new PlayerComparisonItem(DeviceSyncStatus.DeviceOnly, LibraryTrack: null, presence, DeviceOnlyFile: df));
        }

        return new PlayerComparisonSummary
        {
            ScannedStorages               = scannedStorages,
            TrackCountByStorage           = trackCountByStorage,
            AllDeviceFiles                = allDeviceFiles,
            Items                         = items,
            PresenceByLibraryPath         = presenceByPath,
            PresenceByFileNameAndSize     = presenceByNameAndSize,
            TotalLibraryTracks            = libraryTracks.Count,
            TransferredCount              = transferred,
            NeedsUpdateCount              = needsUpdate,
            NotTransferredCount           = notTransferred,
            DuplicatedAcrossStoragesCount = duplicatedAcross,
            DeviceOnlyCount               = deviceOnly,
            TotalDeviceTracks             = allDeviceFiles.Count,
        };
    }

    private static string DeviceFileKey(DeviceTrackFile df) => df.StorageId + "|" + df.FullPath;

    private static void AddToBucket<TKey>(Dictionary<TKey, List<DeviceTrackFile>> map, TKey key, DeviceTrackFile df)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
            map[key] = list = [];
        list.Add(df);
    }

    private static (long Size, DateTime ModifiedAt) GetLiveFileStats(LibraryTrack track)
    {
        if (track.Exists && !string.IsNullOrEmpty(track.CurrentPath))
        {
            try
            {
                var fi = new FileInfo(track.CurrentPath);
                if (fi.Exists)
                    return (fi.Length, fi.LastWriteTime);
            }
            catch { }
        }
        return (track.Asset.FileSize, track.Asset.FileModifiedAt);
    }

    private static bool IsPcNewerThanDevice(DateTime pcModified, DateTime? deviceModified)
    {
        if (pcModified == default || !deviceModified.HasValue || deviceModified.Value == default)
            return false;
        // FAT32 の 2 秒丸め誤差を避けるため 3 秒以上の差があるときのみ更新とみなす
        return ToUtcSafe(pcModified) > ToUtcSafe(deviceModified.Value).AddSeconds(3);
    }

    private static DateTime ToUtcSafe(DateTime dt) => dt.Kind switch
    {
        DateTimeKind.Utc   => dt,
        DateTimeKind.Local => dt.ToUniversalTime(),
        _ => DateTime.SpecifyKind(dt, DateTimeKind.Local).ToUniversalTime(),
    };

    /// <summary>
    /// 曲のアルバムフォルダ名（小文字）。「Disc 1」などディスク別フォルダの場合は「album/disc 1」のように 1 つ上も含める
    /// （汎用的なフォルダ名だけで別アルバムの曲と取り違えないため）。
    /// </summary>
    private static string ExtractParentFolderLower(string normalizedPath)
    {
        var slash = normalizedPath.LastIndexOf('/');
        if (slash <= 0) return string.Empty;
        var prev = normalizedPath.LastIndexOf('/', slash - 1);
        var parent = normalizedPath[(prev + 1)..slash];
        if (LibraryService.IsDiscFolderName(parent))
        {
            if (prev <= 0) return string.Empty;
            var prev2 = normalizedPath.LastIndexOf('/', prev - 1);
            parent = normalizedPath[(prev2 + 1)..slash];
        }
        return parent.ToLowerInvariant();
    }

    /// <summary>ファイルシステム接続で、プレイヤー側のファイルのほうが PC 側より新しいか（その場合は PC の古い版とはみなさない）</summary>
    private static bool IsDeviceNewerThanPc(
        DeviceTrackFile df, DateTime pcModified, IReadOnlyDictionary<string, DeviceConnectionKind> connById)
    {
        if (connById.GetValueOrDefault(df.StorageId, DeviceConnectionKind.FileSystem) != DeviceConnectionKind.FileSystem)
            return false;
        return df.ModifiedAt.HasValue && IsPcNewerThanDevice(df.ModifiedAt.Value, pcModified);
    }

    /// <summary>
    /// プレイヤーのストレージ（例: 内蔵ストレージ）から PC の指定フォルダへ楽曲（＋歌詞・ジャケット付属ファイル）をコピーまたは直接移動する。
    /// moveSource = true のときは転送成功後にプレイヤー側の元ファイルを削除する（同一ボリュームなら File.Move で一瞬）。
    /// </summary>
    public async Task<DeviceTransferResult> CopyFromStorageToPcAsync(
        IDeviceStorage sourceStorage,
        IReadOnlyList<DeviceTrackFile> tracks,
        string localDestinationDirectory,
        bool includeCompanions = true,
        bool verifyCopies = true,
        IProgress<DeviceTransferProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool moveSource = false,
        bool fastDirectMove = false,
        DeviceFileChanges? changes = null)
    {
        var runId = Guid.NewGuid().ToString("N");
        var log = new List<LogEntry>();
        int copiedTracks = 0, copiedCompanions = 0, skipped = 0, failed = 0;
        var copiedCompanionSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileOp = new FileOperator();
        bool effectiveVerify = !fastDirectMove && verifyCopies;
        var actionLabel = moveSource ? "直接移動" : "取り込み";

        Directory.CreateDirectory(localDestinationDirectory);
        log.Add(LogEntry.Info($"{actionLabel}開始: {sourceStorage.Info.DeviceName} ({sourceStorage.Info.StorageName}) → {localDestinationDirectory}（{tracks.Count:N0} 曲{(fastDirectMove ? " / 高速モード" : "")}）"));

        for (int i = 0; i < tracks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var t = tracks[i];
            progress?.Report(new DeviceTransferProgress(i, tracks.Count, t.FileName,
                $"{(moveSource ? "移動" : "コピー")}中... {i:N0}/{tracks.Count:N0} ({t.FileName})"));

            var relClean = SanitizeRelativePath(t.RelativePath, t.FileName);
            var destPath = Path.Combine(localDestinationDirectory, relClean);

            try
            {
                FileOpResult r;
                if (moveSource && sourceStorage.Info.Connection == DeviceConnectionKind.FileSystem && File.Exists(t.FullPath))
                {
                    // ファイルシステム同士なら FileOperator.MoveAsync（同一ボリュームは File.Move でゼロコピー即完了！）
                    r = await fileOp.MoveAsync(t.FullPath, destPath, effectiveVerify, knownSourceHash: null, cancellationToken, fastCrossVolume: fastDirectMove)
                        .ConfigureAwait(false);
                    if (r.Outcome == FileOpOutcome.Done)
                    {
                        copiedTracks++;
                        _journal?.Record(runId, OperationKind.Move, t.FullPath, r.Path, r.Hash, t.FileSize);
                        changes?.Removed(t.StorageId, t.FullPath);
                        log.Add(LogEntry.Ok($"移動: {t.RelativePath} → {r.Path}"));
                    }
                    else
                    {
                        skipped++;
                        log.Add(LogEntry.Info($"スキップ（PC 側に同一ファイルあり）: {t.RelativePath}"));
                    }
                }
                else
                {
                    r = await sourceStorage.CopyFromDeviceAsync(t.FullPath, destPath, effectiveVerify, cancellationToken)
                        .ConfigureAwait(false);
                    if (r.Outcome == FileOpOutcome.Done)
                    {
                        copiedTracks++;
                        _journal?.Record(runId, OperationKind.Copy, t.FullPath, r.Path, r.Hash, t.FileSize);
                        if (moveSource && File.Exists(r.Path) && new FileInfo(r.Path).Length == t.FileSize)
                        {
                            await sourceStorage.DeleteFromDeviceAsync(t.FullPath, cancellationToken).ConfigureAwait(false);
                            changes?.Removed(t.StorageId, t.FullPath);
                            log.Add(LogEntry.Ok($"移動: {t.RelativePath} → {r.Path}"));
                        }
                        else
                        {
                            log.Add(LogEntry.Ok($"コピー: {t.RelativePath} → {r.Path}"));
                        }
                    }
                    else
                    {
                        skipped++;
                        log.Add(LogEntry.Info($"スキップ（PC 側に同一ファイルあり）: {t.RelativePath}"));
                    }
                }

                if (includeCompanions && t.CompanionPaths.Count > 0)
                {
                    var destDir = Path.GetDirectoryName(r.Path)!;
                    foreach (var compPath in t.CompanionPaths)
                    {
                        var compName = Path.GetFileName(compPath);
                        var compKey = destDir + "|" + compName;
                        if (!copiedCompanionSet.Add(compKey)) continue;
                        var compDest = Path.Combine(destDir, compName);
                        bool isTrackLyrics = AudioFormats.IsLyricsExtension(Path.GetExtension(compName.AsSpan()));
                        try
                        {
                            if (moveSource && isTrackLyrics && sourceStorage.Info.Connection == DeviceConnectionKind.FileSystem && File.Exists(compPath))
                            {
                                var cSize = new FileInfo(compPath).Length;
                                var cr = await fileOp.MoveAsync(compPath, compDest, effectiveVerify, null, cancellationToken, fastCrossVolume: fastDirectMove)
                                    .ConfigureAwait(false);
                                if (cr.Outcome == FileOpOutcome.Done)
                                {
                                    copiedCompanions++;
                                    _journal?.Record(runId, OperationKind.Move, compPath, cr.Path, cr.Hash, cSize);
                                }
                            }
                            else
                            {
                                var cr = await sourceStorage.CopyFromDeviceAsync(compPath, compDest, effectiveVerify, cancellationToken)
                                    .ConfigureAwait(false);
                                if (cr.Outcome == FileOpOutcome.Done)
                                {
                                    copiedCompanions++;
                                    var cSize = File.Exists(cr.Path) ? new FileInfo(cr.Path).Length : 0;
                                    _journal?.Record(runId, OperationKind.Copy, compPath, cr.Path, cr.Hash, cSize);
                                    if (moveSource && isTrackLyrics)
                                        await sourceStorage.DeleteFromDeviceAsync(compPath, cancellationToken).ConfigureAwait(false);
                                }
                            }
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            log.Add(LogEntry.Warn($"付属ファイルを{(moveSource && isTrackLyrics ? "移動" : "コピー")}できませんでした: {compName} - {ex.Message}"));
                        }
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                log.Add(LogEntry.Error($"{(moveSource ? "移動" : "コピー")}失敗: {t.RelativePath} - {ex.Message}"));
            }
        }

        progress?.Report(new DeviceTransferProgress(tracks.Count, tracks.Count, "", $"{actionLabel}完了"));
        log.Add(LogEntry.Ok($"{actionLabel}完了: 楽曲 {copiedTracks:N0} / 付属 {copiedCompanions:N0} / スキップ {skipped:N0} / エラー {failed:N0}"));
        return new DeviceTransferResult(runId, copiedTracks, copiedCompanions, skipped, failed, log);
    }

    /// <summary>
    /// プレイヤー内の別ストレージ間コピー／直接移動（例: 内蔵ストレージ → microSD）。
    /// moveSource = true のときは転送成功後にコピー元ストレージのファイルを削除する。
    /// </summary>
    public async Task<DeviceTransferResult> CopyBetweenStoragesAsync(
        IDeviceStorage sourceStorage,
        IDeviceStorage targetStorage,
        IReadOnlyList<DeviceTrackFile> tracks,
        bool includeCompanions = true,
        bool verifyCopies = true,
        IProgress<DeviceTransferProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool moveSource = false,
        bool fastDirectMove = false,
        DeviceFileChanges? changes = null)
    {
        var runId = Guid.NewGuid().ToString("N");
        var log = new List<LogEntry>();
        int copiedTracks = 0, copiedCompanions = 0, skipped = 0, failed = 0;
        var copiedCompanionSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool effectiveVerify = !fastDirectMove && verifyCopies;
        var verb = moveSource ? "移動" : "コピー";

        log.Add(LogEntry.Info($"ストレージ間{verb}開始: {sourceStorage.Info.StorageName} → {targetStorage.Info.StorageName}（{tracks.Count:N0} 曲{(fastDirectMove ? " / 高速モード" : "")}）"));

        string? stagingDir = sourceStorage.Info.Connection == DeviceConnectionKind.Mtp
            ? Path.Combine(Path.GetTempPath(), "MusicExplorerStaging_" + runId[..8])
            : null;

        try
        {
            if (stagingDir != null) Directory.CreateDirectory(stagingDir);

            for (int i = 0; i < tracks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var t = tracks[i];
                progress?.Report(new DeviceTransferProgress(i, tracks.Count, t.FileName,
                    $"{sourceStorage.Info.DisplayLabel} → {targetStorage.Info.DisplayLabel} {verb}中... {i:N0}/{tracks.Count:N0}"));

                var relClean = SanitizeRelativePath(t.RelativePath, t.FileName);
                try
                {
                    string localSource = t.FullPath;
                    if (stagingDir != null)
                    {
                        var staged = Path.Combine(stagingDir, Guid.NewGuid().ToString("N") + "_" + t.FileName);
                        await sourceStorage.CopyFromDeviceAsync(t.FullPath, staged, verifyCopies: effectiveVerify, cancellationToken).ConfigureAwait(false);
                        if (t.FileSize > 0 && (!File.Exists(staged) || new FileInfo(staged).Length != t.FileSize))
                            throw new IOException($"プレイヤーからの一時読み込みサイズが一致しません: {t.RelativePath}");
                        localSource = staged;
                    }

                    try
                    {
                        var r = await targetStorage.CopyToDeviceAsync(localSource, relClean, effectiveVerify, cancellationToken).ConfigureAwait(false);
                        changes?.Added(DeviceFileChanges.Describe(targetStorage.Info, r.Path, Path.GetDirectoryName(relClean) ?? "", t.FileSize,
                            includeCompanions ? CompanionsBeside(r.Path, t.CompanionPaths) : null));
                        if (r.Outcome == FileOpOutcome.Done)
                        {
                            copiedTracks++;
                            if (targetStorage.Info.Connection == DeviceConnectionKind.FileSystem)
                                _journal?.Record(runId, OperationKind.Copy, t.FullPath, r.Path, r.Hash, t.FileSize);
                            if (moveSource)
                            {
                                await sourceStorage.DeleteFromDeviceAsync(t.FullPath, cancellationToken).ConfigureAwait(false);
                                changes?.Removed(t.StorageId, t.FullPath);
                            }
                            log.Add(LogEntry.Ok($"{verb}: {relClean}"));
                        }
                        else
                        {
                            skipped++;
                            log.Add(LogEntry.Info($"スキップ（転送先に同一ファイルあり）: {relClean}"));
                        }
                    }
                    finally
                    {
                        if (stagingDir != null && File.Exists(localSource))
                            try { File.Delete(localSource); } catch { }
                    }

                    if (includeCompanions && t.CompanionPaths.Count > 0)
                    {
                        var relDir = Path.GetDirectoryName(relClean) ?? "";
                        foreach (var compPath in t.CompanionPaths)
                        {
                            var compName = Path.GetFileName(compPath);
                            var compRel = string.IsNullOrEmpty(relDir) ? compName : Path.Combine(relDir, compName);
                            if (!copiedCompanionSet.Add(compRel)) continue;

                            bool isTrackLyrics = AudioFormats.IsLyricsExtension(Path.GetExtension(compName.AsSpan()));
                            string compLocal = compPath;
                            if (stagingDir != null)
                            {
                                var stagedComp = Path.Combine(stagingDir, Guid.NewGuid().ToString("N") + "_" + compName);
                                await sourceStorage.CopyFromDeviceAsync(compPath, stagedComp, verifyCopies: false, cancellationToken).ConfigureAwait(false);
                                compLocal = stagedComp;
                            }
                            try
                            {
                                var cr = await targetStorage.CopyToDeviceAsync(compLocal, compRel, effectiveVerify, cancellationToken).ConfigureAwait(false);
                                if (cr.Outcome == FileOpOutcome.Done)
                                {
                                    copiedCompanions++;
                                    if (moveSource && isTrackLyrics)
                                        await sourceStorage.DeleteFromDeviceAsync(compPath, cancellationToken).ConfigureAwait(false);
                                }
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                log.Add(LogEntry.Warn($"付属ファイルを{verb}できませんでした: {compName} - {ex.Message}"));
                            }
                            finally
                            {
                                if (stagingDir != null && File.Exists(compLocal))
                                    try { File.Delete(compLocal); } catch { }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    log.Add(LogEntry.Error($"{verb}失敗: {t.RelativePath} - {ex.Message}"));
                }
            }
        }
        finally
        {
            if (stagingDir != null && Directory.Exists(stagingDir))
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
        }

        progress?.Report(new DeviceTransferProgress(tracks.Count, tracks.Count, "", $"{verb}完了"));
        log.Add(LogEntry.Ok($"ストレージ間{verb}完了: 楽曲 {copiedTracks:N0} / 付属 {copiedCompanions:N0} / スキップ {skipped:N0} / エラー {failed:N0}"));
        return new DeviceTransferResult(runId, copiedTracks, copiedCompanions, skipped, failed, log);
    }

    /// <summary>
    /// PC ライブラリの楽曲（＋同じフォルダの歌詞・ジャケット）をプレイヤーの指定ストレージ（内蔵 / microSD）へ安全に転送する。
    /// optimizeArtworkForDap = true のとき、PC 原本はそのまま残しつつ、転送するジャケットだけ指定解像度以下のベースライン JPEG へ最適化する。
    /// </summary>
    public async Task<DeviceTransferResult> TransferLibraryToStorageAsync(
        IReadOnlyList<LibraryTrack> tracks,
        IDeviceStorage targetStorage,
        string? libraryRootDirectory = null,
        string folderTemplate = "{albumartist}/{year} - {album}/{disc_folder}",
        bool includeCompanions = true,
        bool verifyCopies = true,
        IProgress<DeviceTransferProgress>? progress = null,
        CancellationToken cancellationToken = default,
        bool optimizeArtworkForDap = false,
        int maxArtworkSizePx = 800,
        DeviceFileChanges? changes = null)
    {
        var runId = Guid.NewGuid().ToString("N");
        var log = new List<LogEntry>();
        int copiedTracks = 0, copiedCompanions = 0, skipped = 0, failed = 0;
        var transferredCovers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? normLibRoot = !string.IsNullOrWhiteSpace(libraryRootDirectory)
            ? PathUtil.NormalizeDirectory(libraryRootDirectory)
            : null;

        var optNote = optimizeArtworkForDap ? $" / DAP ジャケ最適化 <= {maxArtworkSizePx}px JPEG" : "";
        log.Add(LogEntry.Info($"転送開始: PC → {targetStorage.Info.DeviceName} ({targetStorage.Info.StorageName})（{tracks.Count:N0} 曲{optNote}）"));

        string? artTempDir = optimizeArtworkForDap
            ? Path.Combine(Path.GetTempPath(), "MusicExplorer_DapArt_" + Guid.NewGuid().ToString("N"))
            : null;
        if (artTempDir != null) Directory.CreateDirectory(artTempDir);

        try
        {
            for (int i = 0; i < tracks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var track = tracks[i];
                progress?.Report(new DeviceTransferProgress(i, tracks.Count, track.FileName,
                    $"転送中... {i:N0}/{tracks.Count:N0} ({track.FileName})"));

                if (!File.Exists(track.CurrentPath))
                {
                    failed++;
                    log.Add(LogEntry.Warn($"PC 側にファイルが見つかりません: {track.CurrentPath}"));
                    continue;
                }

                var relPath = ComputeDeviceRelativePath(track, normLibRoot, folderTemplate);
                try
                {
                    var r = await targetStorage.CopyToDeviceAsync(track.CurrentPath, relPath, verifyCopies, cancellationToken)
                        .ConfigureAwait(false);
                    // 画面の照合用に、転送先の曲ファイルを記録（付属ファイルは転送できたものを後から加える）
                    var deviceCompanions = new List<string>();
                    changes?.Added(DeviceFileChanges.Describe(targetStorage.Info, r.Path, Path.GetDirectoryName(relPath) ?? "",
                        track.Asset.FileSize, deviceCompanions));
                    if (r.Outcome == FileOpOutcome.Done)
                    {
                        copiedTracks++;
                        if (targetStorage.Info.Connection == DeviceConnectionKind.FileSystem)
                            _journal?.Record(runId, OperationKind.Copy, track.CurrentPath, r.Path, r.Hash, track.Asset.FileSize);
                        log.Add(LogEntry.Ok($"転送: {track.FileName} → {targetStorage.Info.DisplayLabel}/{relPath}"));
                    }
                    else
                    {
                        skipped++;
                        log.Add(LogEntry.Info($"スキップ（転送先に同一ファイルあり）: {relPath}"));
                    }

                    if (includeCompanions)
                    {
                        var relDir = Path.GetDirectoryName(relPath) ?? "";

                        // 歌詞ファイル（.lrc / .txt 等）
                        if (!string.IsNullOrEmpty(track.LyricsFilePath) && File.Exists(track.LyricsFilePath))
                        {
                            var lrcRel = string.IsNullOrEmpty(relDir)
                                ? Path.GetFileName(track.LyricsFilePath)
                                : Path.Combine(relDir, Path.GetFileName(track.LyricsFilePath));
                            try
                            {
                                var lr = await targetStorage.CopyToDeviceAsync(track.LyricsFilePath, lrcRel, verifyCopies, cancellationToken)
                                    .ConfigureAwait(false);
                                deviceCompanions.Add(lr.Path);
                                if (lr.Outcome == FileOpOutcome.Done) copiedCompanions++;
                            }
                            catch (OperationCanceledException) { throw; }
                            catch (Exception ex)
                            {
                                log.Add(LogEntry.Warn($"歌詞を転送できませんでした: {Path.GetFileName(track.LyricsFilePath)} - {ex.Message}"));
                            }
                        }

                        // アルバムジャケット（1 アルバムフォルダにつき 1 回。DAP 最適化オン時はベースライン JPEG に変換して転送）
                        if (!string.IsNullOrEmpty(track.CoverImagePath) && File.Exists(track.CoverImagePath))
                        {
                            var coverName = Path.GetFileName(track.CoverImagePath);
                            var coverKey = string.IsNullOrEmpty(relDir) ? coverName : Path.Combine(relDir, coverName);
                            if (transferredCovers.Add(coverKey))
                            {
                                string uploadSource = track.CoverImagePath;
                                string uploadRel = coverKey;
                                string? tempOptFile = null;

                                try
                                {
                                    if (optimizeArtworkForDap && artTempDir != null)
                                    {
                                        var rawBytes = await File.ReadAllBytesAsync(track.CoverImagePath, cancellationToken).ConfigureAwait(false);
                                        var optimized = _coverArtOptimizer.OptimizeToBaselineJpeg(rawBytes, maxArtworkSizePx);
                                        if (optimized != null)
                                        {
                                            var jpgName = Path.GetFileNameWithoutExtension(coverName) + ".jpg";
                                            tempOptFile = Path.Combine(artTempDir, Guid.NewGuid().ToString("N") + "_" + jpgName);
                                            await File.WriteAllBytesAsync(tempOptFile, optimized, cancellationToken).ConfigureAwait(false);
                                            uploadSource = tempOptFile;
                                            uploadRel = string.IsNullOrEmpty(relDir) ? jpgName : Path.Combine(relDir, jpgName);
                                        }
                                    }

                                    var cr = await targetStorage.CopyToDeviceAsync(uploadSource, uploadRel, verifyCopies, cancellationToken)
                                        .ConfigureAwait(false);
                                    deviceCompanions.Add(cr.Path);
                                    if (cr.Outcome == FileOpOutcome.Done) copiedCompanions++;
                                }
                                catch (OperationCanceledException) { throw; }
                                catch (Exception ex)
                                {
                                    log.Add(LogEntry.Warn($"ジャケットを転送できませんでした: {coverName} - {ex.Message}"));
                                }
                                finally
                                {
                                    if (tempOptFile != null && File.Exists(tempOptFile))
                                        try { File.Delete(tempOptFile); } catch { }
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    log.Add(LogEntry.Error($"転送失敗: {track.FileName} - {ex.Message}"));
                }
            }
        }
        finally
        {
            if (artTempDir != null && Directory.Exists(artTempDir))
                try { Directory.Delete(artTempDir, recursive: true); } catch { }
        }

        progress?.Report(new DeviceTransferProgress(tracks.Count, tracks.Count, "", "転送完了"));
        log.Add(LogEntry.Ok($"転送完了: 楽曲 {copiedTracks:N0} / 付属 {copiedCompanions:N0} / スキップ {skipped:N0} / エラー {failed:N0}"));
        return new DeviceTransferResult(runId, copiedTracks, copiedCompanions, skipped, failed, log);
    }

    /// <summary>
    /// PC 側でタグ等が編集された転送済み楽曲を、プレイヤー上の既存ファイルへ安全に上書き同期する
    /// （連番 _001 を作らず、各ストレージ上の実ファイル位置を直接置き換える）。
    /// </summary>
    public async Task<DeviceTransferResult> SyncUpdatedTracksAsync(
        IReadOnlyList<(LibraryTrack Track, IReadOnlyList<DeviceTrackFile> OutdatedTargets)> items,
        IReadOnlyDictionary<string, IDeviceStorage> storagesById,
        bool includeCompanions = true,
        bool verifyCopies = true,
        IProgress<DeviceTransferProgress>? progress = null,
        CancellationToken cancellationToken = default,
        DeviceFileChanges? changes = null)
    {
        var runId = Guid.NewGuid().ToString("N");
        var log = new List<LogEntry>();
        int updatedTracks = 0, updatedCompanions = 0, skipped = 0, failed = 0;

        var operations = new List<(LibraryTrack Track, DeviceTrackFile Target, IDeviceStorage Storage)>();
        foreach (var (track, targets) in items)
        {
            foreach (var target in targets)
            {
                if (storagesById.TryGetValue(target.StorageId, out var storage))
                    operations.Add((track, target, storage));
            }
        }

        log.Add(LogEntry.Info($"タグ更新同期開始: {operations.Count:N0} 件（対象 {items.Count:N0} 曲）"));

        for (int i = 0; i < operations.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (track, target, storage) = operations[i];
            progress?.Report(new DeviceTransferProgress(i, operations.Count, track.FileName,
                $"タグ同期中... {i:N0}/{operations.Count:N0} ({target.StorageLabel}: {track.FileName})"));

            if (!File.Exists(track.CurrentPath))
            {
                failed++;
                log.Add(LogEntry.Warn($"PC 側にファイルが見つかりません: {track.CurrentPath}"));
                continue;
            }

            DeviceTrackFile? syncedFile = null;
            try
            {
                var r = await storage.ReplaceOnDeviceAsync(track.CurrentPath, target.FullPath, runId, verifyCopies, cancellationToken)
                    .ConfigureAwait(false);
                if (r.Outcome == FileOpOutcome.Done)
                {
                    updatedTracks++;
                    RecordReplace(runId, track.CurrentPath, r, target.FileSize);
                    syncedFile = DeviceFileChanges.WithActualStats(target with { FullPath = r.Path, FileSize = new FileInfo(track.CurrentPath).Length, ModifiedAt = DateTime.Now }, storage.Info.Connection);
                    log.Add(LogEntry.Ok($"タグ同期: {track.FileName} → {target.StorageLabel}/{target.RelativePath}"
                        + (r.BackupPath != null ? $"（置き換え前のファイルを退避: {r.BackupPath}）" : "")));
                }
                else
                {
                    skipped++;
                }

                // 歌詞ファイルも更新・新規追加されていれば同じフォルダへ同期
                if (includeCompanions && !string.IsNullOrEmpty(track.LyricsFilePath) && File.Exists(track.LyricsFilePath))
                {
                    var lyricsName = Path.GetFileName(track.LyricsFilePath);
                    var existingLyrics = target.CompanionPaths.FirstOrDefault(p =>
                        string.Equals(Path.GetFileName(p), lyricsName, StringComparison.OrdinalIgnoreCase));
                    try
                    {
                        FileOpResult lr;
                        if (existingLyrics != null)
                        {
                            lr = await storage.ReplaceOnDeviceAsync(track.LyricsFilePath, existingLyrics, runId, verifyCopies, cancellationToken)
                                .ConfigureAwait(false);
                            if (lr.Outcome == FileOpOutcome.Done)
                                RecordReplace(runId, track.LyricsFilePath, lr,
                                    lr.BackupPath != null && File.Exists(lr.BackupPath) ? new FileInfo(lr.BackupPath).Length : 0);
                        }
                        else
                        {
                            var relDir = Path.GetDirectoryName(target.RelativePath) ?? "";
                            var lrcRel = string.IsNullOrEmpty(relDir) ? lyricsName : Path.Combine(relDir, lyricsName);
                            lr = await storage.CopyToDeviceAsync(track.LyricsFilePath, lrcRel, verifyCopies, cancellationToken)
                                .ConfigureAwait(false);
                            if (lr.Outcome == FileOpOutcome.Done)
                                _journal?.Record(runId, OperationKind.Copy, track.LyricsFilePath, lr.Path, lr.Hash,
                                    new FileInfo(track.LyricsFilePath).Length);
                            if (syncedFile != null)
                                syncedFile = syncedFile with { CompanionPaths = [.. syncedFile.CompanionPaths, lr.Path] };
                        }
                        if (lr.Outcome == FileOpOutcome.Done) updatedCompanions++;
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        log.Add(LogEntry.Warn($"歌詞を同期できませんでした: {lyricsName} - {ex.Message}"));
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                failed++;
                log.Add(LogEntry.Error($"タグ同期失敗: {track.FileName} ({target.StorageLabel}) - {ex.Message}"));
            }
            finally
            {
                // 画面の照合用に、置き換えたファイルの新しい情報を記録（途中でキャンセルされても置き換え済みの分は残す）
                if (syncedFile != null && changes != null)
                {
                    if (!string.Equals(syncedFile.FullPath, target.FullPath, StringComparison.OrdinalIgnoreCase))
                        changes.Removed(target.StorageId, target.FullPath);
                    changes.Added(syncedFile);
                }
            }
        }

        progress?.Report(new DeviceTransferProgress(operations.Count, operations.Count, "", "タグ同期完了"));
        log.Add(LogEntry.Ok($"タグ更新同期完了: 楽曲 {updatedTracks:N0} / 歌詞等 {updatedCompanions:N0} / スキップ {skipped:N0} / エラー {failed:N0}"));
        return new DeviceTransferResult(runId, updatedTracks, updatedCompanions, skipped, failed, log);
    }

    /// <summary>
    /// 置き換えをジャーナルへ記録する。「元に戻す」は新しい順に取り消すので、
    /// 先に「既存ファイルの退避（Trash）」、後に「新しいファイルの書き込み（Copy）」を記録すると、
    /// 取り消し時は新しいファイルを消してから退避したファイルを元の場所へ戻す順になる。
    /// </summary>
    private void RecordReplace(string runId, string localSource, FileOpResult r, long replacedSize)
    {
        if (_journal == null) return;
        if (r.BackupPath != null)
            _journal.Record(runId, OperationKind.Trash, r.Path, r.BackupPath, null, replacedSize);
        long newSize = File.Exists(localSource) ? new FileInfo(localSource).Length : 0;
        _journal.Record(runId, OperationKind.Copy, localSource, r.Path, r.Hash, newSize);
    }

    /// <summary>
    /// PC 側のプレイリスト (.m3u / .m3u8) を DAP ストレージ内の相対パス＋UTF-8 (BOMなし・LF) へ変換して転送する。
    /// </summary>
    public async Task<(ConvertedPlaylistResult Converted, FileOpResult? UploadResult)> TransferPlaylistToStorageAsync(
        string sourcePlaylistPath,
        IDeviceStorage targetStorage,
        IReadOnlyList<LibraryTrack> libraryTracks,
        PlayerComparisonSummary? comparisonSummary = null,
        string? libraryRootDirectory = null,
        string folderTemplate = "{albumartist}/{year} - {album}/{disc_folder}",
        string targetPlaylistSubfolder = "",
        CancellationToken cancellationToken = default)
    {
        string? normLibRoot = !string.IsNullOrWhiteSpace(libraryRootDirectory)
            ? PathUtil.NormalizeDirectory(libraryRootDirectory)
            : null;

        var libByPath = libraryTracks
            .GroupBy(t => t.CurrentPath, PathUtil.Comparer)
            .ToDictionary(g => g.Key, g => g.First(), PathUtil.Comparer);
        var libByFileName = libraryTracks
            .GroupBy(t => t.FileName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        string? ResolveDapRel(string localOrEntryPath)
        {
            if (!libByPath.TryGetValue(localOrEntryPath, out var track))
                libByFileName.TryGetValue(Path.GetFileName(localOrEntryPath), out track);
            if (track == null) return null;

            // 既にターゲットストレージ上にあるならその実パスを使う
            if (comparisonSummary != null)
            {
                var presence = comparisonSummary.FindPresence(track.CurrentPath, track.Asset.FileSize);
                var onTarget = presence.Matches.FirstOrDefault(m =>
                    string.Equals(m.StorageId, targetStorage.Info.Id, StringComparison.OrdinalIgnoreCase));
                if (onTarget != null)
                    return onTarget.RelativePath;
            }
            return ComputeDeviceRelativePath(track, normLibRoot, folderTemplate);
        }

        var converted = PlaylistConverter.ConvertForDap(sourcePlaylistPath, ResolveDapRel, targetPlaylistSubfolder);
        if (converted.MatchedTracks == 0)
            return (converted, null);

        var tempDir = Path.Combine(Path.GetTempPath(), "MusicExplorer_Pl_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var tempPl = Path.Combine(tempDir, converted.PlaylistFileName);
            await File.WriteAllTextAsync(tempPl, converted.Content, new System.Text.UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);
            var targetRel = string.IsNullOrWhiteSpace(targetPlaylistSubfolder)
                ? converted.PlaylistFileName
                : Path.Combine(targetPlaylistSubfolder, converted.PlaylistFileName);
            var res = await targetStorage.CopyToDeviceAsync(tempPl, targetRel, verifyCopies: false, cancellationToken)
                .ConfigureAwait(false);
            return (converted, res);
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// 複数ストレージ（内蔵＋microSD 等）の空き容量をもとに、楽曲を自動で振り分けるプランを作成する。
    /// </summary>
    public static IReadOnlyList<(IDeviceStorage Storage, List<LibraryTrack> Assigned, long AssignedBytes)> PlanAutoSplitAcrossStorages(
        IReadOnlyList<LibraryTrack> tracks,
        IReadOnlyList<IDeviceStorage> storages,
        long reserveFreeBytesPerStorage = 512L * 1024 * 1024)
    {
        var buckets = storages.Select(s =>
        {
            // TotalBytes > 0 のときは実測の空き容量から安全マージンを差し引く（空き 0 や不足時は 0 扱い）
            // TotalBytes <= 0 && FreeBytes <= 0 は容量情報自体が未取得のストレージとして区別する
            bool capacityUnknown = s.Info.TotalBytes <= 0 && s.Info.FreeBytes <= 0;
            long usable = capacityUnknown
                ? 0L
                : Math.Max(0L, s.Info.FreeBytes - Math.Max(0L, reserveFreeBytesPerStorage));
            return (Storage: s, Usable: usable, CapacityUnknown: capacityUnknown, List: new List<LibraryTrack>(), Used: 0L);
        }).ToArray();

        if (buckets.Length == 0) return [];

        foreach (var t in tracks)
        {
            long sz = Math.Max(0, t.Asset.FileSize);
            int chosen = -1;
            // 1. 空き容量が確認でき、かつ収まるストレージを優先
            for (int i = 0; i < buckets.Length; i++)
            {
                if (!buckets[i].CapacityUnknown && buckets[i].Usable > 0 && buckets[i].Used + sz <= buckets[i].Usable)
                {
                    chosen = i;
                    break;
                }
            }
            // 2. どのストレージにも空き容量情報が全く無い場合のみ、容量不明ストレージへフォールバック
            if (chosen < 0 && buckets.All(b => b.CapacityUnknown))
            {
                chosen = 0;
            }
            if (chosen >= 0)
            {
                buckets[chosen].List.Add(t);
                buckets[chosen] = (buckets[chosen].Storage, buckets[chosen].Usable, buckets[chosen].CapacityUnknown, buckets[chosen].List, buckets[chosen].Used + sz);
            }
        }

        return buckets.Select(b => (b.Storage, b.List, b.Used)).ToList();
    }

    private string ComputeDeviceRelativePath(LibraryTrack track, string? normLibRoot, string folderTemplate)
    {
        if (normLibRoot != null && PathUtil.IsSameOrUnder(track.CurrentPath, normLibRoot))
            return Path.GetRelativePath(normLibRoot, track.CurrentPath);

        // ライブラリルート外にある場合はテンプレートから安全な相対パスを生成
        var virtualRoot = Path.Combine(Path.GetTempPath(), "__me_vroot__");
        var resolved = _pathResolver.Resolve(track.Asset, new PathOptions(virtualRoot, folderTemplate, ""));
        var rel = Path.GetRelativePath(virtualRoot, resolved);
        var relDir = Path.GetDirectoryName(rel);
        return string.IsNullOrEmpty(relDir) ? track.FileName : Path.Combine(relDir, track.FileName);
    }

    private static string NormalizeRelative(string rel)
    {
        var s = rel.Replace('\\', '/').TrimStart('/');
        if (s.StartsWith("music/", StringComparison.OrdinalIgnoreCase))
            s = s["music/".Length..];
        return s.ToLowerInvariant();
    }

    /// <summary>コピー元の付属ファイル（歌詞・ジャケット）が、コピー先の曲と同じフォルダに置かれた場合のパス</summary>
    private static IReadOnlyList<string> CompanionsBeside(string deviceFilePath, IReadOnlyList<string> sourceCompanions)
    {
        var dir = Path.GetDirectoryName(deviceFilePath) ?? "";
        return sourceCompanions.Select(c => Path.Combine(dir, Path.GetFileName(c))).ToList();
    }

    private static string SanitizeRelativePath(string relativePath, string fallbackFileName)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return Normalizer.SanitizeLiteralSegment(fallbackFileName);

        var parts = relativePath
            .Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries)
            .Where(p => p != "." && p != "..")
            .Select(Normalizer.SanitizeLiteralSegment)
            .ToArray();
        return parts.Length == 0 ? Normalizer.SanitizeLiteralSegment(fallbackFileName) : Path.Combine(parts);
    }
}
