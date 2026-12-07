using System.Text;
using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class HealthAndDapProTests
{
    [Fact]
    public void AudioFormats_DetectsOffVocalTvSize_AndReadsImageDimensions()
    {
        Assert.True(AudioFormats.IsOffVocalOrInstrumental("紅蓮華 -Instrumental-"));
        Assert.True(AudioFormats.IsOffVocalOrInstrumental("恋愛サーキュレーション (Off Vocal Ver.)"));
        Assert.True(AudioFormats.IsOffVocalOrInstrumental("残酷な天使のテーゼ (カラオケ)"));
        Assert.False(AudioFormats.IsOffVocalOrInstrumental("紅蓮華"));

        Assert.True(AudioFormats.IsTvOrShortSize("紅蓮華 (TV Size)"));
        Assert.True(AudioFormats.IsTvOrShortSize("Opening Theme [Game Size]"));
        Assert.False(AudioFormats.IsTvOrShortSize("紅蓮華"));

        var pngDims = AudioFormats.ReadImageDimensions(AudioTestFactory.MinimalPng);
        Assert.NotNull(pngDims);
        Assert.Equal((1, 1, false), pngDims!.Value);

        var jpgDims = AudioFormats.ReadImageDimensions(AudioTestFactory.MinimalJpeg);
        Assert.NotNull(jpgDims);
        Assert.Equal((1, 1, false), jpgDims!.Value);
    }

    [Fact]
    public void QualityDuplicates_PrunesLossyWhileKeepingBothCdAndHiRes()
    {
        // 同一曲の 3 バージョン: ハイレゾ (24bit/96kHz), CD (16bit/44.1kHz), MP3 (192kbps)
        var hiRes = MakeSyntheticTrack("/lib/hires/01.flac", "残酷な天使のテーゼ", "高橋洋子", AudioQualityTier.HiRes, "FLAC", 96000, 24, 2800, 245.0, 50_000_000);
        var cd    = MakeSyntheticTrack("/lib/cd/01.flac",    "残酷な天使のテーゼ", "高橋洋子", AudioQualityTier.Lossless, "FLAC", 44100, 16, 1000, 245.5, 25_000_000);
        var mp3   = MakeSyntheticTrack("/lib/mp3/01.mp3",    "残酷な天使のテーゼ", "高橋洋子", AudioQualityTier.Lossy, "MP3", 44100, null, 192, 244.8, 5_000_000);
        // 同じタイトルでも曲長が大きく違う TV Size (90秒) は別扱いされること
        var tvMp3 = MakeSyntheticTrack("/lib/tv/01.mp3",     "残酷な天使のテーゼ", "高橋洋子", AudioQualityTier.Lossy, "MP3", 44100, null, 192, 90.0, 2_000_000);

        var svc = new LibraryHealthService();

        // 方針 1: ロッシーのみ足切り（CD と ハイレゾは両方残す！）
        var groups1 = svc.DetectQualityDuplicates([hiRes, cd, mp3, tvMp3], QualityPrunePolicy.LossyOnlyKeepCdAndHiRes);
        var g1 = Assert.Single(groups1);
        Assert.Equal(3, g1.Items.Count); // TV Size (90s) は巻き込まない
        Assert.False(g1.Items.Single(i => i.Track.CurrentPath == hiRes.CurrentPath).RecommendedPrune);
        Assert.False(g1.Items.Single(i => i.Track.CurrentPath == cd.CurrentPath).RecommendedPrune);   // CD も保持！
        Assert.True(g1.Items.Single(i => i.Track.CurrentPath == mp3.CurrentPath).RecommendedPrune);   // MP3 のみ足切り！

        // 方針 2: 最上位音質 1 曲のみ残す（ハイレゾがあれば CD も足切り対象）
        var groups2 = svc.DetectQualityDuplicates([hiRes, cd, mp3], QualityPrunePolicy.KeepHighestOnly);
        var g2 = Assert.Single(groups2);
        Assert.False(g2.Items.Single(i => i.Track.CurrentPath == hiRes.CurrentPath).RecommendedPrune);
        Assert.True(g2.Items.Single(i => i.Track.CurrentPath == cd.CurrentPath).RecommendedPrune);
        Assert.True(g2.Items.Single(i => i.Track.CurrentPath == mp3.CurrentPath).RecommendedPrune);
    }

    [Fact]
    public void MojibakeRepair_RestoresShiftJisAndUtf8MisdecodedJapanese()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var sjis = Encoding.GetEncoding(932);
        var cp1252 = Encoding.GetEncoding(1252);

        // Shift-JIS の "アニメ音楽" を CP1252 誤読した文字列を生成
        var sjisBytes = sjis.GetBytes("アニメ音楽");
        var brokenSjis = cp1252.GetString(sjisBytes);
        Assert.Equal("アニメ音楽", LibraryHealthService.TryRepairMojibake(brokenSjis));

        // UTF-8 の "神前暁" を Latin-1 誤読した文字列を生成
        var utf8Bytes = Encoding.UTF8.GetBytes("神前暁");
        var brokenUtf8 = Encoding.Latin1.GetString(utf8Bytes);
        Assert.Equal("神前暁", LibraryHealthService.TryRepairMojibake(brokenUtf8));

        // 正常な日本語や英語は null（誤爆しない）
        Assert.Null(LibraryHealthService.TryRepairMojibake("残酷な天使のテーゼ"));
        Assert.Null(LibraryHealthService.TryRepairMojibake("Kind of Blue"));
    }

    [Fact]
    public async Task AlbumIntegrity_DetectsMissingTracksLowResArtBrokenCue_AndOrganizeRewritesCueFileLine()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");
        var albDir = Path.Combine(input, "Alb");

        // Track 1 と Track 3 のみ作成（#2 が欠番！）、1x1 極小カバー、参照切れ CUE
        AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "raw01.wav"),
            title: "First", artist: "Artist", albumArtist: "Artist", album: "「作品X」オリジナルサウンドトラック",
            year: 2024, trackNumber: 1, sampleSeed: 1);
        AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "raw03.wav"),
            title: "Third", artist: "Artist", albumArtist: "Artist", album: "「作品X」オリジナルサウンドトラック",
            year: 2024, trackNumber: 3, sampleSeed: 3);
        File.WriteAllBytes(Path.Combine(albDir, "cover.jpg"), AudioTestFactory.MinimalJpeg);
        File.WriteAllText(Path.Combine(albDir, "album.cue"),
            "FILE \"raw01.wav\" WAVE\n  TRACK 01 AUDIO\nFILE \"missing_02.wav\" WAVE\n  TRACK 02 AUDIO\n",
            Encoding.UTF8);

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        // まず DRY_RUN で DB 登録し、完全性チェッカーが 3 種類の問題をすべて検出することを確認
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = input, OutputDirectory = "", Mode = OperationMode.DryRun });
        var libSvc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var libTracks = await libSvc.LoadAsync();

        var health = new LibraryHealthService();
        var issues = health.AnalyzeAlbumIntegrity(libTracks, new AtlMetadataExtractor(), minCoverResolutionPx: 500);
        var issue = Assert.Single(issues);
        Assert.True(issue.HasMissingTracks);
        Assert.True(issue.HasArtworkProblem);
        Assert.True(issue.HasBrokenCue);

        // 作品シリーズ推測も "作品X" になること
        var series = health.AnalyzeSeriesGrouping(libTracks);
        Assert.Equal("作品X", Assert.Single(series).SuggestedSeries);

        // 次にリネーム付き COPY を実行 → 整理先 album.cue の FILE "raw01.wav" が "01 - First.wav" に自動追従すること！
        var copyRes = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory         = input,
            OutputDirectory        = output,
            FolderTemplate         = "{albumartist}/{album}",
            FileNameTemplate       = "{track} - {title}",
            Mode                   = OperationMode.Copy,
            IncludeAlbumCompanions = true,
            ExportEmbeddedCoverArt = false,
        });

        var outCue = Path.Combine(output, "Artist", "「作品X」オリジナルサウンドトラック", "album.cue");
        Assert.True(File.Exists(outCue));
        var cueContent = File.ReadAllText(outCue);
        Assert.Contains("FILE \"01 - First.wav\" WAVE", cueContent);
        // 元ファイルの CUE は書き換えられていないこと
        Assert.Contains("FILE \"raw01.wav\" WAVE", File.ReadAllText(Path.Combine(albDir, "album.cue")));

        // 書き換え後 CUE でも Undo で綺麗に取り消せること（ジャーナルハッシュも更新されているため）
        var undoRes = await undo.UndoAsync(copyRes.RunId, output);
        Assert.Equal(0, undoRes.Failed);
        Assert.False(File.Exists(outCue));
    }

    [Fact]
    public async Task ReplayGainAnalyzer_MeasuresWavAndWritesTagsWithUndo()
    {
        using var tmp = new TempDir();
        var lib = tmp.Combine("rg_lib");
        var wav = AudioTestFactory.CreateTaggedWav(Path.Combine(lib, "01.wav"),
            title: "Loud Track", artist: "Artist", albumArtist: "Artist", album: "TestAlbum",
            year: 2025, trackNumber: 1, sampleRate: 44100, bitDepth: 16, sampleSeed: 10);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        using var tagHistory = new TagHistoryRepository(tmp.Combine("tag_rg.db"));

        await useCase.ExecuteAsync(new AppSettings { InputDirectory = lib, OutputDirectory = "", Mode = OperationMode.DryRun });
        var libSvc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var tracks = await libSvc.LoadAsync();

        var analyzer = new ReplayGainAnalyzer(new WavPcmSampleDecoder());
        var enrich = new MetadataEnrichmentService(new AtlTagWriter(), tagHistory, assets, new Normalizer(), journal);

        var res = await enrich.AnalyzeAndApplyReplayGainAsync(tracks, analyzer, onlyMissingReplayGain: true);
        Assert.Equal(1, res.UpdatedTracks);
        Assert.Equal(0, res.FailedTracks);

        var after = AtlMetadataExtractor.ExtractOne(wav).Data!;
        Assert.False(string.IsNullOrWhiteSpace(after.ReplayGainTrackGain));
        Assert.EndsWith(" dB", after.ReplayGainTrackGain);
        Assert.False(string.IsNullOrWhiteSpace(after.ReplayGainAlbumGain));

        // Undo で元に戻る
        var undoRes = await enrich.UndoLastTagBatchAsync();
        Assert.Equal(1, undoRes.RestoredTracks);
    }

    [Fact]
    public async Task DapEnhancements_OptimizesArtwork_ConvertsPlaylist_AndAutoSplitsByCapacity()
    {
        using var tmp = new TempDir();
        var pcLib = tmp.Combine("pc");
        var sdDir = tmp.Combine("sd");
        Directory.CreateDirectory(Path.Combine(sdDir, "MUSIC"));

        var alb = Path.Combine(pcLib, "Artist", "Album");
        var wav1 = AudioTestFactory.CreateTaggedWav(Path.Combine(alb, "01 - Song.wav"),
            title: "Song", artist: "Artist", albumArtist: "Artist", album: "Album", year: 2025, sampleSeed: 1);
        File.WriteAllBytes(Path.Combine(alb, "cover.png"), AudioTestFactory.MinimalPng);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        await useCase.ExecuteAsync(new AppSettings { InputDirectory = pcLib, OutputDirectory = "", Mode = OperationMode.DryRun });

        var libSvc = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var tracks = await libSvc.LoadAsync();

        var sdStorage = FileSystemDeviceStorage.FromFolder(sdDir, "microSD", DeviceStorageKind.MicroSd, "DAP", "MUSIC");
        var fakeOptimizer = new FakeJpegOptimizer();
        var sync = new PlayerSyncService(new PathResolver(new Normalizer()), journal, fakeOptimizer);

        // 1. DAP ジャケ最適化オン: PC の cover.png はそのまま、DAP 側には最適化された cover.jpg が転送される
        var trRes = await sync.TransferLibraryToStorageAsync(
            tracks, sdStorage, pcLib, includeCompanions: true, verifyCopies: true,
            optimizeArtworkForDap: true, maxArtworkSizePx: 800);
        Assert.Equal(1, trRes.CopiedTracks);
        Assert.True(File.Exists(Path.Combine(alb, "cover.png"))); // PC 原本は無傷
        Assert.True(File.Exists(Path.Combine(sdDir, "MUSIC", "Artist", "Album", "cover.jpg"))); // DAP は最適化 JPEG！

        // 2. プレイリスト相対パス変換転送
        var plPath = tmp.Combine("favorites.m3u8");
        File.WriteAllText(plPath, $"#EXTM3U\n#EXTINF:1,Song\n{wav1}\n", Encoding.UTF8);
        var (conv, upload) = await sync.TransferPlaylistToStorageAsync(plPath, sdStorage, tracks, null, pcLib);
        Assert.Equal(1, conv.MatchedTracks);
        Assert.NotNull(upload);
        var dapPl = Path.Combine(sdDir, "MUSIC", "favorites.m3u8");
        Assert.True(File.Exists(dapPl));
        Assert.Contains("Artist/Album/01 - Song.wav", File.ReadAllText(dapPl));

        // 3. 複数ストレージの空き容量自動振り分け
        var s1 = new FakeCapacityStorage("int", "内蔵", freeBytes: 1500);
        var s2 = new FakeCapacityStorage("sd", "microSD", freeBytes: 5000);
        var tA = MakeSyntheticTrack("/a.flac", "A", "Art", AudioQualityTier.Lossless, "FLAC", 44100, 16, 1000, 100, 1000);
        var tB = MakeSyntheticTrack("/b.flac", "B", "Art", AudioQualityTier.Lossless, "FLAC", 44100, 16, 1000, 100, 1000);
        var plan = PlayerSyncService.PlanAutoSplitAcrossStorages([tA, tB], [s1, s2], reserveFreeBytesPerStorage: 0);
        Assert.Single(plan[0].Assigned); // 1000B は内蔵に入る
        Assert.Single(plan[1].Assigned); // 次の 1000B は内蔵に収まらず microSD へ自動振り分け！
    }

    private static LibraryTrack MakeSyntheticTrack(
        string path, string title, string artist, AudioQualityTier tier, string format,
        int sampleRate, int? bitDepth, int bitrate, double durationSec, long fileSize)
    {
        var asset = new TrackAsset
        {
            SourcePath = path,
            FileSize = fileSize,
            Metadata = new Domain.ValueObjects.AudioMetadata
            {
                Title = title,
                Artist = artist,
                AlbumArtist = artist,
                Album = "Album",
                FormatLabel = format,
                SampleRate = sampleRate,
                BitDepth = bitDepth,
                Bitrate = bitrate,
                DurationSeconds = durationSec,
                IsLossless = tier != AudioQualityTier.Lossy,
            },
        };
        return new LibraryTrack(asset, path, Exists: true, artist, artist, "Album", title, 2024, "Anime", format, tier,
            AudioFormats.FormatSpec(tier, bitDepth, sampleRate, bitrate), 0, null, null, false, false);
    }

    private sealed class FakeJpegOptimizer : ICoverArtOptimizer
    {
        public byte[]? OptimizeToBaselineJpeg(byte[] sourceBytes, int maxDimensionPx = 800, int jpegQuality = 90) =>
            AudioTestFactory.MinimalJpeg;
    }

    private sealed class FakeCapacityStorage(string id, string name, long freeBytes) : IDeviceStorage
    {
        public DeviceStorageInfo Info { get; } = new(id, "DAP", name, name, "/", "MUSIC", DeviceStorageKind.Internal, DeviceConnectionKind.FileSystem, freeBytes * 2, freeBytes);
        public Task<IReadOnlyList<DeviceTrackFile>> ScanTracksAsync(IProgress<int>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<DeviceTrackFile>>([]);
        public Task<FileOpResult> CopyFromDeviceAsync(string deviceFilePath, string localDestinationPath, bool verifyCopies = true, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<FileOpResult> CopyToDeviceAsync(string localSourcePath, string deviceRelativePath, bool verifyCopies = true, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task DeleteFromDeviceAsync(string deviceFilePath, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<FileOpResult> ReplaceOnDeviceAsync(string localSourcePath, string existingDeviceFilePath, string runId, bool verifyCopies = true, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }

    [Fact]
    public async Task CueRewrite_OnMove_KeepsOriginalCueAndUndoRestoresEverything()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");
        var albDir = Path.Combine(input, "Alb");
        var wav = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "raw01.wav"),
            title: "First", artist: "Artist", albumArtist: "Artist", album: "Album",
            year: 2024, trackNumber: 1, sampleSeed: 11);
        var cue = Path.Combine(albDir, "album.cue");
        const string original = "FILE \"raw01.wav\" WAVE\n  TRACK 01 AUDIO\n";
        File.WriteAllText(cue, original, new UTF8Encoding(false));

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory = input, OutputDirectory = output,
            FolderTemplate = "{albumartist}/{album}", FileNameTemplate = "{track} - {title}",
            Mode = OperationMode.Move, IncludeAlbumCompanions = true, ExportEmbeddedCoverArt = false,
        });
        Assert.Equal(0, res.TotalErrors);

        var outCue = Path.Combine(output, "Artist", "Album", "album.cue");
        Assert.Contains("FILE \"01 - First.wav\" WAVE", File.ReadAllText(outCue));
        Assert.Equal(original, File.ReadAllText(cue)); // 書き換える CUE は MOVE でもコピーにして、元は無傷で残す
        Assert.False(File.Exists(wav));

        var undoRes = await undo.UndoAsync(res.RunId, output);
        Assert.Equal(0, undoRes.Failed);
        Assert.True(File.Exists(wav));
        Assert.False(File.Exists(outCue));
        Assert.Equal(original, File.ReadAllText(cue));
    }

    [Fact]
    public async Task CueRewrite_InPlace_UndoRestoresOriginalCueContent()
    {
        using var tmp = new TempDir();
        var root   = tmp.Combine("lib");
        var albDir = Path.Combine(root, "Artist", "Album");
        var wav = AudioTestFactory.CreateTaggedWav(Path.Combine(albDir, "raw01.wav"),
            title: "First", artist: "Artist", albumArtist: "Artist", album: "Album",
            year: 2024, trackNumber: 1, sampleSeed: 12);
        var cue = Path.Combine(albDir, "album.cue");
        const string original = "FILE \"raw01.wav\" WAVE\n  TRACK 01 AUDIO\n";
        File.WriteAllText(cue, original, new UTF8Encoding(false));

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory = root, OutputDirectory = root,
            FolderTemplate = "{albumartist}/{album}", FileNameTemplate = "{track} - {title}",
            Mode = OperationMode.Move, AllowInPlaceMove = true,
            IncludeAlbumCompanions = true, ExportEmbeddedCoverArt = false,
        });
        Assert.Equal(0, res.TotalErrors);
        Assert.True(File.Exists(Path.Combine(albDir, "01 - First.wav")));
        Assert.Contains("FILE \"01 - First.wav\" WAVE", File.ReadAllText(cue)); // その場で参照を更新

        var undoRes = await undo.UndoAsync(res.RunId, root);
        Assert.Equal(0, undoRes.Failed);
        Assert.True(File.Exists(wav));
        Assert.Equal(original, File.ReadAllText(cue)); // 「元に戻す」で書き換え前の CUE に戻る
    }
}
