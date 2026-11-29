using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class LibraryServiceTests
{
    [Fact]
    public async Task LibraryService_LoadsTracksWithCoverLyricsCueLog_AndFiltersCorrectly()
    {
        using var tmp = new TempDir();
        var input  = tmp.Combine("in");
        var output = tmp.Combine("out");

        var alb1 = Path.Combine(input, "Alb1");
        AudioTestFactory.CreateTaggedWav(
            Path.Combine(alb1, "01.wav"),
            title: "So What", artist: "Miles Davis", albumArtist: "Miles Davis",
            album: "Kind of Blue", year: 1959, genre: "Jazz",
            sampleRate: 96000, bitDepth: 24, ratingStars: 5, sampleSeed: 1);
        File.WriteAllBytes(Path.Combine(alb1, "cover.jpg"), AudioTestFactory.MinimalJpeg);
        File.WriteAllText(Path.Combine(alb1, "01.lrc"), "[00:00.00] External LRC\n");
        File.WriteAllText(Path.Combine(alb1, "album.cue"), "FILE \"01.wav\" WAVE\n");
        File.WriteAllText(Path.Combine(alb1, "rip.log"), "EAC Log\n");

        var alb2 = Path.Combine(input, "Alb2");
        AudioTestFactory.CreateTaggedWav(
            Path.Combine(alb2, "02.wav"),
            title: "Embedded Lyric Song", artist: "Bill Evans", albumArtist: "Bill Evans",
            album: "Waltz for Debby", year: 1961, genre: "Jazz",
            sampleRate: 44100, bitDepth: 16, unsyncedLyrics: "Embedded lyric line", ratingStars: 3, sampleSeed: 2);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        await useCase.ExecuteAsync(new AppSettings
        {
            InputDirectory         = input,
            OutputDirectory        = output,
            FolderTemplate         = "{albumartist}/{album}",
            Mode                   = OperationMode.Copy,
            IncludeLyricsSidecars  = true,
            IncludeAlbumCompanions = true,
            ExportEmbeddedCoverArt = false,
            ExportEmbeddedLyrics   = false,
        });

        var libraryService = new LibraryService(assets, new Normalizer(), new AtlMetadataExtractor());
        var tracks = await libraryService.LoadAsync();
        Assert.Equal(2, tracks.Count);

        var miles = tracks.Single(t => t.AlbumArtist == "Miles Davis");
        Assert.True(miles.Exists);
        Assert.NotNull(miles.CoverImagePath);
        Assert.NotNull(miles.LyricsFilePath);
        Assert.True(miles.HasCueSheet);
        Assert.True(miles.HasRipLog);
        Assert.Equal(AudioQualityTier.HiRes, miles.QualityTier);

        var (extLyrics, extSrc) = libraryService.LoadLyricsText(miles);
        Assert.Contains("External LRC", extLyrics);
        Assert.Equal("01.lrc", extSrc);

        var bill = tracks.Single(t => t.AlbumArtist == "Bill Evans");
        Assert.Null(bill.CoverImagePath);
        Assert.Null(bill.LyricsFilePath);
        var (embLyrics, embSrc) = libraryService.LoadLyricsText(bill);
        Assert.Contains("Embedded lyric line", embLyrics);
        Assert.Contains("埋め込み", embSrc);

        // フィルタ確認
        var hiResOnly = LibraryService.Filter(tracks, new LibraryCriteria { Quality = AudioQualityTier.HiRes });
        Assert.Single(hiResOnly);
        Assert.Equal("Miles Davis", hiResOnly[0].AlbumArtist);

        var noArt = LibraryService.Filter(tracks, new LibraryCriteria { OnlyWithoutArtwork = true });
        Assert.Single(noArt);
        Assert.Equal("Bill Evans", noArt[0].AlbumArtist);

        var byQuality = LibraryService.Filter(tracks, new LibraryCriteria { Sort = LibrarySort.QualityDesc });
        Assert.Equal("Miles Davis", byQuality[0].AlbumArtist);
    }
}
