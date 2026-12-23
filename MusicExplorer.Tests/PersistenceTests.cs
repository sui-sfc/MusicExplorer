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
    public async Task SqliteAssetRepository_PreparedSaveAndChunkedLoad_HandlesOver1200RowsWithMixedNulls()
    {
        using var tmp = new TempDir();
        using var repo = new SqliteAssetRepository(tmp.Combine("music.db"));

        // 準備済みステートメントを使い回すので、行ごとに NULL / 整数 / 実数 / 文字列が入れ替わっても正しく保存できること
        var all = Enumerable.Range(0, 1250).Select(i => new TrackAsset
        {
            SourcePath = $"/music/Artist_{i / 50}/{i:D4}.flac",
            FileSize = 1000 + i,
            FileCreatedAt = new DateTime(2024, 1, 1),
            FileModifiedAt = new DateTime(2024, 1, 2),
            FullHash = i % 3 == 0 ? null : $"HASH{i}",
            MetadataExtracted = true,
            Status = AssetStatus.Processed,
            Metadata = i % 4 == 0 ? null : new AudioMetadata
            {
                Title = $"Track {i}",
                Album = i % 2 == 0 ? $"Album {i / 10}" : null,
                Year = i % 5 == 0 ? null : 1950 + i % 70,
                SampleRate = 44100,
                DurationSeconds = 180.5 + i,
                IsLossless = i % 7 == 0 ? null : true,
            },
        }).ToList();

        await repo.SaveAllAsync(all);

        // 500 件のバッチを跨ぐ 625 件 + 存在しないパス 1 件を検索
        var queryPaths = all.Where((_, idx) => idx % 2 == 0).Select(a => a.SourcePath).Append("/music/missing.flac").ToList();
        var loaded = await repo.LoadByPathsAsync(queryPaths);

        Assert.Equal(625, loaded.Count);
        Assert.Null(loaded["/music/Artist_0/0000.flac"].Metadata);
        var t2 = loaded["/music/Artist_0/0002.flac"];
        Assert.Equal(1002, t2.FileSize);
        Assert.Equal("HASH2", t2.FullHash);
        Assert.Equal("Track 2", t2.Metadata!.Title);
        Assert.Equal("Album 0", t2.Metadata.Album);
        Assert.Equal(182.5, t2.Metadata.DurationSeconds);
        Assert.Null(loaded["/music/Artist_24/1248.flac"].Metadata); // 1248 は 4 の倍数なのでメタデータなし
        var t1246 = loaded["/music/Artist_24/1246.flac"];
        Assert.Equal(1246 % 70 + 1950, t1246.Metadata!.Year);
        Assert.Null(loaded["/music/Artist_0/0010.flac"].Metadata!.Year); // 5 の倍数は年なし
        Assert.Null(loaded["/music/Artist_0/0014.flac"].Metadata!.IsLossless);

        // 上書き保存（サイズ・更新日時が同じ）: 新しいハッシュが NULL でも既存ハッシュは保持される
        all[2].FullHash = null;
        await repo.SaveAllAsync([all[2]]);
        var same = await repo.LoadByPathsAsync([all[2].SourcePath]);
        Assert.Equal("HASH2", same[all[2].SourcePath].FullHash);

        // 上書き保存（ファイルサイズが変化）: 内容が変わったため古いハッシュは破棄される
        all[2].FileSize = 9999;
        all[2].FullHash = null;
        await repo.SaveAllAsync([all[2]]);
        var again = await repo.LoadByPathsAsync([all[2].SourcePath]);
        Assert.Equal(9999, again[all[2].SourcePath].FileSize);
        Assert.Null(again[all[2].SourcePath].FullHash);

        var everything = await repo.LoadAllAsync();
        Assert.Equal(1250, everything.Count);
    }

    [Fact]
    public async Task SqliteAssetRepository_LoadByPaths_IgnoresCaseOnCaseInsensitiveFileSystems()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS()) return; // Linux ではパスの大文字小文字を区別する

        using var tmp = new TempDir();
        using var repo = new SqliteAssetRepository(tmp.Combine("music.db"));
        await repo.SaveAllAsync([new TrackAsset { SourcePath = @"C:\Music\Album\01.flac", FileSize = 1, Status = AssetStatus.Processed }]);

        var loaded = await repo.LoadByPathsAsync([@"c:\music\ALBUM\01.FLAC"]);
        Assert.Single(loaded);
        Assert.True(loaded.ContainsKey(@"c:\music\album\01.flac"));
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
            LyricsPreferSyncedLrc = false,
            LyricsEmbedInAudioFile = true,
            ConfirmBeforePlayerTransfer = false,
            ConfirmBeforeTagWrite = false,
            NotifyOnPlayerTransferComplete = false,
        };
        Assert.True(prefs.Save(path));

        var loaded = UserPreferences.Load(path);
        Assert.Equal("{quality}/{albumartist}/{album}", loaded.FolderTemplate);
        Assert.Equal("folder", loaded.CoverArtBaseName);
        Assert.True(loaded.ExportEmbeddedLyrics);
        Assert.Equal(AudioQualityFilter.HiResAndAbove, loaded.QualityFilter);
        Assert.False(loaded.LyricsPreferSyncedLrc);
        Assert.True(loaded.LyricsEmbedInAudioFile);
        Assert.False(loaded.ConfirmBeforePlayerTransfer);
        Assert.False(loaded.ConfirmBeforeTagWrite);
        Assert.False(loaded.NotifyOnPlayerTransferComplete);

        // 破損時は .bak に退避して既定値で起動
        File.WriteAllText(path, "{ broken json");
        var recovered = UserPreferences.Load(path);
        Assert.Equal("cover", recovered.CoverArtBaseName);
        Assert.True(recovered.LyricsPreferSyncedLrc);
        Assert.False(recovered.LyricsEmbedInAudioFile);
        Assert.True(recovered.ConfirmBeforePlayerTransfer);
        Assert.True(recovered.ConfirmBeforeTagWrite);
        Assert.True(recovered.NotifyOnPlayerTransferComplete);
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

    [Theory]
    [InlineData("{\"DarkTheme\":true}", ThemeChoice.Dark)]
    [InlineData("{\"DarkTheme\":false}", ThemeChoice.Light)]
    [InlineData("{}", ThemeChoice.System)]
    public void Preferences_InheritsOldThemeSetting(string json, ThemeChoice expected)
    {
        var path = Path.Combine(Path.GetTempPath(), $"prefs_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, json);
            var prefs = UserPreferences.Load(path);
            Assert.Equal(expected, prefs.Theme);
            prefs.Save(path);
            Assert.DoesNotContain("DarkTheme", File.ReadAllText(path));
            Assert.Equal(expected, UserPreferences.Load(path).Theme);
        }
        finally { File.Delete(path); }
    }
}
