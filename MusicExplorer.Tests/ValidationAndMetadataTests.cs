using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class ValidationAndMetadataTests
{
    [Fact]
    public void AudioFormats_ClassifiesQualityTiersAndCompanions()
    {
        Assert.Equal(AudioQualityTier.Dsd, AudioFormats.ClassifyQuality(".dsf", true, 2822400, 1));
        Assert.Equal(AudioQualityTier.Dsd, AudioFormats.ClassifyQuality(".dff", true, 5644800, 1));
        Assert.Equal("DSD128", AudioFormats.FormatDsdRate(5644800));
        Assert.Equal(AudioQualityTier.HiRes, AudioFormats.ClassifyQuality(".flac", true, 96000, 24));
        Assert.Equal(AudioQualityTier.HiRes, AudioFormats.ClassifyQuality(".flac", true, 48000, 24));
        Assert.Equal(AudioQualityTier.HiRes, AudioFormats.ClassifyQuality(".wav", true, 88200, 16));
        Assert.Equal(AudioQualityTier.Lossless, AudioFormats.ClassifyQuality(".flac", true, 44100, 16));
        Assert.Equal(AudioQualityTier.Lossless, AudioFormats.ClassifyQuality(".m4a", true, 44100, 16, "ALAC"));
        Assert.Equal(AudioQualityTier.Lossy, AudioFormats.ClassifyQuality(".m4a", false, 44100, null, "AAC"));
        Assert.Equal(AudioQualityTier.Lossy, AudioFormats.ClassifyQuality(".mp3", false, 44100, null));

        Assert.Equal(CompanionKind.Artwork, AudioFormats.ClassifyAlbumCompanion("cover.jpg"));
        Assert.Equal(CompanionKind.Artwork, AudioFormats.ClassifyAlbumCompanion("Folder.PNG"));
        Assert.Equal(CompanionKind.Artwork, AudioFormats.ClassifyAlbumCompanion("booklet_01.jpg"));
        Assert.Null(AudioFormats.ClassifyAlbumCompanion("random_photo.jpg", includeAllImages: false));
        Assert.Equal(CompanionKind.Artwork, AudioFormats.ClassifyAlbumCompanion("random_photo.jpg", includeAllImages: true));
        Assert.Equal(CompanionKind.CueSheet, AudioFormats.ClassifyAlbumCompanion("album.cue"));
        Assert.Equal(CompanionKind.RipLog, AudioFormats.ClassifyAlbumCompanion("eac.log"));
        Assert.Equal(CompanionKind.RipLog, AudioFormats.ClassifyAlbumCompanion("tracks.ffp"));
        Assert.Equal(CompanionKind.Booklet, AudioFormats.ClassifyAlbumCompanion("liner.pdf"));
        Assert.Equal(CompanionKind.Playlist, AudioFormats.ClassifyAlbumCompanion("album.m3u8"));
    }

    [Fact]
    public async Task AtlMetadataExtractor_ReadsHiResSpecsTagsArtAndSyncedLyrics()
    {
        using var tmp = new TempDir();
        var wavPath = AudioTestFactory.CreateTaggedWav(
            tmp.Combine("01_So_What.wav"),
            title: "So What",
            artist: "Miles Davis",
            albumArtist: "Miles Davis",
            album: "Kind of Blue",
            year: 1959,
            genre: "Jazz",
            trackNumber: 1,
            trackTotal: 5,
            sampleRate: 96000,
            bitDepth: 24,
            embeddedArt: AudioTestFactory.MinimalPng,
            syncedLyrics: [(0, "Intro"), (12340, "So What")],
            label: "Columbia",
            replayGainTrack: "-7.20 dB",
            ratingStars: 5);

        var extractor = new AtlMetadataExtractor();
        var map = await extractor.ExtractAsync([wavPath]);

        Assert.True(map.TryGetValue(wavPath, out var res));
        Assert.Null(res.Error);
        Assert.NotNull(res.Data);

        var m = res.Data!;
        Assert.Equal("So What", m.Title);
        Assert.Equal("Miles Davis", m.Artist);
        Assert.Equal("Kind of Blue", m.Album);
        Assert.Equal(1959, m.Year);
        Assert.Equal(96000, m.SampleRate);
        Assert.Equal(24, m.BitDepth);
        Assert.Equal(2, m.Channels);
        Assert.Equal(AudioQualityTier.HiRes, m.QualityTier(".wav"));
        Assert.True(m.HasEmbeddedArt);
        Assert.True(m.HasEmbeddedLyrics);
        Assert.Equal("-7.20 dB", m.ReplayGainTrackGain);
        Assert.Equal(5, m.Rating);

        var art = extractor.TryExtractCoverArt(wavPath);
        Assert.NotNull(art);
        Assert.Equal(".png", art!.Extension);
        Assert.Equal(AudioTestFactory.MinimalPng, art.Data);

        var lyrics = extractor.TryExtractLyrics(wavPath);
        Assert.NotNull(lyrics);
        Assert.True(lyrics!.IsSynced);
        Assert.Contains("[00:12.34]So What", lyrics.Text);
    }

    [Fact]
    public void SettingsValidator_DetectsInvalidSettings()
    {
        using var tmp = new TempDir();
        var resolver = new PathResolver(new Normalizer());

        var bad = new AppSettings
        {
            InputDirectory = tmp.Path,
            OutputDirectory = tmp.Path,
            Mode = OperationMode.Copy,
            FolderTemplate = "{albumartist}/{invalid_var}",
            ExportEmbeddedCoverArt = true,
            CoverArtBaseName = "",
            FilterStartYear = 2025,
            FilterEndYear = 2020,
            MaxDegreeOfParallelism = 64,
        };

        var result = SettingsValidator.Validate(bad, resolver, checkWritable: false);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.Contains("同じです"));
        Assert.Contains(result.Errors, e => e.Contains("{invalid_var}"));
        Assert.Contains(result.Errors, e => e.Contains("ジャケット画像"));
        Assert.Contains(result.Errors, e => e.Contains("開始年"));
        Assert.Contains(result.Errors, e => e.Contains("並列数"));
    }
}
