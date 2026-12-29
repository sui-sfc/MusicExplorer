using System.Text;
using ATL;
using SkiaSharp;

namespace MusicExplorer.Mac.Tools;

/// <summary>画面の確認に使う小さな音楽フォルダ（タグ・ジャケット・歌詞・重複入り）</summary>
internal static class DemoLibrary
{
    public static void Create(string inbox)
    {
        (string Artist, string Album, int Year, string Genre, int Rate, short Bits, SKColor Color, string[] Titles)[] albums =
        [
            ("Miles Davis", "Kind of Blue", 1959, "Jazz", 96000, 24, new SKColor(0x1E, 0x3A, 0x8A), ["So What", "Freddie Freeloader", "Blue in Green"]),
            ("Bill Evans", "Waltz for Debby", 1961, "Jazz", 192000, 24, new SKColor(0x06, 0x5F, 0x46), ["My Foolish Heart", "Waltz for Debby", "Detour Ahead"]),
            ("坂本龍一", "音楽図鑑", 1984, "Electronic", 44100, 16, new SKColor(0x7C, 0x2D, 0x12), ["TIBETAN DANCE", "ETUDE", "PARADISE LOST"]),
        ];

        for (int a = 0; a < albums.Length; a++)
        {
            var album = albums[a];
            var dir = Directory.CreateDirectory(Path.Combine(inbox, $"Album_{a + 1}")).FullName;
            var cover = Cover(album.Color);
            if (a == 0) File.WriteAllBytes(Path.Combine(dir, "cover.jpg"), cover);
            for (int t = 0; t < album.Titles.Length; t++)
            {
                var path = Path.Combine(dir, $"{t + 1:D2}.wav");
                WriteWav(path, album.Rate, album.Bits, seconds: 0.25, amplitude: 0);
                var track = new Track(path)
                {
                    Title = album.Titles[t], Artist = album.Artist, AlbumArtist = album.Artist, Album = album.Album,
                    Year = album.Year, Genre = album.Genre, TrackNumber = t + 1, TrackTotal = album.Titles.Length,
                };
                track.EmbeddedPictures.Add(PictureInfo.fromBinaryData(cover, PictureInfo.PIC_TYPE.Front));
                track.Save();
            }
            File.WriteAllText(Path.Combine(dir, "01.lrc"), $"[00:00.00] {album.Titles[0]}\n", Encoding.UTF8);
        }
        var backup = Directory.CreateDirectory(Path.Combine(inbox, "Backup")).FullName;
        File.Copy(Path.Combine(inbox, "Album_1", "01.wav"), Path.Combine(backup, "copy.wav"));
    }

    /// <summary>1kHz の正弦波（16 / 24bit PCM・ステレオ）</summary>
    public static void WriteWav(string path, int rate, short bits, double seconds, double amplitude)
    {
        const short channels = 2;
        int frames = (int)(rate * seconds), bytes = bits / 8, size = frames * channels * bytes;
        using var w = new BinaryWriter(File.Create(path));
        w.Write("RIFF"u8); w.Write(36 + size); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write(channels); w.Write(rate);
        w.Write(rate * channels * bytes); w.Write((short)(channels * bytes)); w.Write(bits);
        w.Write("data"u8); w.Write(size);
        for (int i = 0; i < frames; i++)
        {
            int v = (int)(Math.Sin(2 * Math.PI * 1000 * i / rate) * amplitude * ((1 << (bits - 1)) - 1));
            for (int c = 0; c < channels; c++)
                for (int b = 0; b < bytes; b++) w.Write((byte)(v >> (8 * b)));
        }
    }

    public static byte[] Cover(SKColor color, int size = 400)
    {
        using var surface = SKSurface.Create(new SKImageInfo(size, size));
        surface.Canvas.Clear(color);
        using var image = surface.Snapshot();
        using var data = image.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }
}
