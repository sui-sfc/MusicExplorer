using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Presentation.Services;

/// <summary>
/// アルバムジャケット画像をバックグラウンドで読み込む。
/// 1. 同じフォルダの外部ジャケット（cover.jpg / folder.jpg 等）を優先
/// 2. なければ楽曲ファイルの埋め込みジャケット（APIC / METADATA_BLOCK_PICTURE / covr）を抽出
/// 3. 生成したサムネイルは %LocalAppData%\MusicExplorer\thumbs にディスクキャッシュし高速化
/// </summary>
public static class ArtworkLoader
{
    private const int MemoryCacheLimit = 400;

    private static readonly ConcurrentDictionary<string, ImageSource?> Memory = new(StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentQueue<string> MemoryOrder = new();
    private static readonly SemaphoreSlim Gate = new(Math.Clamp(Environment.ProcessorCount / 2, 2, 6));
    private static readonly AtlMetadataExtractor Extractor = new();

    public static string CacheDirectory => Path.Combine(AppPaths.DataDirectory, "thumbs");

    public static int BucketWidth(double displayWidth) => displayWidth switch
    {
        <= 170 => 200,
        <= 260 => 300,
        <= 400 => 440,
        _ => 800,
    };

    public static async Task<ImageSource?> LoadAsync(
        string audioPath, string? externalCoverPath = null, int decodeWidth = 200, CancellationToken ct = default)
    {
        var sourceKey = !string.IsNullOrEmpty(externalCoverPath) && File.Exists(externalCoverPath)
            ? externalCoverPath
            : audioPath;
        var key = BuildMemoryKey(sourceKey, decodeWidth);
        if (Memory.TryGetValue(key, out var cached)) return cached;

        await Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (Memory.TryGetValue(key, out cached)) return cached;
            var image = await Task.Run(() => LoadOrCreate(audioPath, externalCoverPath, decodeWidth), ct).ConfigureAwait(false);
            Remember(key, image);
            return image;
        }
        catch (OperationCanceledException) { return null; }
        finally { Gate.Release(); }
    }

    private static string BuildMemoryKey(string sourceKey, int decodeWidth)
    {
        try
        {
            var info = new FileInfo(sourceKey);
            if (info.Exists)
                return $"{decodeWidth}|{sourceKey}|{info.LastWriteTimeUtc.Ticks}|{info.Length}";
        }
        catch { }
        return $"{decodeWidth}|{sourceKey}";
    }

    private static void Remember(string key, ImageSource? image)
    {
        if (Memory.TryAdd(key, image)) MemoryOrder.Enqueue(key);
        while (Memory.Count > MemoryCacheLimit && MemoryOrder.TryDequeue(out var old))
            Memory.TryRemove(old, out _);
    }

    public static void ClearDiskCache()
    {
        Memory.Clear();
        while (MemoryOrder.TryDequeue(out _)) { }
        if (Directory.Exists(CacheDirectory)) Directory.Delete(CacheDirectory, recursive: true);
    }

    public static long DiskCacheBytes()
    {
        try
        {
            return Directory.Exists(CacheDirectory)
                ? new DirectoryInfo(CacheDirectory).EnumerateFiles().Sum(f => f.Length)
                : 0;
        }
        catch { return 0; }
    }

    private static ImageSource? LoadOrCreate(string audioPath, string? externalCoverPath, int decodeWidth)
    {
        try
        {
            string targetPath = !string.IsNullOrEmpty(externalCoverPath) && File.Exists(externalCoverPath)
                ? externalCoverPath
                : audioPath;
            bool isExternalImage = !string.Equals(targetPath, audioPath, StringComparison.OrdinalIgnoreCase);

            var info = new FileInfo(targetPath);
            if (!info.Exists) return null;

            var id = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(
                $"{info.FullName.ToUpperInvariant()}|{info.LastWriteTimeUtc.Ticks}|{info.Length}|{decodeWidth}")));
            var cacheFile = Path.Combine(CacheDirectory, id + ".jpg");

            if (File.Exists(cacheFile))
            {
                var fromCache = DecodeFile(cacheFile, 0);
                if (fromCache != null) return fromCache;
            }

            BitmapSource? image = null;
            if (isExternalImage)
            {
                image = DecodeFile(targetPath, decodeWidth);
            }
            else
            {
                var art = Extractor.TryExtractCoverArt(audioPath);
                if (art?.Data is { Length: > 0 })
                {
                    using var ms = new MemoryStream(art.Data, writable: false);
                    image = DecodeStream(ms, decodeWidth);
                }
            }

            if (image != null) TrySave(image, cacheFile);
            return image;
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeFile(string path, int decodeWidth)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return DecodeStream(stream, decodeWidth);
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodeStream(Stream stream, int decodeWidth)
    {
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodeWidth > 0) bmp.DecodePixelWidth = decodeWidth;
            bmp.StreamSource = stream;
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch
        {
            return null;
        }
    }

    private static void TrySave(BitmapSource image, string cacheFile)
    {
        string? tmp = null;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
            tmp = $"{cacheFile}.{Guid.NewGuid():N}.tmp";
            var enc = new JpegBitmapEncoder { QualityLevel = 88 };
            enc.Frames.Add(BitmapFrame.Create(image));
            using (var fs = File.Create(tmp)) enc.Save(fs);
            File.Move(tmp, cacheFile, overwrite: true);
        }
        catch
        {
            if (tmp != null && File.Exists(tmp))
                try { File.Delete(tmp); } catch { }
        }
    }
}
