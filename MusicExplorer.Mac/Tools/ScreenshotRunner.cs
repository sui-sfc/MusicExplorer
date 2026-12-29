using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using MusicExplorer.Infrastructure;
using MusicExplorer.Mac.Views;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac.Tools;

/// <summary>
/// 配布するアプリそのものを動かして確かめる（MusicExplorer --screenshots &lt;出力フォルダ&gt;）。
/// デモの曲で お試し → コピー → 元に戻す → コピー を実行し、全タブを PNG に保存して終了する。
/// 失敗したら screenshot-error.txt を残し、終了コード 1 で終わる。
/// </summary>
internal static class ScreenshotRunner
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "MusicExplorerDemo");

    /// <summary>出力フォルダ（指定がなければ null）。利用者の設定や履歴に触れないよう、保存先も一時フォルダに切り替える</summary>
    public static string? Prepare(string[] args)
    {
        int index = Array.IndexOf(args, "--screenshots");
        if (index < 0 || index + 1 >= args.Length) return null;
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        Environment.SetEnvironmentVariable(AppPaths.DataDirEnvironmentVariable, Path.Combine(Root, "data"));
        Dialogs.AutoAnswer = true;
        return Directory.CreateDirectory(args[index + 1]).FullName;
    }

    public static async Task RunAsync(IClassicDesktopStyleApplicationLifetime app, MainWindow window, MainViewModel vm, string outputDir)
    {
        int exitCode = 0;
        try
        {
            var output = Path.Combine(Root, "Music");
            int Copied() => Directory.Exists(output) ? Directory.EnumerateFiles(output, "*.wav", SearchOption.AllDirectories).Count() : 0;

            await Task.Run(() => DemoLibrary.Create(Path.Combine(Root, "Inbox")));
            window.Width = 1440;
            window.Height = 900;
            vm.InputDirectory = Path.Combine(Root, "Inbox");
            vm.OutputDirectory = output;
            vm.TrashDirectory = Path.Combine(Root, "重複");

            vm.OperationMode = OperationMode.DryRun;
            await vm.StartAsync();
            Check(Copied() == 0, "お試しではコピーしない");
            vm.OperationMode = OperationMode.Copy;
            await vm.StartAsync();
            Check(Copied() == 9, "9 曲をコピーする");
            Check(vm.UndoLastRunCommand.CanExecute(null), "直前の実行を元に戻せる");
            vm.UndoLastRunCommand.Execute(null);
            do await Task.Delay(100); while (vm.IsRunning);
            Check(Copied() == 0, "元に戻すとコピーが消える");
            await vm.StartAsync();
            Check(Copied() == 9, "元に戻したあとにもう一度コピーできる");

            await vm.Library.EnsureLoadedAsync();
            vm.Library.Selected = vm.Library.Rows.FirstOrDefault()?.FirstOrDefault();
            Check(vm.Library.Selected != null, "ライブラリに曲が並ぶ");
            await vm.TagManager.EnsureLoadedAsync();
            await vm.Health.EnsureLoadedAsync();

            var tabs = window.FindControl<TabControl>("MainTabs")!;
            foreach (var dark in new[] { false, true })
            {
                vm.IsDarkTheme = dark;
                foreach (var tab in tabs.Items.OfType<TabItem>())
                {
                    tabs.SelectedItem = tab;
                    await Task.Delay(700);
                    foreach (var button in window.GetVisualDescendants().OfType<IconButton>().Where(b => b.IsEffectivelyVisible))
                        Check(button.Bounds.Width + button.Margin.Left + button.Margin.Right + 1 >= button.DesiredSize.Width,
                            $"「{button.Content}」の文字が見切れない");
                    Save(window, Path.Combine(outputDir, $"{tab.Name}{(dark ? "-dark" : "")}.png"));
                }
            }
            tabs.SelectedItem = window.FindControl<TabItem>("OrganizeTab");
            await Task.Delay(300);
            var organize = window.GetVisualDescendants().OfType<OrganizeView>().Single();
            organize.FindControl<Expander>("OptionsExpander")!.IsExpanded = true;
            await Task.Delay(300);
            vm.OperationMode = OperationMode.DryRun;
            await vm.StartAsync();
            await Task.Delay(700);
            Save(window, Path.Combine(outputDir, "OrganizeTab-options.png"));
            var logScroll = organize.FindControl<ListBox>("LogListBox")!.GetVisualDescendants().OfType<ScrollViewer>().First();
            Check(logScroll.Offset.Y > 0 && logScroll.Offset.Y + logScroll.Viewport.Height >= logScroll.Extent.Height - 16,
                "自動スクロールでログの最後の行まで進む");
            Check(organize.FindControl<ListBox>("LogListBox")!.Bounds.Height >= 100, "詳細オプションを開いても実行ログが見える");
            window.Height = window.MinHeight;
            await Task.Delay(700);
            Save(window, Path.Combine(outputDir, "OrganizeTab-small.png"));
            Check(organize.FindControl<ListBox>("LogListBox")!.Bounds.Height >= 100, "いちばん小さいウィンドウでも実行ログが見える");

            if (File.Exists(AppPaths.CrashLog)) throw new InvalidOperationException(File.ReadAllText(AppPaths.CrashLog));
        }
        catch (Exception ex)
        {
            exitCode = 1;
            Console.Error.WriteLine(ex);
            File.WriteAllText(Path.Combine(outputDir, "screenshot-error.txt"), ex.ToString());
        }
        app.Shutdown(exitCode);
    }

    private static void Check(bool ok, string expected)
    {
        if (!ok) throw new InvalidOperationException($"確認に失敗しました: {expected}");
    }

    private static void Save(Window window, string path)
    {
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)window.Bounds.Width * 2, (int)window.Bounds.Height * 2), new Vector(192, 192));
        bitmap.Render(window);
        bitmap.Save(path, new PngBitmapEncoderOptions());
    }
}
