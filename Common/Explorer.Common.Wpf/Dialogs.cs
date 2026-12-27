using System.Reflection;
using System.Windows;
using Microsoft.Win32;

namespace Explorer.Common.Wpf;

/// <summary>ダイアログ表示（メインウィンドウを親にする）</summary>
public static class Dialogs
{
    /// <summary>お知らせ・エラーの既定の見出し（アプリ名）</summary>
    private static readonly string AppName = Assembly.GetEntryAssembly()?.GetName().Name ?? "Explorer";

    private static Window? Owner => Application.Current?.MainWindow;

    /// <summary>自動操作（スクリーンショット作成など）用。設定すると確認ダイアログを出さずにこの値で答える</summary>
    public static bool? AutoAnswer { get; set; }

    public static string? PickFolder(string title, string? initial)
    {
        var dlg = new OpenFolderDialog { Title = title, Multiselect = false };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial)) dlg.InitialDirectory = initial;
        return dlg.ShowDialog(Owner) == true ? dlg.FolderName : null;
    }

    public static string? PickFile(string title, string filter, string? initial = null)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        if (!string.IsNullOrWhiteSpace(initial))
        {
            var dir = Directory.Exists(initial) ? initial : Path.GetDirectoryName(initial);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        }
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    public static string? SaveFile(string title, string filter, string fileName)
    {
        var dlg = new SaveFileDialog { Title = title, Filter = filter, FileName = fileName, AddExtension = true };
        return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
    }

    /// <param name="action">実行するボタンの文言（「移動する」など、起きることを動詞で書く）</param>
    public static bool Confirm(string message, string title = "確認", bool warning = false, string action = "続ける")
    {
        if (AutoAnswer is { } answer) return answer;
        var dialog = new ConfirmDialog(message, title, action, warning);
        if (Owner is { IsVisible: true } owner)
        {
            dialog.Owner = owner;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }
        return dialog.ShowDialog() == true;
    }

    public static void Info(string message, string? title = null)
    {
        if (AutoAnswer == null) Show(message, title ?? AppName, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    public static void Error(string message, string? title = null)
    {
        if (AutoAnswer == null) Show(message, title ?? AppName, MessageBoxButton.OK, MessageBoxImage.Error);
        else Console.Error.WriteLine($"[{title ?? AppName}] {message}");
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage icon) =>
        Owner != null
            ? System.Windows.MessageBox.Show(Owner, message, title, buttons, icon)
            : System.Windows.MessageBox.Show(message, title, buttons, icon);
}
