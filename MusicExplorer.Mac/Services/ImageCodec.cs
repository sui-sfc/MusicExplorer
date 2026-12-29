using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace MusicExplorer.Presentation.Services;

/// <summary>画像の読み込みと JPEG 保存（macOS 版。Windows 版は WIC を使う同名のクラス）</summary>
internal static class ImageCodec
{
    /// <summary>画像を読み込む。decodeWidth が 0 なら元の大きさのまま。読めない画像は null</summary>
    public static ImageSource? Decode(Stream stream, int decodeWidth)
    {
        try
        {
            return decodeWidth > 0
                ? Bitmap.DecodeToWidth(stream, decodeWidth, BitmapInterpolationMode.HighQuality)
                : new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    public static void SaveJpeg(ImageSource image, Stream output, int quality)
    {
        if (image is not Bitmap bmp) return;
        var size = bmp.PixelSize;
        using var sk = new SKBitmap(new SKImageInfo(size.Width, size.Height,
            bmp.Format == PixelFormat.Rgba8888 ? SKColorType.Rgba8888 : SKColorType.Bgra8888, SKAlphaType.Premul));
        bmp.CopyPixels(new PixelRect(size), sk.GetPixels(), sk.ByteCount, sk.RowBytes);
        sk.Encode(output, SKEncodedImageFormat.Jpeg, quality);
    }
}
