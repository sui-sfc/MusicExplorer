using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Explorer.Common.Wpf;

/// <summary>エクスプローラー・既定のアプリ・ごみ箱との連携</summary>
public static partial class Shell
{
    public static void OpenFolder(string path)
    {
        if (!Directory.Exists(path)) return;
        try
        {
            var psi = new ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"フォルダを開けませんでした:\n{path}\n\n{ex.Message}");
        }
    }

    public static void ShowInExplorer(string filePath)
    {
        try
        {
            if (File.Exists(filePath))
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{filePath}\"") { UseShellExecute = false });
            else
                OpenFolder(Path.GetDirectoryName(filePath) ?? filePath);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"エクスプローラーで表示できませんでした:\n{filePath}\n\n{ex.Message}");
        }
    }

    public static void OpenWithDefaultApp(string filePath)
    {
        if (!File.Exists(filePath)) return;
        try
        {
            Process.Start(new ProcessStartInfo(filePath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialogs.Error($"この形式のファイルを開ける既定のアプリが見つかりませんでした:\n{Path.GetFileName(filePath)}\n\n{ex.Message}");
        }
    }

    public static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Dialogs.Error($"ブラウザーで開けませんでした:\n{url}\n\n{ex.Message}");
        }
    }

    public static void OpenInNotepad(string filePath)
    {
        try
        {
            var psi = new ProcessStartInfo("notepad.exe") { UseShellExecute = false };
            psi.ArgumentList.Add(filePath);
            Process.Start(psi);
        }
        catch (Exception ex)
        {
            Dialogs.Error($"メモ帳で開けませんでした:\n{filePath}\n\n{ex.Message}");
        }
    }

    /// <summary>Windows のごみ箱へ送る（ごみ箱非対応ボリュームでの無警告永久削除を防ぐ）</summary>
    public static void SendToRecycleBin(string filePath)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("ファイルが見つかりません", filePath);

        // 他の処理がこのファイルを使っている間はごみ箱へ送らない（UI を止めないよう待たずに判定）
        if (!FileAccessGate.Shared.TryLock([filePath], out var fileLock))
            throw new IOException($"このファイルは他の処理で使用中のため、今はごみ箱へ送れません。処理の完了後にもう一度お試しください: {filePath}");
        using var _ = fileLock;

        var full = Path.GetFullPath(filePath);
        if (full.StartsWith(@"\\", StringComparison.Ordinal))
            throw new IOException($"ネットワーク共有上のファイルはごみ箱へ送れないため中止しました（代わりに退避フォルダをご利用ください）: {filePath}");

        try
        {
            var root = Path.GetPathRoot(full);
            if (!string.IsNullOrEmpty(root))
            {
                var drive = new DriveInfo(root);
                if (drive.DriveType == DriveType.Network)
                    throw new IOException($"ネットワークドライブ上のファイルはごみ箱へ送れないため中止しました（代わりに退避フォルダをご利用ください）: {filePath}");
            }
        }
        catch (IOException) { throw; }
        catch { }

        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = full + "\0\0",
            // FOF_WANTNUKEWARNING により、ごみ箱に入らず完全削除になる環境（USB/SD 等）では必ず確認ダイアログを出す
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_SILENT,
        };
        int rc = SHFileOperation(ref op);
        if (rc != 0 || op.fAnyOperationsAborted)
            throw new IOException($"ごみ箱へ移動できませんでした（コード {rc}）: {filePath}");
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);
}
