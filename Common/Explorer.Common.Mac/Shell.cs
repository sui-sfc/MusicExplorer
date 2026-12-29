using System.Diagnostics;

namespace Explorer.Common.Mac;

/// <summary>Finder・既定のアプリ・ゴミ箱・通知との連携</summary>
public static class Shell
{
    public static void OpenFolder(string path)
    {
        if (Directory.Exists(path)) Open($"フォルダを開けませんでした:\n{path}", path);
    }

    public static void ShowInExplorer(string filePath)
    {
        if (File.Exists(filePath)) Open($"Finder で表示できませんでした:\n{filePath}", "-R", filePath);
        else OpenFolder(Path.GetDirectoryName(filePath) ?? filePath);
    }

    public static void OpenWithDefaultApp(string filePath)
    {
        if (File.Exists(filePath)) Open($"この形式のファイルを開ける既定のアプリが見つかりませんでした:\n{Path.GetFileName(filePath)}", filePath);
    }

    public static void OpenUrl(string url) => Open($"ブラウザーで開けませんでした:\n{url}", url);

    public static void OpenInNotepad(string filePath) => Open($"テキストエディットで開けませんでした:\n{filePath}", "-e", filePath);

    /// <summary>通知センターに知らせる（失敗しても何もしない）</summary>
    public static void Notify(string title, string message)
    {
        if (!OperatingSystem.IsMacOS()) return;
        // 文字列はスクリプトに埋め込まず引数で渡す（カメラ名などに記号が入っていても安全なように）
        try
        {
            using var _ = Start("/usr/bin/osascript",
                "-e", "on run argv", "-e", "display notification (item 2 of argv) with title (item 1 of argv)", "-e", "end run", title, message);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    }

    /// <summary>ゴミ箱へ送る。ゴミ箱を使えない場所（ネットワークなど）では、削除せずに例外にする</summary>
    public static void SendToRecycleBin(string filePath)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("ファイルが見つかりません", filePath);

        // 他の処理がこのファイルを使っている間はゴミ箱へ送らない（UI を止めないよう待たずに判定）
        if (!FileAccessGate.Shared.TryLock([filePath], out var fileLock))
            throw new IOException($"このファイルは他の処理で使用中のため、今はゴミ箱へ送れません。処理の完了後にもう一度お試しください: {filePath}");
        using var _ = fileLock;

        if (MacNative.MoveToTrash(Path.GetFullPath(filePath)) is { } error)
            throw new IOException($"ゴミ箱へ移動できませんでした（{error}）: {filePath}");
    }

    /// <summary>open コマンドで開く。結果は待たず、失敗したら知らせる</summary>
    private static async void Open(string failure, params string[] args)
    {
        string? error = null;
        try
        {
            using var process = Start(OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open", args);
            await process.WaitForExitAsync();
            if (process.ExitCode != 0) error = $"open: {process.ExitCode}";
        }
        catch (Exception ex) { error = ex.Message; }
        if (error != null) Dialogs.Error($"{failure}\n\n{error}");
    }

    private static Process Start(string file, params string[] args)
    {
        var psi = new ProcessStartInfo(file) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi)!;
    }
}
