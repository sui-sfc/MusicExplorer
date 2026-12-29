using MusicExplorer.Domain;
using MusicExplorer.Infrastructure;
using SkiaSharp;

namespace MusicExplorer.Mac.Services;

/// <summary>DAP 向けにジャケット画像を「ベースライン JPEG・指定解像度以下」へ変換する（Windows 版 WindowsCoverArtOptimizer と同じ役割）</summary>
public sealed class SkiaCoverArtOptimizer : ICoverArtOptimizer
{
    public byte[]? OptimizeToBaselineJpeg(byte[] sourceBytes, int maxDimensionPx = 800, int jpegQuality = 90)
    {
        if (sourceBytes.Length == 0 || maxDimensionPx <= 0) return null;

        // 既に指定解像度以下のベースライン JPEG なら再圧縮しない（劣化防止）
        if (AudioFormats.DetectImageExtension(sourceBytes, null) == ".jpg"
            && AudioFormats.ReadImageDimensions(sourceBytes) is { IsProgressive: false } d
            && d.Width <= maxDimensionPx && d.Height <= maxDimensionPx)
            return null;

        try
        {
            using var source = SKBitmap.Decode(sourceBytes);
            if (source is null) return null;
            double scale = Math.Min(1.0, (double)maxDimensionPx / Math.Max(source.Width, source.Height));
            // JPEG は透明を持てないので、白地に重ねてから保存する
            using var surface = SKSurface.Create(new SKImageInfo(
                Math.Max(1, (int)Math.Round(source.Width * scale)), Math.Max(1, (int)Math.Round(source.Height * scale))));
            surface.Canvas.Clear(SKColors.White);
            using var image = SKImage.FromBitmap(source);
            surface.Canvas.DrawImage(image, surface.Canvas.LocalClipBounds, new SKSamplingOptions(SKCubicResampler.Mitchell));
            using var result = surface.Snapshot();
            using var jpeg = result.Encode(SKEncodedImageFormat.Jpeg, Math.Clamp(jpegQuality, 60, 100));
            return jpeg.ToArray();
        }
        catch
        {
            return null;
        }
    }
}
