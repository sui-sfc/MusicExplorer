using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using MusicExplorer.Infrastructure;
using MusicExplorer.Mac.Tools;
using MusicExplorer.Mac.Views;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac.Tests;

/// <summary>
/// 本物の画面を組み立てて、整理の実行から全タブの表示までを通す。
/// 環境変数 MUSICEXPLORER_SCREENSHOTS にフォルダを指定すると、各タブの画像も保存する。
/// </summary>
public sealed class ScreenTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("MusicExplorerMac").FullName;

    public ScreenTests()
    {
        Environment.SetEnvironmentVariable(AppPaths.DataDirEnvironmentVariable, Path.Combine(_root, "data"));
        Dialogs.AutoAnswer = true;
    }

    public void Dispose()
    {
        Dialogs.AutoAnswer = null;
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    [Fact]
    public Task AllTabs_WorkEndToEnd_WithoutBindingErrors() => HeadlessApp.Run(async () =>
    {
        var inbox = Path.Combine(_root, "Inbox");
        var output = Path.Combine(_root, "Music");
        DemoLibrary.Create(inbox);
        AppPaths.EnsureCreated();
        HeadlessApp.BindingErrors.Clear();

        var services = new ServiceCollection();
        App.ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        var window = provider.GetRequiredService<MainWindow>();
        var vm = provider.GetRequiredService<MainViewModel>();
        window.Width = 1440;
        window.Height = 1000;
        window.Show();
        var tabs = window.FindControl<TabControl>("MainTabs")!;

        // 整理（確認だけ → コピー）
        vm.InputDirectory = inbox;
        vm.OutputDirectory = output;
        vm.TrashDirectory = Path.Combine(_root, "重複");
        vm.OperationMode = OperationMode.DryRun;
        await vm.StartAsync();
        Assert.False(Directory.Exists(output) && Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories).Any());
        vm.OperationMode = OperationMode.Copy;
        await vm.StartAsync();
        Assert.Equal(9, Directory.EnumerateFiles(output, "*.wav", SearchOption.AllDirectories).Count());

        await Show(window, tabs, "OrganizeTab", "organize");
        var organize = window.GetVisualDescendants().OfType<OrganizeView>().Single();
        organize.FindControl<TabControl>("OrganizeSubTabs")!.SelectedIndex = 1;
        await Settle();
        Assert.NotEmpty(organize.GetVisualDescendants().OfType<DataGridRow>());
        Save(window, "organize-files");
        organize.FindControl<TabControl>("OrganizeSubTabs")!.SelectedIndex = 2;
        await Settle();
        Save(window, "organize-duplicates");

        // ライブラリ: カードをクリックすると選択され、右側に曲が並ぶ
        await vm.Library.EnsureLoadedAsync();
        await Show(window, tabs, "LibraryTab", null);
        var library = window.GetVisualDescendants().OfType<LibraryView>().Single();
        var cards = library.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("libraryCard")).ToList();
        Assert.Equal(3, cards.Count);
        Click(window, cards[0]);
        await Settle();
        Assert.True(vm.Library.HasSelection);
        Assert.Equal(3, vm.Library.AlbumTracks.Count);
        Assert.NotNull(vm.Library.Preview);
        Click(window, cards[1], RawInputModifiers.Control | RawInputModifiers.Meta);
        await Settle();
        Save(window, "library");

        // 右クリックメニューからライブラリの命令に届く
        var menu = cards[0].ContextMenu!;
        menu.Open(cards[0]);
        await Settle();
        var items = menu.GetLogicalDescendants().OfType<MenuItem>().ToList();
        Assert.Contains(items, i => i.Command == vm.Library.OpenCommand);
        Assert.Contains(items, i => i.Command == vm.Library.CopyPathCommand && i.CommandParameter == cards[0].DataContext);
        Save(window, "library-menu");
        menu.Close();

        var organizeTab = window.FindControl<TabItem>("OrganizeTab")!;
        Assert.True(organizeTab.Bounds.Width >= organizeTab.DesiredSize.Width, "件数バッジが見切れない");
        await Show(window, tabs, "PlayerTab", "player");
        await vm.TagManager.EnsureLoadedAsync();
        await Show(window, tabs, "TagManagerTab", "tags");
        await ShowInnerTabs(window, "tags");
        await vm.Health.EnsureLoadedAsync();
        await Show(window, tabs, "HealthTab", "health");
        await ShowInnerTabs(window, "health");
        await Show(window, tabs, "StatsTab", "stats");
        await Show(window, tabs, "SettingsTab", "settings");
        await Show(window, tabs, "HelpTab", "help");

        vm.IsDarkTheme = true;
        await Show(window, tabs, "LibraryTab", "library-dark");
        vm.IsDarkTheme = false;
        window.Close();

        // 「まだ選んでいない」などの null は正常なので、名前や型の間違いだけを数える
        var errors = HeadlessApp.BindingErrors.Where(e => !e.EndsWith("Value is null.", StringComparison.Ordinal)).Distinct().ToList();
        Assert.True(errors.Count == 0, string.Join("\n", errors));
    });

    [Fact]
    public Task Dialogs_WaitForAnswer() => HeadlessApp.Run(() =>
    {
        Dialogs.AutoAnswer = null;
        bool dialogShown = false;
        DispatcherTimer.RunOnce(() => dialogShown = true, TimeSpan.FromMilliseconds(50));
        int answer = UiThread.Wait(Task.Delay(200).ContinueWith(_ => 42));
        Assert.Equal(42, answer);
        Assert.True(dialogShown, "待っている間も画面が動く");
        return Task.CompletedTask;
    });

    private static async Task Show(Window window, TabControl tabs, string tab, string? image)
    {
        tabs.SelectedItem = window.FindControl<TabItem>(tab);
        await Settle();
        if (image != null) Save(window, image);
    }

    private static async Task ShowInnerTabs(Window window, string image)
    {
        var inner = window.GetVisualDescendants().OfType<TabControl>().First(t => t.Name != "MainTabs");
        for (int i = 1; i < inner.ItemCount; i++)
        {
            inner.SelectedIndex = i;
            await Settle();
            Save(window, $"{image}-{i}");
        }
    }

    private static void Click(Window window, Control target, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        var p = target.TranslatePoint(new Point(target.Bounds.Width / 2, target.Bounds.Height / 3), window)!.Value;
        window.MouseMove(p, modifiers);
        window.MouseDown(p, MouseButton.Left, modifiers);
        window.MouseUp(p, MouseButton.Left, modifiers);
    }

    private static async Task Settle()
    {
        for (int i = 0; i < 4; i++)
        {
            await Task.Delay(30);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }

    private static void Save(Window window, string name)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (Environment.GetEnvironmentVariable("MUSICEXPLORER_SCREENSHOTS") is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        frame.Save(Path.Combine(dir, name + ".png"), new PngBitmapEncoderOptions());
    }
}
