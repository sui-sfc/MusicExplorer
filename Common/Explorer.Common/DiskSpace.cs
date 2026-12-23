using System.Runtime.InteropServices;

namespace Explorer.Common;

/// <summary>コピー・移動するファイル 1 件の予定</summary>
public readonly record struct PlannedTransfer(string Source, string Destination, long Bytes, bool Move);

/// <summary>保存先の空き容量が足りないため、何も変更せずに中止した</summary>
public sealed class InsufficientSpaceException(string message) : IOException(message);

/// <summary>ファイル操作を始める前の空き容量の確認</summary>
public static class DiskSpace
{
    /// <summary>
    /// 足りないドライブがあれば <see cref="InsufficientSpaceException"/> を投げる。
    /// 同じドライブ内の移動と、出力先に同じサイズのファイルがあるもの（再実行でスキップされる）は数えない。
    /// 空き容量が分からない場所は確認せずに続ける。
    /// </summary>
    public static void EnsureEnough(IEnumerable<PlannedTransfer> plan, Func<string, long?>? freeBytes = null)
    {
        freeBytes ??= GetFreeBytes;
        var shortages = plan
            .Where(t => !(t.Move && PathUtil.SameVolume(t.Source, t.Destination)))
            .GroupBy(t => Path.GetPathRoot(Path.GetFullPath(t.Destination)) ?? "", StringComparer.OrdinalIgnoreCase)
            .Select(g => (Root: g.Key, Free: freeBytes(g.First().Destination), Files: g))
            .Where(x => x.Free.HasValue)
            // 出力先を 1 件ずつ見るのは、全部書くと足りないときだけにする
            .Where(x => x.Files.Sum(t => t.Bytes) > x.Free!.Value)
            .Select(x => (x.Root, Free: x.Free!.Value, Need: x.Files.Where(t => !LikelyExists(t)).Sum(t => t.Bytes)))
            .Where(x => x.Need > x.Free)
            .ToList();
        if (shortages.Count == 0) return;

        throw new InsufficientSpaceException(
            "空き容量が足りないため、ファイルを変更せずに中止しました。\n"
            + string.Join("\n", shortages.Select(x =>
                $"{x.Root}  必要 {Format(x.Need)} / 空き {Format(x.Free)}（あと {Format(x.Need - x.Free)}）")));
    }

    private static bool LikelyExists(PlannedTransfer t)
    {
        for (int n = 0; ; n++)
        {
            var info = new FileInfo(n == 0 ? t.Destination : FileOperator.Numbered(t.Destination, n));
            if (!info.Exists) return false;
            if (info.Length == t.Bytes) return true;
        }
    }

    /// <summary>path に書き込める残りのバイト数（未作成なら存在する最も近い親で調べる）。分からなければ null</summary>
    public static long? GetFreeBytes(string path)
    {
        try
        {
            var dir = Path.GetFullPath(path);
            while (!Directory.Exists(dir))
            {
                if (Path.GetDirectoryName(dir) is not { Length: > 0 } parent) return null;
                dir = parent;
            }
            if (!OperatingSystem.IsWindows()) return new DriveInfo(dir).AvailableFreeSpace;
            // DriveInfo はネットワークフォルダを扱えないため、API を直接呼ぶ
            return GetDiskFreeSpaceEx(Path.EndsInDirectorySeparator(dir) ? dir : dir + "\\", out var free, 0, 0)
                ? (long)Math.Min(free, long.MaxValue) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static string Format(long bytes) => bytes >= 1L << 30
        ? $"{bytes / (double)(1L << 30):N1} GB"
        : $"{Math.Ceiling(bytes / (double)(1L << 20)):N0} MB";

    [DllImport("kernel32.dll", EntryPoint = "GetDiskFreeSpaceExW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetDiskFreeSpaceEx(string directory, out ulong freeToCaller, nint total, nint totalFree);
}
