using System.Reflection;
using Avalonia.Controls;
using Avalonia.Platform.Storage;

namespace Explorer.Common.Mac;

/// <summary>ダイアログ表示（メインウィンドウを親にする）。閉じるまで戻らない</summary>
public static class Dialogs
{
    /// <summary>お知らせ・エラーの既定の見出し（アプリ名）</summary>
    private static readonly string AppName = Assembly.GetEntryAssembly()?.GetName().Name ?? "Explorer";

    /// <summary>自動操作（スクリーンショット作成など）用。設定すると確認ダイアログを出さずにこの値で答える</summary>
    public static bool? AutoAnswer { get; set; }

    public static string? PickFolder(string title, string? initial) => UiThread.Wait(PickFolderAsync(title, initial));
    public static string? PickFile(string title, string filter, string? initial = null) => UiThread.Wait(PickFileAsync(title, filter, initial));
    public static string? SaveFile(string title, string filter, string fileName) => UiThread.Wait(SaveFileAsync(title, filter, fileName));

    /// <param name="action">実行するボタンの文言（「移動する」など、起きることを動詞で書く）</param>
    public static bool Confirm(string message, string title = "確認", bool warning = false, string action = "続ける") =>
        AutoAnswer ?? Show(new ConfirmDialog(message, title, action, warning));

    public static void Info(string message, string? title = null)
    {
        if (AutoAnswer == null) Show(new ConfirmDialog(message, title ?? AppName, "OK", warning: false, cancel: null));
    }

    public static void Error(string message, string? title = null)
    {
        if (AutoAnswer == null) Show(new ConfirmDialog(message, title ?? AppName, "OK", warning: false, cancel: null));
        else Console.Error.WriteLine($"[{title ?? AppName}] {message}");
    }

    private static bool Show(ConfirmDialog dialog)
    {
        var closed = new TaskCompletionSource<bool>();
        dialog.Closed += (_, _) => closed.TrySetResult(dialog.Accepted);
        if (AppWindow.Main is { IsVisible: true } owner)
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            _ = dialog.ShowDialog(owner);
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Show();
        }
        dialog.Activate();
        return UiThread.Wait(closed.Task);
    }

    private static async Task<string?> PickFolderAsync(string title, string? initial)
    {
        if (AppWindow.Main?.StorageProvider is not { } storage) return null;
        var picked = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            SuggestedStartLocation = await FolderOf(storage, initial),
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private static async Task<string?> PickFileAsync(string title, string filter, string? initial)
    {
        if (AppWindow.Main?.StorageProvider is not { } storage) return null;
        var picked = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            FileTypeFilter = ParseFilter(filter),
            SuggestedStartLocation = await FolderOf(storage, initial),
        });
        return picked.FirstOrDefault()?.TryGetLocalPath();
    }

    private static async Task<string?> SaveFileAsync(string title, string filter, string fileName)
    {
        if (AppWindow.Main?.StorageProvider is not { } storage) return null;
        var picked = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = fileName,
            DefaultExtension = Path.GetExtension(fileName).TrimStart('.'),
            FileTypeChoices = ParseFilter(filter),
            ShowOverwritePrompt = true,
        });
        return picked?.TryGetLocalPath();
    }

    private static async Task<IStorageFolder?> FolderOf(IStorageProvider storage, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var dir = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
        return Directory.Exists(dir) ? await storage.TryGetFolderFromPathAsync(dir) : null;
    }

    /// <summary>WPF 形式のフィルター（"表示名|*.csv;*.txt|すべて|*.*"）を読み替える。拡張子のないファイルも選べるように *.* は * にする</summary>
    public static IReadOnlyList<FilePickerFileType> ParseFilter(string filter) =>
        filter.Split('|').Chunk(2).Where(p => p.Length == 2).Select(p => new FilePickerFileType(p[0])
        {
            Patterns = p[1].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(x => x == "*.*" ? "*" : x).ToList(),
        }).ToList();
}
