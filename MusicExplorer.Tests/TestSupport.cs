using System.Text;
using ATL;
using MusicExplorer.Application;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

internal sealed class TempDir : IDisposable
{
    public string Path { get; }

    public TempDir(string? prefix = null)
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            (prefix ?? "MusicExplorerTests_") + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine([Path, .. parts]);

    public void Dispose()
    {
        try { if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true); }
        catch { }
    }
}

internal static class AudioTestFactory
{
    // 最小の有効な 1x1 JPEG 画像バイト列
    public static readonly byte[] MinimalJpeg =
    [
        0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46, 0x00, 0x01,
        0x01, 0x01, 0x00, 0x48, 0x00, 0x48, 0x00, 0x00, 0xFF, 0xDB, 0x00, 0x43,
        0x00, 0x03, 0x02, 0x02, 0x03, 0x02, 0x02, 0x03, 0x03, 0x03, 0x03, 0x04,
        0x03, 0x03, 0x04, 0x05, 0x08, 0x05, 0x05, 0x04, 0x04, 0x05, 0x0A, 0x07,
        0x07, 0x06, 0x08, 0x0C, 0x0A, 0x0C, 0x0C, 0x0B, 0x0A, 0x0B, 0x0B, 0x0D,
        0x0E, 0x12, 0x10, 0x0D, 0x0E, 0x11, 0x0E, 0x0B, 0x0B, 0x10, 0x16, 0x10,
        0x11, 0x13, 0x14, 0x15, 0x15, 0x15, 0x0C, 0x0F, 0x17, 0x18, 0x16, 0x14,
        0x18, 0x12, 0x14, 0x15, 0x14, 0xFF, 0xC0, 0x00, 0x0B, 0x08, 0x00, 0x01,
        0x00, 0x01, 0x01, 0x01, 0x11, 0x00, 0xFF, 0xC4, 0x00, 0x14, 0x00, 0x01,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x09, 0xFF, 0xC4, 0x00, 0x14, 0x10, 0x01, 0x00, 0x00,
        0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
        0x00, 0x00, 0xFF, 0xDA, 0x00, 0x08, 0x01, 0x01, 0x00, 0x00, 0x3F, 0x00,
        0xD2, 0xCF, 0x20, 0xFF, 0xD9,
    ];

    // 最小の有効な 1x1 PNG 画像バイト列
    public static readonly byte[] MinimalPng =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
        0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01,
        0x08, 0x02, 0x00, 0x00, 0x00, 0x90, 0x77, 0x53, 0xDE,
        0x00, 0x00, 0x00, 0x0C, 0x49, 0x44, 0x41, 0x54,
        0x08, 0xD7, 0x63, 0xF8, 0xCF, 0xC0, 0x00, 0x00,
        0x03, 0x01, 0x01, 0x00, 0x18, 0xDD, 0x8D, 0xB0,
        0x00, 0x00, 0x00, 0x00, 0x49, 0x45, 0x4E, 0x44,
        0xAE, 0x42, 0x60, 0x82,
    ];

    /// <summary>タグ・埋め込みジャケット・埋め込み歌詞付きの有効な WAV ファイルを生成する</summary>
    public static string CreateTaggedWav(
        string path,
        string? title = "So What",
        string? artist = "Miles Davis",
        string? albumArtist = "Miles Davis",
        string? album = "Kind of Blue",
        int? year = 1959,
        string? genre = "Jazz",
        int? trackNumber = 1,
        int? trackTotal = 5,
        int? discNumber = 1,
        int? discTotal = 1,
        int sampleRate = 96000,
        int bitDepth = 24,
        int channels = 2,
        byte[]? embeddedArt = null,
        string? unsyncedLyrics = null,
        IReadOnlyList<(int Ms, string Text)>? syncedLyrics = null,
        string? label = null,
        string? replayGainTrack = null,
        int? ratingStars = null,
        byte sampleSeed = 0)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        int bytesPerSample = bitDepth / 8;
        int numSamples = Math.Max(64, sampleRate / 50); // 約 20ms
        int dataSize = numSamples * channels * bytesPerSample;
        var audioBytes = new byte[dataSize];
        if (sampleSeed != 0)
        {
            for (int i = 0; i < audioBytes.Length; i++)
                audioBytes[i] = (byte)((i + sampleSeed) & 0xFF);
        }

        using (var fs = File.Create(path))
        using (var bw = new BinaryWriter(fs))
        {
            bw.Write(Encoding.ASCII.GetBytes("RIFF"));
            bw.Write(36 + dataSize);
            bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt "));
            bw.Write(16);
            bw.Write((short)1); // PCM
            bw.Write((short)channels);
            bw.Write(sampleRate);
            bw.Write(sampleRate * channels * bytesPerSample);
            bw.Write((short)(channels * bytesPerSample));
            bw.Write((short)bitDepth);
            bw.Write(Encoding.ASCII.GetBytes("data"));
            bw.Write(dataSize);
            bw.Write(audioBytes);
        }

        var tr = new Track(path);
        if (title != null) tr.Title = title;
        if (artist != null) tr.Artist = artist;
        if (albumArtist != null) tr.AlbumArtist = albumArtist;
        if (album != null) tr.Album = album;
        if (year != null) tr.Year = year.Value;
        if (genre != null) tr.Genre = genre;
        if (trackNumber != null) tr.TrackNumber = trackNumber.Value;
        if (trackTotal != null) tr.TrackTotal = trackTotal.Value;
        if (discNumber != null) tr.DiscNumber = discNumber.Value;
        if (discTotal != null) tr.DiscTotal = discTotal.Value;
        if (label != null) tr.Publisher = label;
        if (ratingStars != null) tr.Popularity = ratingStars.Value / 5.0f;
        if (replayGainTrack != null) tr.AdditionalFields["REPLAYGAIN_TRACK_GAIN"] = replayGainTrack;

        if (embeddedArt != null)
            tr.EmbeddedPictures.Add(PictureInfo.fromBinaryData(embeddedArt, PictureInfo.PIC_TYPE.Front));

        if (syncedLyrics is { Count: > 0 })
        {
            var li = new LyricsInfo { LanguageCode = "eng" };
            foreach (var (ms, text) in syncedLyrics)
                li.SynchronizedLyrics.Add(new LyricsInfo.LyricsPhrase(ms, text));
            tr.Lyrics.Add(li);
        }
        else if (!string.IsNullOrEmpty(unsyncedLyrics))
        {
            tr.Lyrics.Add(new LyricsInfo { LanguageCode = "eng", UnsynchronizedLyrics = unsyncedLyrics });
        }

        tr.Save();
        return path;
    }

    public static (OrganizeUseCase UseCase, SqliteAssetRepository Assets, OperationJournal Journal, StatsHistoryRepository History, UndoService Undo)
        CreatePipeline(TempDir temp, MappingConfig? mappings = null, IMetadataExtractor? extractor = null)
    {
        var dbDir = temp.Combine("db");
        var assets = new SqliteAssetRepository(Path.Combine(dbDir, "music_explorer.db"));
        var historyPath = Path.Combine(dbDir, "stats_history.db");
        var history = new StatsHistoryRepository(historyPath);
        var journal = new OperationJournal(historyPath);
        var normalizer = new Normalizer(mappings);
        var resolver = new PathResolver(normalizer);
        var useCase = new OrganizeUseCase(
            new FileScanner(),
            extractor ?? new AtlMetadataExtractor(),
            normalizer,
            resolver,
            new DuplicateDetector(),
            new FileOperator(),
            assets,
            journal,
            history);
        var undo = new UndoService(journal, history);
        return (useCase, assets, journal, history, undo);
    }
}
