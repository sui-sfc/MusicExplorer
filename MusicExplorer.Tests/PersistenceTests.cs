using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.ValueObjects;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class PersistenceTests
{
    [Fact]
    public async Task SqliteAssetRepository_RoundTripsRichAudiophileMetadata()
    {
        using var tmp = new TempDir();
        var dbPath = tmp.Combine("music.db");

        var asset = new TrackAsset
        {
            SourcePath = "/in/01.dsf",
            FileSize = 123_456_789,
            FileCreatedAt = new DateTime(2025, 1, 2, 3, 4, 5),
            FileModifiedAt = new DateTime(2025, 1, 2, 3, 4, 6),
            PartialHash = "PARTIAL",
            FullHash = "FULLHASH",
            MetadataExtracted = true,
            NormalizedArtist = "Miles Davis",
            NormalizedAlbumArtist = "Miles Davis",
            NormalizedGenre = "Jazz",
            NormalizedLabel = "Columbia",
            OutputPath = "/out/Miles Davis/Kind of Blue/01.dsf",
            Status = AssetStatus.Processed,
            ProcessedAt = new DateTime(2025, 2, 1, 12, 0, 0),
            Metadata = new AudioMetadata
            {
                Title = "So What",
                Artist = "Miles Davis",
                AlbumArtist = "Miles Davis",
                Album = "Kind of Blue",
                TrackNumber = 1,
                TrackTotal = 5,
                DiscNumber = 1,
                DiscTotal = 1,
                Year = 1959,
                OriginalYear = 1959,
                Genre = "Jazz",
                Composer = "Miles Davis",
                Label = "Columbia",
                CatalogNumber = "SICP-10083",
                Rating = 5,
                FormatLabel = "DSF",
                SampleRate = 2822400,
                BitDepth = 1,
                Channels = 2,
                DurationSeconds = 562.5,
                IsLossless = true,
                ReplayGainTrackGain = "-6.10 dB",
                DynamicRange = "DR13",
                HasEmbeddedArt = true,
                EmbeddedArtCount = 1,
                HasEmbeddedLyrics = true,
                HasSyncedLyrics = true,
            },
        };

        using (var repo = new SqliteAssetRepository(dbPath))
            await repo.SaveAllAsync([asset]);

        using (var repo = new SqliteAssetRepository(dbPath))
        {
            var loaded = await repo.LoadByPathsAsync(["/in/01.dsf"]);
            Assert.True(loaded.TryGetValue("/in/01.dsf", out var back));
            Assert.Equal("FULLHASH", back.FullHash);
            Assert.Equal(AudioQualityTier.Dsd, back.QualityTier);
            Assert.Equal("DSD64", back.SpecDisplay);
            Assert.Equal("SICP-10083", back.Metadata?.CatalogNumber);
            Assert.Equal("-6.10 dB", back.Metadata?.ReplayGainTrackGain);
            Assert.Equal("DR13", back.Metadata?.DynamicRange);
            Assert.True(back.Metadata?.HasEmbeddedArt);
            Assert.True(back.Metadata?.HasSyncedLyrics);
        }
    }

    [Fact]
    public void UserPreferences_SavesLoadsAndRecoversFromCorruption()
    {
        using var tmp = new TempDir();
        var path = tmp.Combine("preferences.json");

        var prefs = new UserPreferences
        {
            FolderTemplate = "{quality}/{albumartist}/{album}",
            CoverArtBaseName = "folder",
            ExportEmbeddedCoverArt = true,
            ExportEmbeddedLyrics = true,
            QualityFilter = AudioQualityFilter.HiResAndAbove,
        };
        Assert.True(prefs.Save(path));

        var loaded = UserPreferences.Load(path);
        Assert.Equal("{quality}/{albumartist}/{album}", loaded.FolderTemplate);
        Assert.Equal("folder", loaded.CoverArtBaseName);
        Assert.True(loaded.ExportEmbeddedLyrics);
        Assert.Equal(AudioQualityFilter.HiResAndAbove, loaded.QualityFilter);

        // 破損時は .bak に退避して既定値で起動
        File.WriteAllText(path, "{ broken json");
        var recovered = UserPreferences.Load(path);
        Assert.Equal("cover", recovered.CoverArtBaseName);
        Assert.True(File.Exists(path + ".bak"));
    }

    [Fact]
    public void CsvExporter_WritesValidBomUtf8Csv()
    {
        using var tmp = new TempDir();
        var csvPath = tmp.Combine("out.csv");
        var asset = new TrackAsset
        {
            SourcePath = "/in/01.flac",
            FileSize = 1024,
            NormalizedAlbumArtist = "Miles, Davis",
            Metadata = new AudioMetadata { Title = "So \"What\"", Album = "Kind of Blue", FormatLabel = "FLAC", SampleRate = 96000, BitDepth = 24, IsLossless = true },
        };

        CsvExporter.Export(csvPath, [asset]);
        var bytes = File.ReadAllBytes(csvPath);
        Assert.Equal(0xEF, bytes[0]);
        Assert.Equal(0xBB, bytes[1]);
        Assert.Equal(0xBF, bytes[2]);

        var text = File.ReadAllText(csvPath);
        Assert.Contains("\"Miles, Davis\"", text);
        Assert.Contains("\"So \"\"What\"\"\"", text);
        Assert.Contains("24bit-96kHz", text);
    }
}
