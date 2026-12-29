using Explorer.Common.Mac;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

/// <summary>macOS 版の共通部品（Common）。macOS の機能を直接呼ぶものは、macOS で実行したときだけ中身まで確かめる</summary>
public class MacTests
{
    [Theory]
    [InlineData("/Users/me/Music/a.flac", "/")]
    [InlineData("/Volumes/WALKMAN/MUSIC/a.flac", "/Volumes/WALKMAN")]
    [InlineData("/Volumes/WALKMAN2/a.flac", "/")]
    public void VolumeRoot_PicksDeepestMountPoint(string path, string expected)
    {
        if (OperatingSystem.IsWindows()) return;
        Assert.Equal(expected, PathUtil.VolumeRoot(path, ["/", "/Volumes/WALKMAN"]));
    }

    [Fact]
    public void FileFilter_IsConvertedFromWpfFormat()
    {
        var types = Dialogs.ParseFilter("M3U プレイリスト|*.m3u8;*.m3u|すべてのファイル|*.*");
        Assert.Equal(["M3U プレイリスト", "すべてのファイル"], types.Select(t => t.Name));
        Assert.Equal(["*.m3u8", "*.m3u"], types[0].Patterns!);
        Assert.Equal(["*"], types[1].Patterns!);
    }

    [Fact]
    public void LoginItem_EscapesBundlePath()
    {
        var plist = new LoginItem("com.example.app", "--tray").BuildPlist("/Applications/A & B.app");
        var strings = System.Xml.Linq.XDocument.Parse(plist).Descendants("array").Single().Elements().Select(e => e.Value);
        Assert.Equal(["/usr/bin/open", "-g", "-a", "/Applications/A & B.app", "--args", "--tray"], strings);
        Assert.Equal(Path.GetFullPath("/Applications/A.app"), LoginItem.FindBundle("/Applications/A.app/Contents/MacOS/"));
    }

    [Fact]
    public void MoveToTrash_RemovesFileFromFolder()
    {
        if (!OperatingSystem.IsMacOS()) return;
        // ゴミ箱はホームのボリュームで確かめる
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), $"musicexplorer-テスト-{Guid.NewGuid():N}.txt");
        File.WriteAllText(path, "x");
        Shell.SendToRecycleBin(path);
        Assert.False(File.Exists(path));
        Assert.NotNull(MacNative.MoveToTrash(path)); // もうないファイルは失敗として返る
    }

    [Fact]
    public void Thumbnail_IsResizedAndRotated()
    {
        if (!OperatingSystem.IsMacOS()) return;
        using var t = new TempDir();
        var source = Path.Combine(t.Path, "元.jpg");
        // 8x4 の JPEG（向きの情報なし）
        File.WriteAllBytes(source, Convert.FromBase64String(SmallJpeg));
        var upright = Path.Combine(t.Path, "a.jpg");
        var rotated = Path.Combine(t.Path, "b.jpg");
        Assert.True(MacNative.CreateThumbnail(source, upright, 4));
        Assert.True(MacNative.CreateThumbnail(File.ReadAllBytes(source), rotated, 4, orientation: 6));
        Assert.Equal((4, 2), JpegSize(upright));
        Assert.Equal((2, 4), JpegSize(rotated)); // 縦向きの画像は、画素の並びも縦になる
        Assert.Equal(1, MacNative.ReadOrientation(source));
        Assert.False(MacNative.CreateThumbnail("not an image"u8, Path.Combine(t.Path, "c.jpg"), 4));
    }

    /// <summary>JPEG の SOF から幅と高さを読む</summary>
    private static (int Width, int Height) JpegSize(string path)
    {
        var b = File.ReadAllBytes(path);
        for (int i = 2; i + 9 < b.Length; i += 2 + (b[i + 2] << 8 | b[i + 3]))
            if (b[i + 1] is 0xC0 or 0xC2) return (b[i + 7] << 8 | b[i + 8], b[i + 5] << 8 | b[i + 6]);
        throw new InvalidDataException("SOF がありません");
    }

    private const string SmallJpeg = "/9j/4AAQSkZJRgABAQAAAAAAAAD/2wBDAA0JCgsKCA0LCgsODg0PEyAVExISEyccHhcgLikxMC4pLSwzOko+MzZGNywtQFdBRkxOUlNSMj5aYVpQYEpRUk//2wBDAQ4ODhMREyYVFSZPNS01T09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT09PT0//wAARCAAEAAgDASIAAhEBAxEB/8QAFQABAQAAAAAAAAAAAAAAAAAAAAX/xAAUEAEAAAAAAAAAAAAAAAAAAAAA/8QAFAEBAAAAAAAAAAAAAAAAAAAABv/EABQRAQAAAAAAAAAAAAAAAAAAAAD/2gAMAwEAAhEDEQA/ALgAOQv/2Q==";
}
