using System.Runtime.InteropServices;

namespace Explorer.Common.Mac;

/// <summary>macOS 標準の機能（Foundation / ImageIO）を直接呼ぶ。ほかの OS では何もしない</summary>
public static partial class MacNative
{
    // ===================== ゴミ箱（NSFileManager） =====================

    /// <returns>失敗したときの理由。成功なら null</returns>
    public static string? MoveToTrash(string path)
    {
        if (!OperatingSystem.IsMacOS()) return "macOS 以外では使えません";
        var pool = objc_autoreleasePoolPush();
        try
        {
            var url = FileUrl(path, out var owned);
            try
            {
                var manager = Send(objc_getClass("NSFileManager"), "defaultManager");
                if (SendTrash(manager, sel_registerName("trashItemAtURL:resultingItemURL:error:"), url, 0, out var error) != 0) return null;
                return error == 0 ? "不明なエラー" : ToManaged(Send(error, "localizedDescription"));
            }
            finally { CFRelease(owned); }
        }
        finally { objc_autoreleasePoolPop(pool); }
    }

    // ===================== 画像の縮小（ImageIO） =====================

    /// <summary>
    /// 画像（JPEG / HEIC / RAW など macOS が読める形式）を、向きを直して縮小した JPEG にする。
    /// </summary>
    /// <param name="maxPixel">長い方の辺の最大ピクセル数</param>
    /// <returns>保存できたら true。読めない形式なら false</returns>
    public static bool CreateThumbnail(string sourcePath, string jpegPath, int maxPixel)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        FileUrl(sourcePath, out var url);
        try { return WriteThumbnail(CGImageSourceCreateWithURL(url, 0), jpegPath, maxPixel, orientation: 0); }
        finally { CFRelease(url); }
    }

    /// <param name="orientation">EXIF の向き（1〜8）。0 なら画像に書かれている向きを使う</param>
    public static unsafe bool CreateThumbnail(ReadOnlySpan<byte> image, string jpegPath, int maxPixel, int orientation = 0)
    {
        if (!OperatingSystem.IsMacOS()) return false;
        nint data;
        fixed (byte* p = image) data = CFDataCreate(0, p, image.Length);
        try { if (!WriteThumbnail(CGImageSourceCreateWithData(data, 0), jpegPath, maxPixel, orientation)) return false; }
        finally { CFRelease(data); }
        // 向きを書き込んだだけでは表示側が回してくれないので、もう一度通して画素の並びから直す
        return orientation is 0 or 1 || CreateThumbnail(jpegPath, jpegPath, maxPixel);
    }

    /// <summary>画像に書かれている EXIF の向き（1〜8）。読めなければ 1</summary>
    public static int ReadOrientation(string path)
    {
        if (!OperatingSystem.IsMacOS()) return 1;
        nint source = 0, properties = 0;
        FileUrl(path, out var url);
        try
        {
            source = CGImageSourceCreateWithURL(url, 0);
            if (source != 0) properties = CGImageSourceCopyPropertiesAtIndex(source, 0, 0);
            if (properties == 0) return 1;
            var number = CFDictionaryGetValue(properties, Constant(ImageIO, "kCGImagePropertyOrientation"));
            return number != 0 && CFNumberGetValue(number, 3, out var value) != 0 && value is >= 1 and <= 8 ? value : 1;
        }
        finally
        {
            CFRelease(properties);
            CFRelease(source);
            CFRelease(url);
        }
    }

    private static bool WriteThumbnail(nint source, string jpegPath, int maxPixel, int orientation)
    {
        if (source == 0) return false;
        nint options = 0, image = 0, url = 0, type = 0, destination = 0, properties = 0;
        try
        {
            var yes = Constant(CoreFoundation, "kCFBooleanTrue");
            var size = Number(maxPixel);
            options = Dictionary(
                (Constant(ImageIO, "kCGImageSourceCreateThumbnailFromImageAlways"), yes),
                (Constant(ImageIO, "kCGImageSourceCreateThumbnailWithTransform"), orientation == 0 ? yes : Constant(CoreFoundation, "kCFBooleanFalse")),
                (Constant(ImageIO, "kCGImageSourceThumbnailMaxPixelSize"), size));
            CFRelease(size);
            image = CGImageSourceCreateThumbnailAtIndex(source, 0, options);
            if (image == 0) return false;

            FileUrl(jpegPath, out url);
            type = CFString("public.jpeg");
            destination = CGImageDestinationCreateWithURL(url, type, 1, 0);
            if (destination == 0) return false;
            var quality = Number(0.85);
            var direction = Number(orientation == 0 ? 1 : orientation);
            properties = Dictionary(
                (Constant(ImageIO, "kCGImageDestinationLossyCompressionQuality"), quality),
                (Constant(ImageIO, "kCGImagePropertyOrientation"), direction));
            CFRelease(quality);
            CFRelease(direction);
            CGImageDestinationAddImage(destination, image, properties);
            return CGImageDestinationFinalize(destination) != 0;
        }
        finally
        {
            foreach (var h in (ReadOnlySpan<nint>)[properties, destination, type, url, image, options, source]) CFRelease(h);
        }
    }

    // ===================== 補助 =====================

    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    private const string ImageIO = "/System/Library/Frameworks/ImageIO.framework/ImageIO";
    private const string ObjC = "/usr/lib/libobjc.dylib";
    private const uint Utf8 = 0x08000100;

    /// <summary>ファイルの URL（CFURL は NSURL としてもそのまま使える）。使い終わったら owned を CFRelease する</summary>
    private static nint FileUrl(string path, out nint owned)
    {
        var s = CFString(path);
        try { return owned = CFURLCreateWithFileSystemPath(0, s, 0, 0); }
        finally { CFRelease(s); }
    }

    private static nint CFString(string s) => CFStringCreateWithCString(0, s, Utf8);
    private static nint Number(int value) => CFNumberCreateInt(0, 3, in value);        // kCFNumberSInt32Type
    private static nint Number(double value) => CFNumberCreateDouble(0, 6, in value);  // kCFNumberFloat64Type

    private static nint Constant(string library, string name) =>
        Marshal.ReadIntPtr(NativeLibrary.GetExport(NativeLibrary.Load(library), name));

    private static nint Dictionary(params ReadOnlySpan<(nint Key, nint Value)> items)
    {
        var lib = NativeLibrary.Load(CoreFoundation);
        var dict = CFDictionaryCreateMutable(0, 0,
            NativeLibrary.GetExport(lib, "kCFTypeDictionaryKeyCallBacks"), NativeLibrary.GetExport(lib, "kCFTypeDictionaryValueCallBacks"));
        foreach (var (key, value) in items) CFDictionarySetValue(dict, key, value);
        return dict;
    }

    private static string ToManaged(nint nsString) =>
        Marshal.PtrToStringUTF8(Send(nsString, "UTF8String")) ?? "";

    private static nint Send(nint receiver, string selector) => SendRaw(receiver, sel_registerName(selector));

    private static void CFRelease(nint handle)
    {
        if (handle != 0) CFReleaseRaw(handle);
    }

    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint objc_getClass(string name);
    [LibraryImport(ObjC, StringMarshalling = StringMarshalling.Utf8)] private static partial nint sel_registerName(string name);
    [LibraryImport(ObjC)] private static partial nint objc_autoreleasePoolPush();
    [LibraryImport(ObjC)] private static partial void objc_autoreleasePoolPop(nint pool);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial nint SendRaw(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")] private static partial byte SendTrash(nint receiver, nint selector, nint url, nint resultingUrl, out nint error);

    [LibraryImport(CoreFoundation, EntryPoint = "CFRelease")] private static partial void CFReleaseRaw(nint handle);
    [LibraryImport(CoreFoundation, StringMarshalling = StringMarshalling.Utf8)] private static partial nint CFStringCreateWithCString(nint allocator, string s, uint encoding);
    [LibraryImport(CoreFoundation)] private static partial nint CFURLCreateWithFileSystemPath(nint allocator, nint path, nint style, byte isDirectory);
    [LibraryImport(CoreFoundation)] private static unsafe partial nint CFDataCreate(nint allocator, byte* bytes, nint length);
    [LibraryImport(CoreFoundation, EntryPoint = "CFNumberCreate")] private static partial nint CFNumberCreateInt(nint allocator, nint type, in int value);
    [LibraryImport(CoreFoundation, EntryPoint = "CFNumberCreate")] private static partial nint CFNumberCreateDouble(nint allocator, nint type, in double value);
    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryCreateMutable(nint allocator, nint capacity, nint keyCallBacks, nint valueCallBacks);
    [LibraryImport(CoreFoundation)] private static partial void CFDictionarySetValue(nint dictionary, nint key, nint value);

    [LibraryImport(ImageIO)] private static partial nint CGImageSourceCreateWithURL(nint url, nint options);
    [LibraryImport(CoreFoundation)] private static partial nint CFDictionaryGetValue(nint dictionary, nint key);
    [LibraryImport(CoreFoundation)] private static partial byte CFNumberGetValue(nint number, nint type, out int value);

    [LibraryImport(ImageIO)] private static partial nint CGImageSourceCopyPropertiesAtIndex(nint source, nint index, nint options);
    [LibraryImport(ImageIO)] private static partial nint CGImageSourceCreateWithData(nint data, nint options);
    [LibraryImport(ImageIO)] private static partial nint CGImageSourceCreateThumbnailAtIndex(nint source, nint index, nint options);
    [LibraryImport(ImageIO)] private static partial nint CGImageDestinationCreateWithURL(nint url, nint type, nint count, nint options);
    [LibraryImport(ImageIO)] private static partial void CGImageDestinationAddImage(nint destination, nint image, nint properties);
    [LibraryImport(ImageIO)] private static partial byte CGImageDestinationFinalize(nint destination);
}
