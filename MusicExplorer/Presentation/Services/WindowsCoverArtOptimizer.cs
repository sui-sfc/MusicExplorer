using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MusicExplorer.Domain;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Presentation.Services;

/// <summary>
/// WPF (WIC) を使って DAP 向けにジャケット画像を「ベースライン JPEG・指定解像度以下」へ変換するオプティマイザ。
/// Walkman や一部 DAP・カーオーディオで表示できないプログレッシブ JPEG や 2000px 超の巨大画像・PNG を安全に最適化する。
/// </summary>
public sealed class WindowsCoverArtOptimizer : ICoverArtOptimizer
{
    public byte[]? OptimizeToBaselineJpeg(byte[] sourceBytes, int maxDimensionPx = 800, int jpegQuality = 90)
    {
        if (sourceBytes.Length == 0 || maxDimensionPx <= 0) return null;

        // 既に指定解像度以下のベースライン JPEG なら再圧縮せずスキップ（劣化防止）
        var ext = AudioFormats.DetectImageExtension(sourceBytes, null);
        var dims = AudioFormats.ReadImageDimensions(sourceBytes);
        if (ext == ".jpg" && dims is { } d && !d.IsProgressive && d.Width <= maxDimensionPx && d.Height <= maxDimensionPx)
            return null;

        try
        {
            using var ms = new MemoryStream(sourceBytes);
            var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count == 0) return null;
            BitmapSource frame = decoder.Frames[0];

            double scale = Math.Min(1.0, Math.Min((double)maxDimensionPx / frame.PixelWidth, (double)maxDimensionPx / frame.PixelHeight));
            if (scale < 0.999)
            {
                var transformed = new TransformedBitmap(frame, new ScaleTransform(scale, scale));
                transformed.Freeze();
                frame = transformed;
            }

            // JpegBitmapEncoder は常にベースライン（非プログレッシブ）JPEG を生成する
            var encoder = new JpegBitmapEncoder { QualityLevel = Math.Clamp(jpegQuality, 60, 100) };
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var outMs = new MemoryStream();
            encoder.Save(outMs);
            return outMs.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
