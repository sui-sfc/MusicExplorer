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
}
