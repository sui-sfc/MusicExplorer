namespace Explorer.Common;

public static class PathUtil
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    public static StringComparer Comparer { get; } =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    public static string NormalizeDirectory(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    public static bool PathEquals(string a, string b) =>
        string.Equals(NormalizeDirectory(a), NormalizeDirectory(b), Comparison);

    /// <summary>child が parent と同じか、その配下にあるか</summary>
    public static bool IsSameOrUnder(string child, string parent)
    {
        var c = NormalizeDirectory(child);
        var p = NormalizeDirectory(parent);
        if (string.Equals(c, p, Comparison)) return true;
        var prefix = p.EndsWith(Path.DirectorySeparatorChar) || p.EndsWith(Path.AltDirectorySeparatorChar)
            ? p
            : p + Path.DirectorySeparatorChar;
        return c.StartsWith(prefix, Comparison);
    }

    /// <summary>
    /// path のあるボリュームの一番上のフォルダ（Windows は「C:\」や「\\server\share」、macOS は「/」や「/Volumes/名前」）。
    /// Windows 以外の Path.GetPathRoot は、外付けドライブでもカードでも「/」になってしまうので使えない
    /// </summary>
    public static string VolumeRoot(string path)
    {
        var full = Path.GetFullPath(path);
        if (OperatingSystem.IsWindows()) return Path.GetPathRoot(full) ?? "";
        try { return VolumeRoot(full, DriveInfo.GetDrives().Select(d => d.Name)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "/"; }
    }

    /// <summary>マウント先のうち、path を含む最も深いもの</summary>
    internal static string VolumeRoot(string fullPath, IEnumerable<string> mountPoints) =>
        mountPoints.Where(m => IsSameOrUnder(fullPath, m)).MaxBy(m => m.Length) ?? "/";

    public static bool SameVolume(string a, string b) =>
        string.Equals(VolumeRoot(a), VolumeRoot(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>空になったフォルダを stopAt の手前まで削除する</summary>
    public static void DeleteEmptyParents(string? directory, string stopAt)
    {
        try
        {
            while (!string.IsNullOrEmpty(directory)
                   && IsSameOrUnder(directory, stopAt)
                   && !PathEquals(directory, stopAt)
                   && Directory.Exists(directory)
                   && Directory.EnumerateFileSystemEntries(directory).All(IsFinderFile))
            {
                foreach (var file in Directory.EnumerateFiles(directory).ToList()) File.Delete(file);
                Directory.Delete(directory);
                directory = Path.GetDirectoryName(directory);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Finder がフォルダの表示設定を覚えておくためのファイル。これだけが残ったフォルダは空とみなす</summary>
    private static bool IsFinderFile(string path) =>
        OperatingSystem.IsMacOS() && Path.GetFileName(path) == ".DS_Store" && File.Exists(path);
}
