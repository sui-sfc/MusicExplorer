using System.Windows.Media.Imaging;

namespace MusicExplorer.Presentation.Services;

/// <summary>画像の読み込みと JPEG 保存（Windows 版。macOS 版は Skia を使う同名のクラス）</summary>
internal static class ImageCodec
{
    /// <summary>画像を読み込む。decodeWidth が 0 なら元の大きさのまま。読めない画像は null</summary>
    public static ImageSource? Decode(Stream stream, int decodeWidth)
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

    public static void SaveJpeg(ImageSource image, Stream output, int quality)
    {
        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create((BitmapSource)image));
        enc.Save(output);
    }
}
