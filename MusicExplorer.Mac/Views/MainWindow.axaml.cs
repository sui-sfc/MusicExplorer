using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MusicExplorer.Mac.Services;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;
    private readonly VolumeWatcher _volumes = new();
    private Rect _normalBounds;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        _vm = viewModel;
        DataContext = viewModel;
        RestoreWindowPlacement();

        viewModel.LogAppended += (_, _) => { if (_vm.AutoScroll) Organize.ScrollLogToEnd(); };
        viewModel.OpenLibraryTabRequested += (_, _) => MainTabs.SelectedItem = LibraryTab;
        viewModel.OpenOrganizeTabRequested += (_, _) => MainTabs.SelectedItem = OrganizeTab;
        viewModel.OpenPlayerTabRequested += (_, _) => MainTabs.SelectedItem = PlayerTab;
        viewModel.OpenTagManagerTabRequested += (_, _) => MainTabs.SelectedItem = TagManagerTab;
        viewModel.OpenSettingsTabRequested += (_, _) => MainTabs.SelectedItem = SettingsTab;
        viewModel.ThemeChanged += (_, dark) => App.ApplyTheme(dark);

        MainTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == MainTabs) LoadSelectedTab();
        };
        // 件数バッジが出て見出しの幅が変わっても並べ直されないことがあるので、見切れていたら並べ直す
        MainTabs.LayoutUpdated += (_, _) =>
        {
            if (MainTabs.Items.OfType<TabItem>().Any(t => t.DesiredSize.Width > t.Bounds.Width + 1))
                MainTabs.ItemsPanelRoot?.InvalidateArrange();
        };
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        PositionChanged += (_, _) => RememberBounds();
        SizeChanged += (_, _) => RememberBounds();

        // USB オーディオプレイヤー・SD カードの接続と取り外しで自動的に再検出・照合する
        _volumes.Changed += () => _ = _vm.Player.RefreshDevicesAsync(notify: true, autoScanIfConnected: true);
        Opened += (_, _) =>
        {
            LoadSelectedTab();
            _ = _vm.Player.RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
            _volumes.Start();
        };
    }

    private void LoadSelectedTab()
    {
        if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
        else if (MainTabs.SelectedItem == PlayerTab && !_vm.Player.HasStorages) _ = _vm.Player.RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
        else if (MainTabs.SelectedItem == TagManagerTab) _ = _vm.TagManager.EnsureLoadedAsync();
        else if (MainTabs.SelectedItem == HealthTab) _ = _vm.Health.EnsureLoadedAsync();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        var tab = MainTabs.SelectedItem;
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape && _vm.IsAnyTaskRunning)
        {
            _vm.StopAll();
            e.Handled = true;
            return;
        }

        ICommand? command = null;
        // macOS のキーボードでは F5 が使いにくいので、⌘R でも更新・実行できる
        if ((e.KeyModifiers == KeyModifiers.None && e.Key == Key.F5) || (e.KeyModifiers == Hotkeys.Command && e.Key == Key.R))
            command = tab == LibraryTab ? _vm.Library.ReloadCommand
                : tab == OrganizeTab ? _vm.StartCommand
                : tab == PlayerTab ? _vm.Player.ScanAndCompareCommand
                : tab == TagManagerTab ? _vm.TagManager.ReloadCommand
                : tab == HealthTab ? _vm.Health.ReloadCommand
                : null;
        else if (e.KeyModifiers == Hotkeys.Command && e.Key == Key.S)
            command = tab == LibraryTab ? _vm.Library.SaveTagsCommand : tab == OrganizeTab ? _vm.SaveLogCommand : null;
        else if (e.KeyModifiers == Hotkeys.Command && e.Key == Key.E)
            command = tab == LibraryTab ? _vm.Library.ExportCsvCommand : tab == OrganizeTab ? _vm.ExportCsvCommand : null;

        if (command is null || !command.CanExecute(null)) return;
        command.Execute(null);
        e.Handled = true;
    }

    private void RestoreWindowPlacement()
    {
        var p = _vm.Preferences;
        if (p.WindowWidth >= MinWidth) Width = p.WindowWidth;
        if (p.WindowHeight >= MinHeight) Height = p.WindowHeight;

        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (!double.IsNaN(p.WindowLeft) && !double.IsNaN(p.WindowTop))
        {
            var position = new PixelPoint((int)p.WindowLeft, (int)p.WindowTop);
            if (Screens.All.Any(s => s.WorkingArea.Contains(position + new PixelVector(50, 20))))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Position = position;
            }
        }

        if (p.WindowMaximized) WindowState = WindowState.Maximized;
        if (p.SelectedTab >= 0 && p.SelectedTab < MainTabs.ItemCount) MainTabs.SelectedIndex = p.SelectedTab;
        Library.PreviewWidth = p.LibraryPreviewWidth;
    }

    /// <summary>最大化・フルスクリーン中の大きさは覚えない（元の大きさを復元できるように）</summary>
    private void RememberBounds()
    {
        if (WindowState == WindowState.Normal) _normalBounds = new Rect(Position.X, Position.Y, Width, Height);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (!ConfirmClose())
        {
            e.Cancel = true;
            return;
        }

        _volumes.Dispose();
        var p = _vm.Preferences;
        if (_normalBounds.Width > 0)
        {
            p.WindowLeft = _normalBounds.X;
            p.WindowTop = _normalBounds.Y;
            p.WindowWidth = _normalBounds.Width;
            p.WindowHeight = _normalBounds.Height;
        }
        p.WindowMaximized = WindowState == WindowState.Maximized;
        p.SelectedTab = MainTabs.SelectedIndex;
        if (Library.PreviewWidth > 0) p.LibraryPreviewWidth = Library.PreviewWidth;
        _vm.SavePreferences();
        base.OnClosing(e);
    }

    private bool ConfirmClose()
    {
        if (_vm.IsAnyTaskRunning)
        {
            if (_vm.Preferences.ConfirmOnExitWhileRunning
                && !Dialogs.Confirm("処理（整理・プレイヤー転送・タグ書き込み・解析）を実行中です。\n中断して終了しますか？", "終了の確認", warning: true))
                return false;
            _vm.StopAll();
            return true;
        }
        return !_vm.Library.HasUnsavedTagEdits
            || !_vm.Preferences.ConfirmOnUnsavedTagDiscard
            || Dialogs.Confirm("ライブラリで編集中のタグが未保存です。\n変更を破棄して終了しますか？", "未保存のタグ変更", warning: true);
    }
}
