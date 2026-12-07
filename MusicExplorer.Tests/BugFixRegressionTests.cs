using System.Text;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.ValueObjects;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public class BugFixRegressionTests
{
    [Fact]
    public void PathUtil_IsSameOrUnder_HandlesRootPathsWithoutDoubleSeparator()
    {
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        var child = Path.Combine(root, "MusicLibrary");
        Assert.True(PathUtil.IsSameOrUnder(child, root));
        Assert.True(PathUtil.IsSameOrUnder(root, root));
        Assert.False(PathUtil.IsSameOrUnder(root, child));
    }

    [Fact]
    public void Normalizer_WordBoundary_DoesNotMisclassifyPostRockAsSoundtrack()
    {
        var config = MappingConfig.CreateDefault();
        var normalizer = new Normalizer(config);

        Assert.Equal("Post-Rock", normalizer.NormalizeGenre("Post-Rock"));
        Assert.Equal("Post-Punk", normalizer.NormalizeGenre("Post-Punk"));
        Assert.Equal("Soundtrack", normalizer.NormalizeGenre("Game OST"));
        Assert.Equal("Soundtrack", normalizer.NormalizeGenre("OST"));
    }

    [Fact]
    public void SettingsValidator_CheckWritable_DoesNotCreateNonExistentOutputDirectory()
    {
        using var temp = new TempDir("ValidateNoCreate_");
        var input = temp.Combine("in");
        Directory.CreateDirectory(input);
        var output = temp.Combine("not_created_yet", "nested_output");
        var trash = temp.Combine("not_created_trash");

        var settings = new AppSettings
        {
            InputDirectory = input,
            OutputDirectory = output,
            TrashDirectory = trash,
            Mode = OperationMode.Copy,
        };

        var resolver = new PathResolver(new Normalizer());
        var res = SettingsValidator.Validate(settings, resolver, checkWritable: true);

        Assert.True(res.IsValid, string.Join("; ", res.Errors));
        Assert.False(Directory.Exists(output));
        Assert.False(Directory.Exists(temp.Combine("not_created_yet")));
        Assert.False(Directory.Exists(trash));
    }

    [Fact]
    public void StatsHistoryRepository_LoadArtistTotals_ExcludesUndoneRuns()
    {
        using var temp = new TempDir("StatsUndone_");
        var db = temp.Combine("history.db");
        var repo = new StatsHistoryRepository(db);

        var runA = "run-active";
        var runB = "run-undone";
        var statsA = new ScanStatistics
        {
            TotalFiles = 2,
            ArtistBreakdown = [("Miles Davis", 2)],
        };
        var statsB = new ScanStatistics
        {
            TotalFiles = 5,
            ArtistBreakdown = [("Miles Davis", 5), ("Bill Evans", 3)],
        };

        repo.SaveRun(new RunSummary(runA, DateTime.Now, OperationMode.Copy, "/in", "/out", statsA, 2, 0, 0, 0, 1.0, false));
        repo.SaveRun(new RunSummary(runB, DateTime.Now, OperationMode.Copy, "/in", "/out", statsB, 5, 0, 0, 0, 1.0, false));
        repo.MarkUndone(runB, DateTime.Now);

        var totals = repo.LoadArtistTotals().ToDictionary(x => x.Label, x => x.Count);
        Assert.Equal(2, totals["Miles Davis"]);
        Assert.False(totals.ContainsKey("Bill Evans"));
    }

    [Fact]
    public async Task OrganizeUseCase_HonorsPreferredDuplicateKeepPaths()
    {
        using var temp = new TempDir("PrefDupKeep_");
        var input = temp.Combine("in");
        var output = temp.Combine("out");
        var aPath = AudioTestFactory.CreateTaggedWav(temp.Combine("in", "A_First", "01.wav"), sampleSeed: 7);
        var bPath = temp.Combine("in", "B_Second", "01.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(bPath)!);
        File.Copy(aPath, bPath);

        var (useCase, _, _, _, _) = AudioTestFactory.CreatePipeline(temp);

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory = input,
            OutputDirectory = output,
            Mode = OperationMode.DryRun,
            DetectDuplicates = true,
            PreferredDuplicateKeepPaths = [bPath],
        });

        Assert.Single(res.DuplicateGroups);
        var group = res.DuplicateGroups[0];
        var kept = Assert.Single(group.Files, f => f.IsKeptInDuplicateGroup);
        Assert.Equal(bPath, kept.SourcePath);
        Assert.Equal(AssetStatus.Duplicate, group.Files.Single(f => f.SourcePath == aPath).Status);
    }

    [Fact]
    public void LibraryService_LoadLyricsText_DecodesShiftJisSidecarWithoutMojibake()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        using var temp = new TempDir("SjisLyrics_");
        var wavPath = AudioTestFactory.CreateTaggedWav(temp.Combine("01_Test.wav"), title: "テスト曲");
        var lrcPath = Path.ChangeExtension(wavPath, ".lrc");
        var expected = "[00:01.00] 桜の花が咲く季節\n[00:05.50] 永遠のメロディ";
        File.WriteAllBytes(lrcPath, Encoding.GetEncoding(932).GetBytes(expected));

        var (_, assets, _, _, _) = AudioTestFactory.CreatePipeline(temp);
        var svc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var track = new LibraryTrack(
            Asset: new TrackAsset { SourcePath = wavPath, OutputPath = wavPath },
            CurrentPath: wavPath,
            Exists: true,
            Artist: "Artist",
            AlbumArtist: "Artist",
            Album: "Album",
            Title: "テスト曲",
            Year: 2024,
            Genre: "J-Pop",
            Format: "WAV",
            QualityTier: AudioQualityTier.HiRes,
            Spec: "96kHz/24bit",
            Rating: 0,
            CoverImagePath: null,
            LyricsFilePath: lrcPath,
            HasCueSheet: false,
            HasRipLog: false);

        var (text, source) = svc.LoadLyricsText(track);
        Assert.Equal(expected, text);
        Assert.Contains(".lrc", source);
    }

    [Fact]
    public void DevicePresence_Aggregate_ComputesAlbumSyncStatusAndCounts()
    {
        var st1 = new DeviceTrackFile("s1", "内蔵", DeviceStorageKind.Internal, "/s1/a.flac", "a.flac", "a.flac", 1000, null, []);
        var st2 = new DeviceTrackFile("s2", "microSD", DeviceStorageKind.MicroSd, "/s2/b.flac", "b.flac", "b.flac", 1000, null, []);

        var partial = DevicePresence.Aggregate([
            new DevicePresence([st1]),
            DevicePresence.Empty,
            new DevicePresence([st1]),
        ]);
        Assert.True(partial.IsTransferred);
        Assert.True(partial.IsPartiallyTransferred);
        Assert.Equal(2, partial.AlbumTransferredTracks);
        Assert.Equal(3, partial.AlbumTotalTracks);
        Assert.Contains("2/3", partial.BadgeText);
        Assert.Contains("一部転送", partial.DetailText);

        var full = DevicePresence.Aggregate([
            new DevicePresence([st1]),
            new DevicePresence([st1]),
        ]);
        Assert.True(full.IsTransferred);
        Assert.False(full.IsPartiallyTransferred);
        Assert.Contains("全 2 曲転送済み", full.DetailText);

        var duplicated = DevicePresence.Aggregate([
            new DevicePresence([st1, st2]),
        ]);
        Assert.True(duplicated.IsDuplicatedAcrossStorages);
        Assert.Equal(DeviceSyncStatus.DuplicatedAcrossStorages, duplicated.SyncStatus);
    }

    [Fact]
    public void PlayerSyncService_PlanAutoSplit_SkipsZeroFreeSpaceAndRespectsReserve()
    {
        var fullStorage = new FakeDeviceStorage("full", "内蔵", freeBytes: 0);
        var tinyStorage = new FakeDeviceStorage("tiny", "SD1", freeBytes: 200L * 1024 * 1024); // 200MB (< 512MB リザーブ)
        var roomyStorage = new FakeDeviceStorage("roomy", "SD2", freeBytes: 2L * 1024 * 1024 * 1024); // 2GB

        var track1 = new LibraryTrack(
            Asset: new TrackAsset
            {
                SourcePath = "/music/a/01.flac",
                FileSize = 100L * 1024 * 1024,
                Metadata = new AudioMetadata { Album = "AlbumA", AlbumArtist = "ArtistA" },
            },
            CurrentPath: "/music/a/01.flac",
            Exists: true,
            Artist: "ArtistA",
            AlbumArtist: "ArtistA",
            Album: "AlbumA",
            Title: "Track 1",
            Year: 2024,
            Genre: "Jazz",
            Format: "FLAC",
            QualityTier: AudioQualityTier.Lossless,
            Spec: "44.1kHz/16bit",
            Rating: 0,
            CoverImagePath: null,
            LyricsFilePath: null,
            HasCueSheet: false,
            HasRipLog: false);

        var plan = PlayerSyncService.PlanAutoSplitAcrossStorages([track1], [fullStorage, tinyStorage, roomyStorage]);
        Assert.Empty(plan.Single(p => p.Storage.Info.Id == "full").Assigned);
        Assert.Single(plan.Single(p => p.Storage.Info.Id == "roomy").Assigned);
    }

    [Fact]
    public async Task LrclibClient_FetchAsync_SkipsOffVocalTracksImmediately()
    {
        var client = new LrclibClient();
        var result = await client.FetchAsync("夜に駆ける (Off Vocal)", "YOASOBI", "THE BOOK", 260);
        Assert.NotNull(result);
        Assert.True(result!.IsInstrumental);
        Assert.Null(result.SyncedLyrics);
        Assert.Null(result.PlainLyrics);
    }

    [Fact]
    public void AtlTagWriter_PreservesReplayGainPeakAndRemovesClearedAdditionalFields()
    {
        using var temp = new TempDir("TagPeakUndo_");
        var wav = AudioTestFactory.CreateTaggedWav(temp.Combine("01.wav"));
        var writer = new AtlTagWriter();

        Assert.True(writer.ApplyPatch(wav, new TagPatch
        {
            Arranger = "神前暁",
            ReplayGainTrackGain = "-6.50 dB",
            ReplayGainTrackPeak = "0.912345",
            ReplayGainAlbumGain = "-7.10 dB",
            ReplayGainAlbumPeak = "0.987654",
        }, onlyFillEmpty: false));

        var snap = writer.ReadSnapshot(wav);
        Assert.Equal("神前暁", snap.Arranger);
        Assert.Equal("0.912345", snap.ReplayGainTrackPeak);
        Assert.Equal("0.987654", snap.ReplayGainAlbumPeak);

        // 上書き + 空文字削除
        Assert.True(writer.ApplyPatch(wav, new TagPatch
        {
            Arranger = "",
            ReplayGainTrackGain = "-3.00 dB",
            ReplayGainTrackPeak = "0.500000",
        }, onlyFillEmpty: false));

        var afterPatch = writer.ReadSnapshot(wav);
        Assert.True(string.IsNullOrEmpty(afterPatch.Arranger));
        Assert.Equal("0.500000", afterPatch.ReplayGainTrackPeak);

        // Undo スナップショット復元で Peak も含めて完全復元
        Assert.True(writer.RestoreSnapshot(wav, snap));
        var restored = writer.ReadSnapshot(wav);
        Assert.Equal("神前暁", restored.Arranger);
        Assert.Equal("-6.50 dB", restored.ReplayGainTrackGain);
        Assert.Equal("0.912345", restored.ReplayGainTrackPeak);
        Assert.Equal("0.987654", restored.ReplayGainAlbumPeak);
    }

    [Fact]
    public void CompositeDeviceProvider_DeduplicatesQp1rMtpAndFileSystemWhilePreservingTwinSdCardsAndPureMtp()
    {
        const long gb = 1024L * 1024 * 1024;

        // QP1R が通常ドライブ (E:, F:, G:) と WPD/MTP の両方で認識された状況を再現
        // - 内蔵 32GB (E:) は汎用ドライブ名で検出され、MTP 側の機器名 "Questyle QP1R" と Internal 種別を引き継ぐ
        // - 同一容量の空 microSD カード 2 枚 (F:, G:) が 1 対 1 ペアリングで潰れず両方残る
        // - 無関係な純粋 MTP 専用機 (Walkman NW-ZX707) はそのまま残る
        var fsInternal = new FileSystemDeviceStorage(new DeviceStorageInfo(
            Id: @"fs:E:\",
            DeviceName: "E: (E:)",
            StorageName: "E:",
            DisplayLabel: "E:",
            RootPath: @"E:\",
            MusicSubFolder: "MUSIC",
            Kind: DeviceStorageKind.RemovableDrive,
            Connection: DeviceConnectionKind.FileSystem,
            TotalBytes: 32 * gb,
            FreeBytes: 12 * gb));

        var fsSd1 = new FileSystemDeviceStorage(new DeviceStorageInfo(
            Id: @"fs:F:\",
            DeviceName: "SD1 (F:)",
            StorageName: "microSD",
            DisplayLabel: "microSD",
            RootPath: @"F:\",
            MusicSubFolder: "",
            Kind: DeviceStorageKind.MicroSd,
            Connection: DeviceConnectionKind.FileSystem,
            TotalBytes: 128 * gb,
            FreeBytes: 120 * gb));

        var fsSd2 = new FileSystemDeviceStorage(new DeviceStorageInfo(
            Id: @"fs:G:\",
            DeviceName: "SD2 (G:)",
            StorageName: "microSD",
            DisplayLabel: "microSD",
            RootPath: @"G:\",
            MusicSubFolder: "",
            Kind: DeviceStorageKind.MicroSd,
            Connection: DeviceConnectionKind.FileSystem,
            TotalBytes: 128 * gb,
            FreeBytes: 120 * gb));

        var mtpInternal = new FakeDeviceStorage(new DeviceStorageInfo(
            Id: "mtp:qp1r:internal",
            DeviceName: "Questyle QP1R",
            StorageName: "Internal Storage (E:)",
            DisplayLabel: "内蔵",
            RootPath: @"\Internal Storage",
            MusicSubFolder: "MUSIC",
            Kind: DeviceStorageKind.Internal,
            Connection: DeviceConnectionKind.Mtp,
            TotalBytes: 32 * gb,
            FreeBytes: 12 * gb));

        var mtpSd1 = new FakeDeviceStorage(new DeviceStorageInfo(
            Id: "mtp:qp1r:sd1",
            DeviceName: "Questyle QP1R",
            StorageName: "SD Card 1",
            DisplayLabel: "microSD",
            RootPath: @"\SD Card 1",
            MusicSubFolder: "",
            Kind: DeviceStorageKind.MicroSd,
            Connection: DeviceConnectionKind.Mtp,
            TotalBytes: 128 * gb,
            FreeBytes: 120 * gb));

        var mtpSd2 = new FakeDeviceStorage(new DeviceStorageInfo(
            Id: "mtp:qp1r:sd2",
            DeviceName: "Questyle QP1R",
            StorageName: "SD Card 2",
            DisplayLabel: "microSD",
            RootPath: @"\SD Card 2",
            MusicSubFolder: "",
            Kind: DeviceStorageKind.MicroSd,
            Connection: DeviceConnectionKind.Mtp,
            TotalBytes: 128 * gb,
            FreeBytes: 120 * gb));

        var pureMtpWalkman = new FakeDeviceStorage(new DeviceStorageInfo(
            Id: "mtp:walkman:internal",
            DeviceName: "NW-ZX707",
            StorageName: "内部共有ストレージ",
            DisplayLabel: "内蔵",
            RootPath: @"\内部共有ストレージ",
            MusicSubFolder: "Music",
            Kind: DeviceStorageKind.Internal,
            Connection: DeviceConnectionKind.Mtp,
            TotalBytes: 64 * gb,
            FreeBytes: 40 * gb));

        var result = CompositeDeviceProvider.DeduplicateAcrossProviders([
            fsInternal, fsSd1, fsSd2, mtpInternal, mtpSd1, mtpSd2, pureMtpWalkman,
        ]);

        // 7件 → FileSystem 3件 + 純粋 MTP 1件 = 4件に名寄せされる
        Assert.Equal(4, result.Count);
        Assert.Equal(3, result.Count(s => s.Info.Connection == DeviceConnectionKind.FileSystem));
        Assert.Single(result, s => s.Info.Connection == DeviceConnectionKind.Mtp && s.Info.Id == "mtp:walkman:internal");

        var enriched = Assert.Single(result, s => s.Info.Id == @"fs:E:\");
        Assert.Equal("Questyle QP1R (E:)", enriched.Info.DeviceName);
        Assert.Equal(DeviceStorageKind.Internal, enriched.Info.Kind);
        Assert.Equal("内蔵", enriched.Info.DisplayLabel);

        // 同一容量の microSD 2 枚とも保持される
        Assert.Contains(result, s => s.Info.Id == @"fs:F:\");
        Assert.Contains(result, s => s.Info.Id == @"fs:G:\");
    }

    [Fact]
    public void RemovableDriveProvider_GuessStorageKind_RecognizesQp1rAndOtherDaps()
    {
        Assert.Equal(DeviceStorageKind.Internal, RemovableDriveProvider.GuessStorageKind("QP1R"));
        Assert.Equal(DeviceStorageKind.Internal, RemovableDriveProvider.GuessStorageKind("Questyle QP2R"));
        Assert.Equal(DeviceStorageKind.Internal, RemovableDriveProvider.GuessStorageKind("Cayin N6ii"));
        Assert.Equal(DeviceStorageKind.Internal, RemovableDriveProvider.GuessStorageKind("WALKMAN"));
        Assert.Equal(DeviceStorageKind.MicroSd, RemovableDriveProvider.GuessStorageKind("TF_CARD_1"));
        Assert.Equal(DeviceStorageKind.RemovableDrive, RemovableDriveProvider.GuessStorageKind("USB_DRIVE"));
    }

    [Fact]
    public void CompositeDeviceProvider_TryExtractDriveLetter_ParsesRootAndParenthesizedFormats()
    {
        Assert.Equal('E', CompositeDeviceProvider.TryExtractDriveLetter(@"E:\"));
        Assert.Equal('F', CompositeDeviceProvider.TryExtractDriveLetter(@"f:\MUSIC"));
        Assert.Equal('G', CompositeDeviceProvider.TryExtractDriveLetter("QP1R (g:)"));
        Assert.Null(CompositeDeviceProvider.TryExtractDriveLetter(@"\Internal Storage"));
    }

    [Fact]
    public void TagCellEvaluator_ClassifiesExistingFetchedOverwriteKeptAndManualEditStates()
    {
        // 1. 未登録（空）
        var empty = TagCellEvaluator.Evaluate(null, null, null, hasManualEdit: false, onlyFillEmpty: true);
        Assert.Equal(TagCellState.Empty, empty.State);
        Assert.False(empty.WillWrite);

        // 2. 既存タグのみ
        var existing = TagCellEvaluator.Evaluate("神前暁", null, null, hasManualEdit: false, onlyFillEmpty: true);
        Assert.Equal(TagCellState.Existing, existing.State);
        Assert.Equal("神前暁", existing.DisplayValue);
        Assert.False(existing.WillWrite);

        // 3. 空欄に新規取得（緑）
        var fetchedNew = TagCellEvaluator.Evaluate("", "畑亜貴", null, hasManualEdit: false, onlyFillEmpty: true);
        Assert.Equal(TagCellState.FetchedNew, fetchedNew.State);
        Assert.Equal("畑亜貴", fetchedNew.DisplayValue);
        Assert.Equal("畑亜貴", fetchedNew.PatchValue);
        Assert.True(fetchedNew.WillWrite);

        // 4. 既存値と取得値が完全一致 → 変更なし（Existing）
        var matched = TagCellEvaluator.Evaluate("神前暁", "神前暁", null, hasManualEdit: false, onlyFillEmpty: false);
        Assert.Equal(TagCellState.Existing, matched.State);
        Assert.False(matched.WillWrite);

        // 5. 既存あり＋別候補あり＋空欄のみ補完ON → 既存保持（水色）＆候補保持
        var kept = TagCellEvaluator.Evaluate("神前暁", "MONACA", null, hasManualEdit: false, onlyFillEmpty: true);
        Assert.Equal(TagCellState.FetchedKeptExisting, kept.State);
        Assert.Equal("神前暁", kept.DisplayValue);
        Assert.Equal("MONACA", kept.PendingCandidateValue);
        Assert.False(kept.WillWrite);
        Assert.Null(kept.PatchValue);

        // 6. 既存あり＋別候補あり＋空欄のみ補完OFF → 上書き予定（アンバー）＆旧値保持
        var overwrite = TagCellEvaluator.Evaluate("神前暁", "MONACA", null, hasManualEdit: false, onlyFillEmpty: false);
        Assert.Equal(TagCellState.FetchedOverwrite, overwrite.State);
        Assert.Equal("MONACA", overwrite.DisplayValue);
        Assert.Equal("神前暁", overwrite.PreviousValue);
        Assert.Equal("MONACA", overwrite.PatchValue);
        Assert.True(overwrite.WillWrite);

        // 7. 手動編集（紫）
        var edited = TagCellEvaluator.Evaluate("神前暁", "MONACA", "神前暁 (MONACA)", hasManualEdit: true, onlyFillEmpty: true);
        Assert.Equal(TagCellState.Edited, edited.State);
        Assert.Equal("神前暁 (MONACA)", edited.DisplayValue);
        Assert.Equal("神前暁", edited.PreviousValue);
        Assert.Equal("神前暁 (MONACA)", edited.PatchValue);
        Assert.True(edited.WillWrite);

        // 8. 手動で既存値に戻した場合は書き込みなし・別候補のみ残る
        var reverted = TagCellEvaluator.Evaluate("神前暁", "MONACA", "神前暁", hasManualEdit: true, onlyFillEmpty: false);
        Assert.Equal(TagCellState.FetchedKeptExisting, reverted.State);
        Assert.Equal("神前暁", reverted.DisplayValue);
        Assert.Equal("MONACA", reverted.PendingCandidateValue);
        Assert.False(reverted.WillWrite);
    }

    private sealed class FakeDeviceStorage : IDeviceStorage
    {
        public FakeDeviceStorage(string id, string name, long freeBytes)
            : this(new DeviceStorageInfo(
                Id: id,
                DeviceName: "TestDAP",
                StorageName: name,
                DisplayLabel: name,
                RootPath: "/" + id,
                MusicSubFolder: "MUSIC",
                Kind: DeviceStorageKind.MicroSd,
                Connection: DeviceConnectionKind.FileSystem,
                TotalBytes: Math.Max(freeBytes, 4L * 1024 * 1024 * 1024),
                FreeBytes: freeBytes))
        {
        }

        public FakeDeviceStorage(DeviceStorageInfo info) => Info = info;

        public DeviceStorageInfo Info { get; }

        public Task<IReadOnlyList<DeviceTrackFile>> ScanTracksAsync(IProgress<int>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<DeviceTrackFile>>([]);
        public Task<FileOpResult> CopyToDeviceAsync(string localSourcePath, string deviceRelativePath, bool verifyCopies, CancellationToken cancellationToken = default)
            => Task.FromResult(new FileOpResult(deviceRelativePath, FileOpOutcome.Done, null));
        public Task<FileOpResult> CopyFromDeviceAsync(string deviceFullPath, string localDestPath, bool verifyCopies, CancellationToken cancellationToken = default)
            => Task.FromResult(new FileOpResult(localDestPath, FileOpOutcome.Done, null));
        public Task DeleteFromDeviceAsync(string deviceFullPath, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
        public Task<FileOpResult> ReplaceOnDeviceAsync(string localSourcePath, string existingDeviceFilePath, string runId, bool verifyCopies = true, CancellationToken cancellationToken = default)
            => Task.FromResult(new FileOpResult(existingDeviceFilePath, FileOpOutcome.Done, null));
    }
}
