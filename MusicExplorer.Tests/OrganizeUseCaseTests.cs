using System.Text;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class OrganizeUseCaseTests
{
    [Fact]
    public async Task Copy_RenamesLyricsSidecars_TransfersAlbumCompanions_AndExportsEmbeddedCoverAndLyrics()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");

        // Album 1: 外部カバー(AlbumArt.jpg)・.cue・.log・.pdf と外部 .lrc 歌詞あり
        var alb1 = Path.Combine(input, "Alb1");
        var t1 = AudioTestFactory.CreateTaggedWav(
            Path.Combine(alb1, "raw01.wav"),
            title: "So What", artist: "Miles Davis", albumArtist: "Miles Davis",
            album: "Kind of Blue", year: 1959, trackNumber: 1, sampleRate: 96000, bitDepth: 24, sampleSeed: 1);
        File.WriteAllText(Path.Combine(alb1, "raw01.lrc"), "[00:01.00] So What lyrics\n", Encoding.UTF8);
        File.WriteAllBytes(Path.Combine(alb1, "AlbumArt.jpg"), AudioTestFactory.MinimalJpeg);
        File.WriteAllText(Path.Combine(alb1, "album.cue"), "FILE \"raw01.wav\" WAVE\n");
        File.WriteAllText(Path.Combine(alb1, "rip.log"), "EAC Rip Log OK\n");
        File.WriteAllBytes(Path.Combine(alb1, "booklet.pdf"), [0x25, 0x50, 0x44, 0x46]);

        // Album 2: 外部カバー無し・外部歌詞無しだが、埋め込み PNG ジャケと埋め込み同期歌詞あり
        var alb2 = Path.Combine(input, "Alb2");
        AudioTestFactory.CreateTaggedWav(
            Path.Combine(alb2, "track01.wav"),
            title: "Waltz for Debby", artist: "Bill Evans", albumArtist: "Bill Evans",
            album: "Waltz for Debby", year: 1961, trackNumber: 1, sampleRate: 44100, bitDepth: 16,
            embeddedArt: AudioTestFactory.MinimalPng,
            syncedLyrics: [(5000, "In her own sweet world")],
            sampleSeed: 2);

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var settings = new AppSettings
        {
            InputDirectory           = input,
            OutputDirectory          = output,
            FolderTemplate           = "{quality}/{albumartist}/{year} - {album}",
            FileNameTemplate         = "{track} - {title}",
            Mode                     = OperationMode.Copy,
            IncludeLyricsSidecars    = true,
            ExportEmbeddedLyrics     = true,
            IncludeAlbumCompanions   = true,
            ExportEmbeddedCoverArt   = true,
            StandardizeCoverFileName = true,
            CoverArtBaseName         = "cover",
            VerifyCopies             = true,
        };

        var result = await useCase.ExecuteAsync(settings);

        Assert.Equal(2, result.TotalScanned);
        Assert.Equal(2, result.TotalProcessed);
        Assert.Equal(0, result.TotalErrors);

        // Album 1 の確認: 楽曲リネーム + .lrc 追従リネーム + アルバム付属 + 標準名 cover.jpg
        var outAlb1 = Path.Combine(output, "HiRes", "Miles Davis", "1959 - Kind of Blue");
        Assert.True(File.Exists(Path.Combine(outAlb1, "01 - So What.wav")));
        Assert.True(File.Exists(Path.Combine(outAlb1, "01 - So What.lrc")));
        Assert.True(File.Exists(Path.Combine(outAlb1, "AlbumArt.jpg")));
        Assert.True(File.Exists(Path.Combine(outAlb1, "cover.jpg"))); // StandardizeCoverFileName で生成
        Assert.True(File.Exists(Path.Combine(outAlb1, "album.cue")));
        Assert.True(File.Exists(Path.Combine(outAlb1, "rip.log")));
        Assert.True(File.Exists(Path.Combine(outAlb1, "booklet.pdf")));
        // CUE ありでリネームしたときの注意ログが出ていること
        Assert.Contains(result.Log, l => l.Level == LogLevel.Warning && l.Message.Contains("CUE"));

        // Album 2 の確認: 埋め込み PNG ジャケ → cover.png、埋め込み同期歌詞 → 01 - Waltz for Debby.lrc
        var outAlb2 = Path.Combine(output, "Lossless", "Bill Evans", "1961 - Waltz for Debby");
        Assert.True(File.Exists(Path.Combine(outAlb2, "01 - Waltz for Debby.wav")));
        Assert.True(File.Exists(Path.Combine(outAlb2, "cover.png")));
        Assert.Equal(AudioTestFactory.MinimalPng, File.ReadAllBytes(Path.Combine(outAlb2, "cover.png")));
        var exportedLrc = Path.Combine(outAlb2, "01 - Waltz for Debby.lrc");
        Assert.True(File.Exists(exportedLrc));
        Assert.Contains("[00:05.00]In her own sweet world", File.ReadAllText(exportedLrc));

        Assert.Equal(1, result.TransferredLyricsCount);
        Assert.Equal(1, result.ExportedLyricsCount);
        Assert.Equal(1, result.ExportedCoverArtCount);

        // 再実行は冪等（スキップされ二重作成されない）
        var rerun = await useCase.ExecuteAsync(settings);
        Assert.Equal(0, rerun.TotalProcessed);
        Assert.Equal(2, rerun.TotalSkipped);
        Assert.Equal(0, rerun.ExportedCoverArtCount);
        Assert.Equal(0, rerun.ExportedLyricsCount);

        // Undo でコピーした曲・付属・自動書き出しした cover.png / .lrc まですべて綺麗に戻る！
        var undoRes = await undo.UndoAsync(result.RunId, output);
        Assert.Equal(0, undoRes.Failed);
        Assert.False(File.Exists(Path.Combine(outAlb1, "01 - So What.wav")));
        Assert.False(File.Exists(Path.Combine(outAlb1, "01 - So What.lrc")));
        Assert.False(File.Exists(Path.Combine(outAlb1, "cover.jpg")));
        Assert.False(File.Exists(Path.Combine(outAlb2, "cover.png")));
        Assert.False(File.Exists(exportedLrc));
    }

    [Fact]
    public async Task Move_WithCleanEmptySourceFolders_MovesAlbumAndCleansEmptyDir_AndUndoRestoresAll()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");
        var albDir = Path.Combine(input, "UnsortedAlbum");

        var srcWav = AudioTestFactory.CreateTaggedWav(
            Path.Combine(albDir, "01.wav"),
            title: "Rain", artist: "Ryuichi Sakamoto", albumArtist: "Ryuichi Sakamoto",
            album: "1996", year: 1996, trackNumber: 1, sampleRate: 44100, bitDepth: 16, sampleSeed: 7);
        var srcLrc = Path.Combine(albDir, "01.lrc");
        var srcCover = Path.Combine(albDir, "cover.jpg");
        File.WriteAllText(srcLrc, "[00:00.00] Rain\n");
        File.WriteAllBytes(srcCover, AudioTestFactory.MinimalJpeg);

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var result = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory          = input,
            OutputDirectory         = output,
            FolderTemplate          = "{albumartist}/{year} - {album}",
            FileNameTemplate        = "{track} - {title}",
            Mode                    = OperationMode.Move,
            IncludeLyricsSidecars   = true,
            IncludeAlbumCompanions  = true,
            CleanEmptySourceFolders = true,
            VerifyCopies            = true,
        });

        Assert.Equal(1, result.TotalProcessed);
        Assert.False(Directory.Exists(albDir)); // 曲・歌詞・cover.jpg すべて移動後に空フォルダ削除！
        Assert.True(Directory.Exists(input));   // 入力ルート自体は残る

        var outDir = Path.Combine(output, "Ryuichi Sakamoto", "1996 - 1996");
        Assert.True(File.Exists(Path.Combine(outDir, "01 - Rain.wav")));
        Assert.True(File.Exists(Path.Combine(outDir, "01 - Rain.lrc")));
        Assert.True(File.Exists(Path.Combine(outDir, "cover.jpg")));

        // Undo で元のフォルダ・ファイル名へ完全復元！
        var undoRes = await undo.UndoAsync(result.RunId, output);
        Assert.Equal(3, undoRes.Restored);
        Assert.True(File.Exists(srcWav));
        Assert.True(File.Exists(srcLrc));
        Assert.True(File.Exists(srcCover));
    }

    [Fact]
    public async Task MixedFlatFolder_DoesNotPolluteAlbumsWithAmbiguousFolderCompanions()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("flat_inbox");
        var output = tmp.Combine("out");

        // 1つのフラットフォルダに異なる2アルバムの曲が混在＋曖昧な cover.jpg が1枚ある
        AudioTestFactory.CreateTaggedWav(
            Path.Combine(input, "a.wav"),
            title: "Track A", artist: "Artist A", albumArtist: "Artist A", album: "Album A", year: 2020, sampleSeed: 10);
        AudioTestFactory.CreateTaggedWav(
            Path.Combine(input, "b.wav"),
            title: "Track B", artist: "Artist B", albumArtist: "Artist B", album: "Album B", year: 2021, sampleSeed: 20);
        var ambiguousCover = Path.Combine(input, "cover.jpg");
        File.WriteAllBytes(ambiguousCover, AudioTestFactory.MinimalJpeg);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory         = input,
            OutputDirectory        = output,
            FolderTemplate         = "{albumartist}/{album}",
            Mode                   = OperationMode.Move,
            IncludeAlbumCompanions = true,
            ExportEmbeddedCoverArt = false,
        });

        Assert.Equal(2, res.TotalProcessed);
        // 曖昧な cover.jpg は元フォルダに安全に残され、どちらのアルバムにも誤配布されない
        Assert.True(File.Exists(ambiguousCover));
        Assert.False(File.Exists(Path.Combine(output, "Artist A", "Album A", "cover.jpg")));
        Assert.False(File.Exists(Path.Combine(output, "Artist B", "Album B", "cover.jpg")));
        Assert.Contains(res.Log, l => l.Level == LogLevel.Warning && l.Message.Contains("複数のアルバム先"));
    }

    [Fact]
    public async Task DryRun_TouchesNothing_AndFiltersByQualityAndYear()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");

        AudioTestFactory.CreateTaggedWav(
            Path.Combine(input, "hires.wav"),
            title: "HiRes Song", artist: "Artist", albumArtist: "Artist", album: "Modern", year: 2023,
            sampleRate: 96000, bitDepth: 24, sampleSeed: 3);
        AudioTestFactory.CreateTaggedWav(
            Path.Combine(input, "cd.wav"),
            title: "CD Song", artist: "Artist", albumArtist: "Artist", album: "Old", year: 1995,
            sampleRate: 44100, bitDepth: 16, sampleSeed: 4);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory  = input,
            OutputDirectory = output,
            Mode            = OperationMode.DryRun,
            QualityFilter   = AudioQualityFilter.HiResAndAbove,
            FilterStartYear = 2000,
        });

        Assert.Equal(2, res.TotalScanned);
        Assert.Equal(1, res.TotalProcessed);
        Assert.Equal(1, res.TotalFiltered);
        Assert.False(Directory.Exists(output)); // DRY_RUN は保存先すら作らない
    }

    [Fact]
    public async Task Undo_PreservesUserModifiedCreatedCoverFile()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");

        AudioTestFactory.CreateTaggedWav(
            Path.Combine(input, "01.wav"),
            title: "Song", artist: "Artist", albumArtist: "Artist", album: "Album", year: 2024,
            embeddedArt: AudioTestFactory.MinimalJpeg, sampleSeed: 9);

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory         = input,
            OutputDirectory        = output,
            FolderTemplate         = "{albumartist}/{album}",
            Mode                   = OperationMode.Copy,
            ExportEmbeddedCoverArt = true,
            CoverArtBaseName       = "cover",
        });

        var coverPath = Path.Combine(output, "Artist", "Album", "cover.jpg");
        Assert.True(File.Exists(coverPath));

        // ユーザーが cover.jpg を高解像度版に差し替えたケース
        File.WriteAllBytes(coverPath, AudioTestFactory.MinimalPng);

        var undoRes = await undo.UndoAsync(res.RunId, output);
        Assert.True(File.Exists(coverPath)); // 変更されたファイルは絶対に消さない！
        Assert.Equal(1, undoRes.Skipped);
    }

    [Fact]
    public async Task Copy_DistinguishesTrackLyricsTxtFromAlbumInfoTxt_AndHandlesDoubleExtensionLrc()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");
        var alb    = Path.Combine(input, "Alb");

        AudioTestFactory.CreateTaggedWav(
            Path.Combine(alb, "01_raw.wav"),
            title: "Blue in Green", artist: "Miles Davis", albumArtist: "Miles Davis",
            album: "Kind of Blue", year: 1959, trackNumber: 1, sampleSeed: 11);
        File.WriteAllText(Path.Combine(alb, "01_raw.wav.lrc"), "[00:00.00] Double ext LRC\n");
        File.WriteAllText(Path.Combine(alb, "01_raw.txt"), "Track plain lyrics\n");
        File.WriteAllText(Path.Combine(alb, "info.txt"), "Album liner notes\n");

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory         = input,
            OutputDirectory        = output,
            FolderTemplate         = "{albumartist}/{album}",
            FileNameTemplate       = "{track} - {title}",
            Mode                   = OperationMode.Copy,
            IncludeLyricsSidecars  = true,
            IncludeAlbumCompanions = true,
            ExportEmbeddedCoverArt = false,
        });

        var outDir = Path.Combine(output, "Miles Davis", "Kind of Blue");
        Assert.True(File.Exists(Path.Combine(outDir, "01 - Blue in Green.wav")));
        Assert.True(File.Exists(Path.Combine(outDir, "01 - Blue in Green.wav.lrc")));
        Assert.True(File.Exists(Path.Combine(outDir, "01 - Blue in Green.txt")));
        Assert.True(File.Exists(Path.Combine(outDir, "info.txt")));
        Assert.Equal(2, res.TransferredLyricsCount);
        Assert.Equal(1, res.TransferredAlbumCompanionsCount);
    }

    [Fact]
    public async Task Move_InPlace_ReorganizesSameRootFolder_SkipsAlreadyOrganized_CleansEmptySubfolders_AndUndoRestores()
    {
        using var tmp = new TempDir();
        var root = tmp.Combine("music_root");

        // 1. 未整理のサブフォルダにあるアルバム（曲 + .lrc + cover.jpg）
        var messyDir = Path.Combine(root, "Unsorted_Downloads");
        var messyWav = AudioTestFactory.CreateTaggedWav(
            Path.Combine(messyDir, "raw_01.wav"),
            title: "So What", artist: "Miles Davis", albumArtist: "Miles Davis",
            album: "Kind of Blue", year: 1959, trackNumber: 1, sampleRate: 96000, bitDepth: 24, sampleSeed: 31);
        var messyLrc = Path.Combine(messyDir, "raw_01.lrc");
        var messyCover = Path.Combine(messyDir, "cover.jpg");
        File.WriteAllText(messyLrc, "[00:00.00] So What\n", Encoding.UTF8);
        File.WriteAllBytes(messyCover, AudioTestFactory.MinimalJpeg);

        // 2. 既に正しい配置になっているアルバム（スキップされてそのまま残るべき）
        var organizedDir = Path.Combine(root, "Bill Evans", "1961 - Waltz for Debby");
        var organizedWav = AudioTestFactory.CreateTaggedWav(
            Path.Combine(organizedDir, "01 - Waltz for Debby.wav"),
            title: "Waltz for Debby", artist: "Bill Evans", albumArtist: "Bill Evans",
            album: "Waltz for Debby", year: 1961, trackNumber: 1, sampleRate: 44100, bitDepth: 16, sampleSeed: 32);
        var organizedLrc = Path.Combine(organizedDir, "01 - Waltz for Debby.lrc");
        var organizedCover = Path.Combine(organizedDir, "cover.jpg");
        File.WriteAllText(organizedLrc, "[00:00.00] Waltz\n", Encoding.UTF8);
        File.WriteAllBytes(organizedCover, AudioTestFactory.MinimalPng);

        var (useCase, assets, journal, history, undo) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        var res = await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory          = root,
            OutputDirectory         = root,
            FolderTemplate          = "{albumartist}/{year} - {album}",
            FileNameTemplate        = "{track} - {title}",
            Mode                    = OperationMode.Move,
            AllowInPlaceMove        = true,
            FastDirectMove          = true,
            IncludeLyricsSidecars   = true,
            IncludeAlbumCompanions  = true,
            CleanEmptySourceFolders = true,
            ExportEmbeddedCoverArt  = false,
        });

        Assert.Equal(2, res.TotalScanned);
        Assert.Equal(1, res.TotalProcessed); // 未整理の1曲のみ移動
        Assert.Equal(1, res.TotalSkipped);   // 既に所定位置の1曲はスキップ
        Assert.Equal(0, res.TotalErrors);

        // 未整理アルバムが同じルート内の正しい構成へ移動され、空フォルダが片付いていること
        var destDir = Path.Combine(root, "Miles Davis", "1959 - Kind of Blue");
        Assert.True(File.Exists(Path.Combine(destDir, "01 - So What.wav")));
        Assert.True(File.Exists(Path.Combine(destDir, "01 - So What.lrc")));
        Assert.True(File.Exists(Path.Combine(destDir, "cover.jpg")));
        Assert.False(Directory.Exists(messyDir));
        Assert.True(Directory.Exists(root));

        // 既に整理済みだったアルバムはそのまま無傷
        Assert.True(File.Exists(organizedWav));
        Assert.True(File.Exists(organizedLrc));
        Assert.True(File.Exists(organizedCover));

        // Undo で元の未整理フォルダへ復元可能
        var undoRes = await undo.UndoAsync(res.RunId, root);
        Assert.Equal(0, undoRes.Failed);
        Assert.True(File.Exists(messyWav));
        Assert.True(File.Exists(messyLrc));
        Assert.True(File.Exists(messyCover));
    }

    [Fact]
    public void SettingsValidator_AllowInPlaceMove_ControlsSameFolderValidation()
    {
        using var tmp = new TempDir();
        var root = tmp.Combine("same_dir");
        Directory.CreateDirectory(root);
        var resolver = new PathResolver(new Normalizer());

        // AllowInPlaceMove = false の MOVE はエラー
        var disallowed = SettingsValidator.Validate(new AppSettings
        {
            InputDirectory   = root,
            OutputDirectory  = root,
            Mode             = OperationMode.Move,
            AllowInPlaceMove = false,
        }, resolver, checkWritable: false);
        Assert.False(disallowed.IsValid);

        // AllowInPlaceMove = true の MOVE は警告のみで許可
        var allowed = SettingsValidator.Validate(new AppSettings
        {
            InputDirectory   = root,
            OutputDirectory  = root,
            Mode             = OperationMode.Move,
            AllowInPlaceMove = true,
        }, resolver, checkWritable: false);
        Assert.True(allowed.IsValid);
        Assert.NotEmpty(allowed.Warnings);

        // COPY は AllowInPlaceMove = true でも同一フォルダはエラーのまま
        var copySame = SettingsValidator.Validate(new AppSettings
        {
            InputDirectory   = root,
            OutputDirectory  = root,
            Mode             = OperationMode.Copy,
            AllowInPlaceMove = true,
        }, resolver, checkWritable: false);
        Assert.False(copySame.IsValid);
    }
}
