using System.Text;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class PlayerSyncTests
{
    [Fact]
    public async Task CompareAsync_AggregatesInternalAndMicroSd_HighlightsTransferredDuplicatedNotTransferredAndDeviceOnly()
    {
        using var tmp = new TempDir();
        var pcLib    = tmp.Combine("pc_lib");
        var internalDir = tmp.Combine("dap_internal");
        var sdDir    = tmp.Combine("dap_microsd");

        // PC ライブラリに 4 曲作成
        var t1Path = AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "Miles Davis", "1959 - Kind of Blue", "01 - So What.wav"),
            title: "So What", artist: "Miles Davis", albumArtist: "Miles Davis", album: "Kind of Blue", year: 1959, sampleSeed: 1);
        var t2Path = AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "Miles Davis", "1959 - Kind of Blue", "02 - Freddie Freeloader.wav"),
            title: "Freddie Freeloader", artist: "Miles Davis", albumArtist: "Miles Davis", album: "Kind of Blue", year: 1959, sampleSeed: 2);
        var t3Path = AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "Bill Evans", "1961 - Waltz for Debby", "01 - My Foolish Heart.wav"),
            title: "My Foolish Heart", artist: "Bill Evans", albumArtist: "Bill Evans", album: "Waltz for Debby", year: 1961, sampleSeed: 3);
        var t4Path = AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "Bill Evans", "1961 - Waltz for Debby", "02 - Waltz for Debby.wav"),
            title: "Waltz for Debby", artist: "Bill Evans", albumArtist: "Bill Evans", album: "Waltz for Debby", year: 1961, sampleSeed: 4);

        // 内蔵ストレージ: t1 (内蔵のみ), t3 (内蔵+SD 両方に重複), さらに PC 未登録曲 "InternalOnly.wav" (+ 歌詞 .lrc + cover.jpg)
        var intMusic1 = Path.Combine(internalDir, "MUSIC", "Miles Davis", "1959 - Kind of Blue", "01 - So What.wav");
        var intMusic3 = Path.Combine(internalDir, "MUSIC", "FlatFolder", "01 - My Foolish Heart.wav"); // フォルダ構造が違っても一致する！
        Directory.CreateDirectory(Path.GetDirectoryName(intMusic1)!);
        Directory.CreateDirectory(Path.GetDirectoryName(intMusic3)!);
        File.Copy(t1Path, intMusic1);
        File.Copy(t3Path, intMusic3);

        var intOnlyDir = Path.Combine(internalDir, "MUSIC", "LiveRecording");
        var intOnlyPath = AudioTestFactory.CreateTaggedWav(Path.Combine(intOnlyDir, "InternalOnly.wav"),
            title: "Internal Only", artist: "Live", albumArtist: "Live", album: "Live", year: 2025, sampleSeed: 99);
        File.WriteAllText(Path.Combine(intOnlyDir, "InternalOnly.lrc"), "[00:00.00] Internal lyrics\n", Encoding.UTF8);
        File.WriteAllBytes(Path.Combine(intOnlyDir, "cover.jpg"), AudioTestFactory.MinimalJpeg);

        // microSD: t2 (microSD のみ), t3 (内蔵+SD 両方に重複)
        var sdMusic2 = Path.Combine(sdDir, "MUSIC", "Miles Davis", "1959 - Kind of Blue", "02 - Freddie Freeloader.wav");
        var sdMusic3 = Path.Combine(sdDir, "MUSIC", "Bill Evans", "1961 - Waltz for Debby", "01 - My Foolish Heart.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(sdMusic2)!);
        Directory.CreateDirectory(Path.GetDirectoryName(sdMusic3)!);
        File.Copy(t2Path, sdMusic2);
        File.Copy(t3Path, sdMusic3);

        // 整理して DB に登録（DRY_RUN で OK）
        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory = pcLib,
            OutputDirectory = "",
            Mode = OperationMode.DryRun,
        });

        var libraryService = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var libTracks = await libraryService.LoadAsync();
        Assert.Equal(4, libTracks.Count);

        var internalStorage = FileSystemDeviceStorage.FromFolder(internalDir, "内蔵", DeviceStorageKind.Internal, "WALKMAN", "MUSIC");
        var sdStorage       = FileSystemDeviceStorage.FromFolder(sdDir,       "microSD", DeviceStorageKind.MicroSd, "WALKMAN", "MUSIC");

        var syncService = new PlayerSyncService(new PathResolver(new Normalizer()), journal);
        var summary = await syncService.CompareAsync(libTracks, [internalStorage, sdStorage], pcLib);

        Assert.Equal(4, summary.TotalLibraryTracks);
        Assert.Equal(3, summary.TransferredCount);          // t1 (内蔵), t2 (microSD), t3 (内蔵+microSD)
        Assert.Equal(1, summary.NotTransferredCount);       // t4 (未転送)
        Assert.Equal(1, summary.DuplicatedAcrossStoragesCount); // t3
        Assert.Equal(1, summary.DeviceOnlyCount);           // InternalOnly.wav

        // 明示的ハイライト用 Presence 検証
        var p1 = summary.FindPresence(t1Path, new FileInfo(t1Path).Length);
        Assert.True(p1.IsTransferred);
        Assert.Equal("内蔵", p1.BadgeText);
        Assert.Equal(DeviceSyncStatus.Transferred, p1.SyncStatus);

        var p2 = summary.FindPresence(t2Path, new FileInfo(t2Path).Length);
        Assert.True(p2.IsTransferred);
        Assert.Equal("microSD", p2.BadgeText);

        var p3 = summary.FindPresence(t3Path, new FileInfo(t3Path).Length);
        Assert.True(p3.IsTransferred);
        Assert.True(p3.IsDuplicatedAcrossStorages);
        Assert.Equal("内蔵 + microSD", p3.BadgeText);
        Assert.Equal(DeviceSyncStatus.DuplicatedAcrossStorages, p3.SyncStatus);

        var p4 = summary.FindPresence(t4Path, new FileInfo(t4Path).Length);
        Assert.False(p4.IsTransferred);
        Assert.Equal(DeviceSyncStatus.NotTransferred, p4.SyncStatus);

        // 内蔵ストレージからの PC へのコピー機能検証（歌詞・ジャケットも一緒にコピー、上書きなし）
        var deviceOnly = summary.Items.Single(i => i.SyncStatus == DeviceSyncStatus.DeviceOnly).DeviceOnlyFile!;
        var pullDest = tmp.Combine("pulled_from_internal");
        var pullRes = await syncService.CopyFromStorageToPcAsync(
            internalStorage, [deviceOnly], pullDest, includeCompanions: true, verifyCopies: true);

        Assert.Equal(1, pullRes.CopiedTracks);
        Assert.Equal(2, pullRes.CopiedCompanions); // InternalOnly.lrc + cover.jpg
        Assert.Equal(0, pullRes.Failed);
        Assert.True(File.Exists(Path.Combine(pullDest, "LiveRecording", "InternalOnly.wav")));
        Assert.True(File.Exists(Path.Combine(pullDest, "LiveRecording", "InternalOnly.lrc")));
        Assert.True(File.Exists(Path.Combine(pullDest, "LiveRecording", "cover.jpg")));

        // 再実行はスキップ（上書きしない）
        var pullAgain = await syncService.CopyFromStorageToPcAsync(
            internalStorage, [deviceOnly], pullDest, includeCompanions: true, verifyCopies: true);
        Assert.Equal(0, pullAgain.CopiedTracks);
        Assert.Equal(1, pullAgain.Skipped);

        // 内蔵ストレージ → microSD へのストレージ間コピー検証
        var interRes = await syncService.CopyBetweenStoragesAsync(
            internalStorage, sdStorage, [deviceOnly], includeCompanions: true, verifyCopies: true);
        Assert.Equal(1, interRes.CopiedTracks);
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "LiveRecording", "InternalOnly.wav")));
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "LiveRecording", "InternalOnly.lrc")));
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "LiveRecording", "cover.jpg")));
    }

    [Fact]
    public async Task TransferLibraryToStorageAsync_TransfersTrackWithLyricsAndCoverArt()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc_lib");
        var sdDir = tmp.Combine("dap_sd");
        Directory.CreateDirectory(Path.Combine(sdDir, "MUSIC"));

        var albDir = Path.Combine(pcLib, "Miles Davis", "1959 - Kind of Blue");
        var wav = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "01 - So What.wav"),
            title: "So What", artist: "Miles Davis", albumArtist: "Miles Davis", album: "Kind of Blue", year: 1959, sampleSeed: 5);
        File.WriteAllText(Path.Combine(albDir, "01 - So What.lrc"), "[00:00.00] So What\n");
        File.WriteAllBytes(Path.Combine(albDir, "cover.jpg"), AudioTestFactory.MinimalJpeg);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });

        var libraryService = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var libTracks = await libraryService.LoadAsync();

        var sdStorage = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");
        var syncService = new PlayerSyncService(new PathResolver(new Normalizer()), journal);

        var res = await syncService.TransferLibraryToStorageAsync(libTracks, sdStorage, pcLib, includeCompanions: true, verifyCopies: true);
        Assert.Equal(1, res.CopiedTracks);
        Assert.Equal(2, res.CopiedCompanions); // .lrc + cover.jpg
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "Miles Davis", "1959 - Kind of Blue", "01 - So What.wav")));
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "Miles Davis", "1959 - Kind of Blue", "01 - So What.lrc")));
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "Miles Davis", "1959 - Kind of Blue", "cover.jpg")));

        // 転送後に再比較すると「転送済み (microSD)」としてハイライト対象になる
        var after = await syncService.CompareAsync(libTracks, [sdStorage], pcLib);
        Assert.Equal(1, after.TransferredCount);
        Assert.Equal(0, after.NotTransferredCount);
        Assert.Equal("microSD", after.FindPresence(wav, new FileInfo(wav).Length).BadgeText);
    }

    [Fact]
    public async Task MoveFromStorageToPc_AndMoveBetweenStorages_MovesTracksAndLyrics_DeletesSource()
    {
        using var tmp = new TempDir();
        var internalDir = tmp.Combine("dap_internal");
        var sdDir       = tmp.Combine("dap_microsd");
        var pullDest    = tmp.Combine("pc_pulled");

        // 内蔵ストレージに 2 曲（＋各 .lrc と共有 cover.jpg）を配置
        var albDir = Path.Combine(internalDir, "MUSIC", "LiveSession");
        var t1 = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "01 - Opening.wav"),
            title: "Opening", artist: "Artist", albumArtist: "Artist", album: "LiveSession", year: 2025, sampleSeed: 21);
        var t2 = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "02 - Encore.wav"),
            title: "Encore", artist: "Artist", albumArtist: "Artist", album: "LiveSession", year: 2025, sampleSeed: 22);
        var lrc1 = Path.Combine(albDir, "01 - Opening.lrc");
        var lrc2 = Path.Combine(albDir, "02 - Encore.lrc");
        var cover = Path.Combine(albDir, "cover.jpg");
        File.WriteAllText(lrc1, "[00:00.00] Opening\n", Encoding.UTF8);
        File.WriteAllText(lrc2, "[00:00.00] Encore\n", Encoding.UTF8);
        File.WriteAllBytes(cover, AudioTestFactory.MinimalJpeg);
        Directory.CreateDirectory(Path.Combine(sdDir, "MUSIC"));

        var (_, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var internalStorage = FileSystemDeviceStorage.FromFolder(internalDir, "内蔵", DeviceStorageKind.Internal, "DAP", "MUSIC");
        var sdStorage       = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");
        var syncService     = new PlayerSyncService(new PathResolver(new Normalizer()), journal);

        var initial = await syncService.CompareAsync([], [internalStorage, sdStorage]);
        var devTracks = initial.Items.Select(i => i.DeviceOnlyFile!).OrderBy(f => f.FileName).ToList();
        Assert.Equal(2, devTracks.Count);

        // 1曲目を内蔵 → PC へ直接移動（高速モード）
        var moveToPc = await syncService.CopyFromStorageToPcAsync(
            internalStorage, [devTracks[0]], pullDest,
            includeCompanions: true, verifyCopies: false,
            moveSource: true, fastDirectMove: true);

        Assert.Equal(1, moveToPc.CopiedTracks);
        Assert.Equal(0, moveToPc.Failed);
        Assert.True(File.Exists(Path.Combine(pullDest, "LiveSession", "01 - Opening.wav")));
        Assert.True(File.Exists(Path.Combine(pullDest, "LiveSession", "01 - Opening.lrc")));
        Assert.True(File.Exists(Path.Combine(pullDest, "LiveSession", "cover.jpg")));
        Assert.False(File.Exists(t1));    // 曲本体は内蔵から削除
        Assert.False(File.Exists(lrc1));  // 曲固有の歌詞も内蔵から削除
        Assert.True(File.Exists(cover));  // アルバム共有ジャケットは2曲目が残るため安全に保持

        // 2曲目を内蔵 → microSD へ直接移動（高速モード）
        var moveToSd = await syncService.CopyBetweenStoragesAsync(
            internalStorage, sdStorage, [devTracks[1]],
            includeCompanions: true, verifyCopies: false,
            moveSource: true, fastDirectMove: true);

        Assert.Equal(1, moveToSd.CopiedTracks);
        Assert.Equal(0, moveToSd.Failed);
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "LiveSession", "02 - Encore.wav")));
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "LiveSession", "02 - Encore.lrc")));
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "LiveSession", "cover.jpg")));
        Assert.False(File.Exists(t2));
        Assert.False(File.Exists(lrc2));
    }

    [Fact]
    public async Task CompareAsync_DetectsTagUpdateNeedsUpdate_AndSyncUpdatedTracksReplacesInPlace()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc_lib");
        var sdDir = tmp.Combine("dap_microsd");

        var albDir = Path.Combine(pcLib, "Artist", "2024 - Album");
        var wav = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "01 - Track.wav"),
            title: "Original Title", artist: "Artist", albumArtist: "Artist", album: "Album", year: 2024, sampleSeed: 31);
        var lrc = Path.Combine(albDir, "01 - Track.lrc");
        File.WriteAllText(lrc, "[00:01.00] Old Lyrics\n", Encoding.UTF8);
        Directory.CreateDirectory(Path.Combine(sdDir, "MUSIC"));

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });

        var libSvc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var tracks = await libSvc.LoadAsync();
        var sdStorage = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");
        var syncService = new PlayerSyncService(new PathResolver(new Normalizer()), journal);

        // 1) 初回転送
        var transfer = await syncService.TransferLibraryToStorageAsync(
            tracks, sdStorage, pcLib, includeCompanions: true, verifyCopies: true);
        Assert.Equal(1, transfer.CopiedTracks);
        Assert.Equal(0, transfer.Failed);

        var devWav = Path.Combine(sdDir, "MUSIC", "Artist", "2024 - Album", "01 - Track.wav");
        var devLrc = Path.Combine(sdDir, "MUSIC", "Artist", "2024 - Album", "01 - Track.lrc");
        Assert.True(File.Exists(devWav));
        Assert.True(File.Exists(devLrc));
        var originalDevWavHash = await FileHasher.ComputeFullAsync(devWav);
        var originalDevLrcText = File.ReadAllText(devLrc, Encoding.UTF8);

        // 2) PC 側でタグと歌詞を更新（サイズ変化＋更新時刻更新）
        var writer = new AtlTagWriter();
        Assert.True(writer.ApplyPatch(wav, new TagPatch
        {
            Title = "Updated Title With Longer Metadata String",
            Composer = "New Composer Credit",
        }, onlyFillEmpty: false));
        File.WriteAllText(lrc, "[00:01.00] Updated Lyrics Line\n", Encoding.UTF8);
        // ファイルシステムのタイムスタンプ分解能に左右されないよう PC 側の更新時刻を確実に進める
        File.SetLastWriteTimeUtc(wav, File.GetLastWriteTimeUtc(devWav).AddSeconds(10));

        // 3) 比較すると NeedsUpdate として検出されること
        var detected = await syncService.CompareAsync(tracks, [sdStorage], pcLib);
        Assert.Equal(1, detected.NeedsUpdateCount);
        var item = Assert.Single(detected.Items);
        Assert.Equal(DeviceSyncStatus.NeedsUpdate, item.SyncStatus);
        Assert.Single(item.Presence.OutdatedMatches);

        // 4) SyncUpdatedTracksAsync で連番 _001 を作らず上書き同期されること
        var syncRes = await syncService.SyncUpdatedTracksAsync(
            [(item.LibraryTrack!, item.Presence.OutdatedMatches)],
            new Dictionary<string, IDeviceStorage>(StringComparer.OrdinalIgnoreCase) { [sdStorage.Info.Id] = sdStorage },
            includeCompanions: true,
            verifyCopies: true);
        Assert.Equal(1, syncRes.CopiedTracks);
        Assert.Equal(1, syncRes.CopiedCompanions);
        Assert.Equal(0, syncRes.Failed);
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(devWav)!, "*.wav"));
        Assert.Contains("Updated Lyrics Line", File.ReadAllText(devLrc, Encoding.UTF8));

        // 5) 同期後の再比較では最新転送済み（NeedsUpdateCount == 0）に戻ること
        var after = await syncService.CompareAsync(tracks, [sdStorage], pcLib);
        Assert.Equal(0, after.NeedsUpdateCount);
        Assert.Equal(DeviceSyncStatus.Transferred, Assert.Single(after.Items).SyncStatus);

        // 6) 置き換え前のファイルは削除されず退避フォルダに残っていること（曲として読み込まれない .old 拡張子）
        var backupDir = Path.Combine(sdDir, FileSystemDeviceStorage.BackupFolderName, syncRes.RunId);
        var backupWav = Path.Combine(backupDir, "MUSIC", "Artist", "2024 - Album", "01 - Track.wav.old");
        Assert.True(File.Exists(backupWav));
        Assert.Equal(originalDevWavHash, await FileHasher.ComputeFullAsync(backupWav));

        // 7) ジャーナルから「元に戻す」と、プレイヤー上のファイルが置き換え前の内容に戻ること
        var undo = await new UndoService(journal, history).UndoAsync(syncRes.RunId, outputRoot: null);
        Assert.Equal(0, undo.Failed);
        Assert.Equal(originalDevWavHash, await FileHasher.ComputeFullAsync(devWav));
        Assert.Equal(originalDevLrcText, File.ReadAllText(devLrc, Encoding.UTF8));
        Assert.False(File.Exists(backupWav));
    }

    [Fact]
    public async Task BuildComparison_DoesNotClaimUnrelatedSameNameDeviceFilesAsNeedsUpdate()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc_lib");
        var sdDir = tmp.Combine("dap");

        // PC: ArtistA/AlbumA/Disc 1/01.wav（1 曲だけ）
        AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "ArtistA", "AlbumA", "Disc 1", "01.wav"),
            title: "Song A", artist: "ArtistA", albumArtist: "ArtistA", album: "AlbumA", year: 2024, sampleSeed: 1);

        // プレイヤーにだけある別アーティストの別曲（同じ「Disc 1/01.wav」・同じファイル名の「Intro」）
        foreach (var rel in new[] { "ArtistB/AlbumB/Disc 1/01.wav", "ArtistC/AlbumC/Disc 1/01.wav" })
        {
            var p = Path.Combine(sdDir, "MUSIC", rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllBytes(p, new byte[1234]);
        }

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var tracks = await new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor()).LoadAsync();
        var sd = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");

        var summary = await new PlayerSyncService(new PathResolver(new Normalizer()), journal).CompareAsync(tracks, [sd], pcLib);

        var pcItem = Assert.Single(summary.Items, i => i.LibraryTrack != null);
        Assert.Equal(DeviceSyncStatus.NotTransferred, pcItem.SyncStatus);
        Assert.Empty(pcItem.Presence.OutdatedMatches);
        Assert.Equal(0, summary.NeedsUpdateCount);
        Assert.Equal(2, summary.DeviceOnlyCount);
    }

    [Fact]
    public async Task BuildComparison_SameFileNameInOtherFolder_IsNotTreatedAsOutdatedCopy()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc_lib");
        var sdDir = tmp.Combine("dap");

        AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "ArtistA", "AlbumA", "Intro.wav"),
            title: "Intro", artist: "ArtistA", albumArtist: "ArtistA", album: "AlbumA", year: 2024, sampleSeed: 2);
        var other = Path.Combine(sdDir, "MUSIC", "ArtistZ", "AlbumZ", "Intro.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(other)!);
        File.WriteAllBytes(other, new byte[999]);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var tracks = await new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor()).LoadAsync();
        var sd = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");

        var summary = await new PlayerSyncService(new PathResolver(new Normalizer()), journal).CompareAsync(tracks, [sd], pcLib);

        Assert.Equal(DeviceSyncStatus.NotTransferred, Assert.Single(summary.Items, i => i.LibraryTrack != null).SyncStatus);
        Assert.Equal(1, summary.DeviceOnlyCount);
    }

    [Fact]
    public async Task BuildComparison_DeviceFileNewerThanPc_IsNotClaimedBySizeChangedMatch()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc_lib");
        var sdDir = tmp.Combine("dap");

        var pcWav = AudioTestFactory.CreateTaggedWav(Path.Combine(pcLib, "ArtistA", "AlbumA", "01 - Song.wav"),
            title: "Song", artist: "ArtistA", albumArtist: "ArtistA", album: "AlbumA", year: 2024, sampleSeed: 3);
        var dev = Path.Combine(sdDir, "MUSIC", "ArtistA", "AlbumA", "01 - Song.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(dev)!);
        File.WriteAllBytes(dev, new byte[777]);
        File.SetLastWriteTimeUtc(pcWav, DateTime.UtcNow.AddDays(-30));
        File.SetLastWriteTimeUtc(dev, DateTime.UtcNow);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var tracks = await new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor()).LoadAsync();
        var sd = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");

        var summary = await new PlayerSyncService(new PathResolver(new Normalizer()), journal).CompareAsync(tracks, [sd], pcLib);

        Assert.Equal(0, summary.NeedsUpdateCount);
        Assert.Equal(1, summary.DeviceOnlyCount);
    }

    [Fact]
    public async Task FileOperator_Replace_MovesExistingToBackupAndNeverDeletesIt()
    {
        using var tmp = new TempDir();
        var src = tmp.Combine("new.bin");
        var dest = tmp.Combine("dev", "song.flac");
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
        File.WriteAllBytes(src, [1, 2, 3, 4]);
        File.WriteAllBytes(dest, [9, 9]);
        var backup = tmp.Combine("bk", "song.flac.old");
        Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
        File.WriteAllBytes(backup, [7]); // 既に同名の退避ファイルがあっても上書きしない

        var r = await new FileOperator().ReplaceAsync(src, dest, backup, verify: true);

        Assert.Equal(FileOpOutcome.Done, r.Outcome);
        Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(dest));
        Assert.NotNull(r.BackupPath);
        Assert.NotEqual(backup, r.BackupPath);
        Assert.Equal(new byte[] { 9, 9 }, File.ReadAllBytes(r.BackupPath!));
        Assert.Equal(new byte[] { 7 }, File.ReadAllBytes(backup));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(dest)!, "*.tmp"));
    }

    [Fact]
    public async Task RecompareWithChanges_MatchesFullRescan_AfterTransferTagSyncAndMoveBack()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc_lib");
        var sdDir = tmp.Combine("dap_microsd");
        var albDir = Path.Combine(pcLib, "Artist", "2024 - Album");
        var wav1 = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "01 - One.wav"),
            title: "One", artist: "Artist", albumArtist: "Artist", album: "Album", year: 2024, sampleSeed: 41);
        AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "02 - Two.wav"),
            title: "Two", artist: "Artist", albumArtist: "Artist", album: "Album", year: 2024, sampleSeed: 42);
        File.WriteAllText(Path.Combine(albDir, "01 - One.lrc"), "[00:01.00] One\n", Encoding.UTF8);
        Directory.CreateDirectory(Path.Combine(sdDir, "MUSIC"));

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var tracks = await new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor()).LoadAsync();
        var sd = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");
        var sync = new PlayerSyncService(new PathResolver(new Normalizer()), journal);

        // 起動時の照合（プレイヤーは空）
        var summary = await sync.CompareAsync(tracks, [sd], pcLib);
        Assert.Equal(2, summary.NotTransferredCount);

        void AssertSame(PlayerComparisonSummary expected, PlayerComparisonSummary actual)
        {
            Assert.Equal(expected.TransferredCount, actual.TransferredCount);
            Assert.Equal(expected.NeedsUpdateCount, actual.NeedsUpdateCount);
            Assert.Equal(expected.NotTransferredCount, actual.NotTransferredCount);
            Assert.Equal(expected.DeviceOnlyCount, actual.DeviceOnlyCount);
            Assert.Equal(expected.TotalDeviceTracks, actual.TotalDeviceTracks);
            Assert.Equal(expected.TrackCountByStorage[sd.Info.Id], actual.TrackCountByStorage[sd.Info.Id]);
            Assert.Equal(
                expected.Items.Select(i => (i.LocationPath, i.SyncStatus)).OrderBy(x => x.LocationPath),
                actual.Items.Select(i => (i.LocationPath, i.SyncStatus)).OrderBy(x => x.LocationPath));
        }

        // 1) 転送 → 再スキャンせず差分だけで照合しても、全体を再スキャンした結果と同じ
        var changes = new DeviceFileChanges();
        await sync.TransferLibraryToStorageAsync(tracks, sd, pcLib, includeCompanions: true, verifyCopies: true, changes: changes);
        summary = PlayerSyncService.RecompareWithChanges(tracks, summary, changes, pcLib);
        Assert.Equal(2, summary.TransferredCount);
        AssertSame(await sync.CompareAsync(tracks, [sd], pcLib), summary);

        // 2) PC 側でタグを編集 → タグ更新ありになり、同期後は転送済みに戻る（どちらも再スキャンと一致）
        Assert.True(new AtlTagWriter().ApplyPatch(wav1, new TagPatch { Title = "One (Remastered Edition Title)" }, onlyFillEmpty: false));
        File.SetLastWriteTimeUtc(wav1, DateTime.UtcNow.AddSeconds(30));
        summary = PlayerSyncService.RecompareWithChanges(tracks, summary, changes, pcLib);
        Assert.Equal(1, summary.NeedsUpdateCount);
        AssertSame(await sync.CompareAsync(tracks, [sd], pcLib), summary);

        var outdated = summary.Items.Single(i => i.SyncStatus == DeviceSyncStatus.NeedsUpdate);
        await sync.SyncUpdatedTracksAsync(
            [(outdated.LibraryTrack!, outdated.Presence.OutdatedMatches)],
            new Dictionary<string, IDeviceStorage>(StringComparer.OrdinalIgnoreCase) { [sd.Info.Id] = sd },
            includeCompanions: true, verifyCopies: true, changes: changes);
        summary = PlayerSyncService.RecompareWithChanges(tracks, summary, changes, pcLib);
        Assert.Equal(0, summary.NeedsUpdateCount);
        AssertSame(await sync.CompareAsync(tracks, [sd], pcLib), summary);

        // 3) プレイヤーから PC へ移動した曲は、プレイヤー上から消えた扱いになる
        var devFile = summary.AllDeviceFiles.Single(f => f.FileName == "02 - Two.wav");
        await sync.CopyFromStorageToPcAsync(sd, [devFile], tmp.Combine("pulled"), includeCompanions: true, verifyCopies: true,
            moveSource: true, changes: changes);
        summary = PlayerSyncService.RecompareWithChanges(tracks, summary, changes, pcLib);
        Assert.Equal(1, summary.NotTransferredCount);
        AssertSame(await sync.CompareAsync(tracks, [sd], pcLib), summary);
    }
}
