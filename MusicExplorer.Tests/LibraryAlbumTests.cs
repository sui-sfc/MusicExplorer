using MusicExplorer.Application;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.ValueObjects;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public class LibraryAlbumTests
{
    private static LibraryTrack Track(string path, string album, string albumArtist, int track, int disc = 1,
        AudioQualityTier tier = AudioQualityTier.Lossless, string? title = null)
    {
        var asset = new TrackAsset
        {
            SourcePath = path,
            FileSize = 1000,
            Metadata = new AudioMetadata { Title = title ?? Path.GetFileNameWithoutExtension(path), Album = album, AlbumArtist = albumArtist, TrackNumber = track, DiscNumber = disc, DurationSeconds = 100 },
        };
        return new LibraryTrack(asset, path, Exists: true, albumArtist, albumArtist, album, title ?? Path.GetFileNameWithoutExtension(path),
            2020, "Anime", "FLAC", tier, "16bit-44.1kHz", 0, null, null, false, false);
    }

    // OS ごとの絶対パス（Windows で "/lib" と書くと区切り文字が "\\" に正規化されて比較がずれる）
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "pe_lib");
    private static string P(params string[] parts) => Path.Combine([Root, .. parts]);

    [Fact]
    public void GroupByAlbum_MergesDiscFoldersAndCompilations_SplitsSameNameInOtherFolders()
    {
        var tracks = new[]
        {
            Track(P("A", "Best", "Disc 1", "01.flac"), "Best", "A", 1, 1),
            Track(P("B", "OST", "02.flac"), "OST", "Singer X", 2),          // コンピレーション（曲ごとにアーティストが違う）
            Track(P("A", "Best", "Disc 2", "01.flac"), "Best", "A", 1, 2),
            Track(P("B", "OST", "01.flac"), "OST", "Singer Y", 1),
            Track(P("C", "Best", "01.flac"), "Best", "C", 1),               // 同じアルバム名でも別フォルダは別アルバム
            Track(P("Untagged", "x.mp3"), "Unknown", "Unknown", 0, tier: AudioQualityTier.Lossy),
            Track(P("Untagged", "y.mp3"), "Unknown", "Unknown", 0, tier: AudioQualityTier.Lossy),
        };

        var albums = LibraryService.GroupByAlbum(tracks);

        Assert.Equal(4, albums.Count);
        // 並び順は渡した曲の順（各アルバムの最初の曲の位置）
        Assert.Equal(["Best", "OST", "Best", "Untagged"], albums.Select(a => a.Album));

        var best = albums[0];
        Assert.Equal(2, best.Tracks.Count);
        Assert.Equal(P("A", "Best"), best.Folder);
        Assert.Equal([1, 2], best.OrderedTracks.Select(t => t.Asset.Metadata!.DiscNumber!.Value));

        var ost = albums[1];
        Assert.Equal("Various Artists", ost.AlbumArtist);
        Assert.Equal(["01", "02"], ost.OrderedTracks.Select(t => t.Title));
        Assert.Equal("01", ost.Representative.Title);

        Assert.Equal("C", albums[2].AlbumArtist);
        Assert.Equal(2, albums[3].Tracks.Count);
        Assert.Equal(AudioQualityTier.Lossy, albums[3].BestQuality);
    }

    [Theory]
    [InlineData("Disc 1", true)]
    [InlineData("CD2", true)]
    [InlineData("disc_03 (Bonus)", true)]
    [InlineData("Discography", false)]
    [InlineData("2019 - CD Album", false)]
    public void AlbumFolderOf_TreatsDiscFoldersAsPartOfParent(string folder, bool isDisc)
    {
        var path = P("Artist", "Album", folder, "01.flac");
        var expected = isDisc ? P("Artist", "Album") : P("Artist", "Album", folder);
        Assert.Equal(expected, LibraryService.AlbumFolderOf(path));
    }

    [Fact]
    public void LibraryAlbum_LyricsStatsAndOnlyWithoutLyricsFilter_HandleSyncedPlainAndOffVocal()
    {
        var lrcTrack = Track(P("A", "Single", "01.flac"), "Single", "A", 1, title: "Song A")
            with { LyricsFilePath = P("A", "Single", "01.lrc") };
        var txtTrack = Track(P("A", "Single", "02.flac"), "Single", "A", 2, title: "Song B")
            with { LyricsFilePath = P("A", "Single", "02.txt") };
        var missingVocal = Track(P("A", "Single", "03.flac"), "Single", "A", 3, title: "Song C");
        var offVocal = Track(P("A", "Single", "04 - Off Vocal.flac"), "Single", "A", 4, title: "Song A (Off Vocal)");

        var all = new[] { lrcTrack, txtTrack, missingVocal, offVocal };

        Assert.True(lrcTrack.HasSyncedLyrics);
        Assert.False(txtTrack.HasSyncedLyrics);
        Assert.True(txtTrack.HasAnyLyrics);
        Assert.False(missingVocal.HasAnyLyrics);

        var album = Assert.Single(LibraryService.GroupByAlbum(all));
        Assert.Equal(2, album.LyricsTrackCount);
        Assert.Equal(3, album.VocalTrackCount);
        Assert.Equal(1, album.MissingLyricsTrackCount);
        Assert.False(album.HasAllVocalLyrics);

        var onlyMissing = LibraryService.Filter(all, new LibraryCriteria { OnlyWithoutLyrics = true });
        Assert.Equal(["Song C", "Song A (Off Vocal)"], onlyMissing.Select(t => t.Title));

        var onlyMissingVocal = LibraryService.Filter(all, new LibraryCriteria { OnlyWithoutLyrics = true, HideOffVocal = true });
        Assert.Equal(["Song C"], onlyMissingVocal.Select(t => t.Title));

        // 最後のボーカル曲にも歌詞が揃えば HasAllVocalLyrics == true（Off Vocal に歌詞が無くても完了扱い）
        var completedAlbum = Assert.Single(LibraryService.GroupByAlbum([
            lrcTrack,
            txtTrack,
            missingVocal with { LyricsFilePath = P("A", "Single", "03.lrc") },
            offVocal,
        ]));
        Assert.Equal(0, completedAlbum.MissingLyricsTrackCount);
        Assert.True(completedAlbum.HasAllVocalLyrics);
    }

    [Fact]
    public async Task Extractor_Cancelled_ReturnsWhatWasReadWithoutThrowing()
    {
        using var cts = new CancellationTokenSource();
        int count = 0;
        var extractor = new AtlMetadataExtractor(path =>
        {
            if (Interlocked.Increment(ref count) == 10) cts.Cancel();
            return new MetadataExtractionResult(new AudioMetadata { Title = path }, null);
        }, TimeSpan.FromSeconds(5));
        var paths = Enumerable.Range(0, 200).Select(i => $"/m/{i}.flac").ToList();

        var results = await extractor.ExtractAsync(paths, maxDegreeOfParallelism: 1, cancellationToken: cts.Token);

        Assert.InRange(results.Count, 1, 199); // 途中まで読めた分だけ返る
        Assert.All(results.Values, r => Assert.NotNull(r.Data));
    }

    [Fact]
    public async Task Extractor_TimedOutOnce_IsRetriedAndSucceeds()
    {
        var attempts = new System.Collections.Concurrent.ConcurrentDictionary<string, int>();
        using var retried = new ManualResetEventSlim();
        var extractor = new AtlMetadataExtractor(path =>
        {
            int attempt = attempts.AddOrUpdate(path, 1, (_, n) => n + 1);
            if (path.EndsWith("slow.flac"))
            {
                // 1 回目だけ、読み直しが始まるまで終わらない（決まった時間だけ待つと、混んだ PC では時間切れより先に終わることがある）
                if (attempt == 1) retried.Wait(TimeSpan.FromSeconds(30));
                else retried.Set();
            }
            return new MetadataExtractionResult(new AudioMetadata { Title = path }, null);
        }, TimeSpan.FromSeconds(1));

        var results = await extractor.ExtractAsync(["/m/a.flac", "/m/slow.flac", "/m/b.flac"], 2);

        Assert.NotNull(results["/m/slow.flac"].Data);
        Assert.Equal(2, attempts["/m/slow.flac"]);
    }

    [Fact]
    public async Task Organize_CancelledWhileReadingTags_SavesWhatWasReadAndResumesNextTime()
    {
        using var tmp = new TempDir();
        var input = tmp.Combine("in");
        for (int i = 1; i <= 30; i++)
            AudioTestFactory.CreateTaggedWav(Path.Combine(input, $"{i:D2}.wav"), title: $"T{i}", trackNumber: i, sampleSeed: (byte)i);

        using var cts = new CancellationTokenSource();
        int calls = 0;
        var cancelling = new AtlMetadataExtractor(path =>
        {
            if (Interlocked.Increment(ref calls) == 10) cts.Cancel();
            return AtlMetadataExtractor.ExtractOne(path);
        }, TimeSpan.FromSeconds(5));

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp, extractor: cancelling);
        using var _1 = assets; using var _2 = journal; using var _3 = history;
        var settings = new AppSettings { InputDirectory = input, OutputDirectory = "", Mode = OperationMode.DryRun, MaxDegreeOfParallelism = 1 };

        var first = await useCase.ExecuteAsync(settings, cancellationToken: cts.Token);
        Assert.True(first.Cancelled);

        var saved = await assets.LoadByPathsAsync(Directory.GetFiles(input));
        int extracted = saved.Values.Count(a => a.MetadataExtracted);
        Assert.InRange(extracted, 1, 29);                                     // 読めた分は保存される
        Assert.All(saved.Values.Where(a => a.MetadataExtracted), a => Assert.NotNull(a.Metadata?.Title));

        // 次回は読めていない曲だけを読む
        int secondCalls = 0;
        var counting = new AtlMetadataExtractor(path => { Interlocked.Increment(ref secondCalls); return AtlMetadataExtractor.ExtractOne(path); },
            TimeSpan.FromSeconds(5));
        var (useCase2, assets2, journal2, history2, _) = AudioTestFactory.CreatePipeline(tmp, extractor: counting);
        using var _4 = assets2; using var _5 = journal2; using var _6 = history2;
        var second = await useCase2.ExecuteAsync(settings);
        Assert.False(second.Cancelled);
        Assert.Equal(30 - extracted, secondCalls);
    }
}
