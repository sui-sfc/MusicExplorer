using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Presentation.Views;

public partial class MainWindow : Wpf.Ui.Controls.FluentWindow
{
    private const int WmDeviceChange = 0x0219;
    private const int DbtDeviceArrival = 0x8000;
    private const int DbtDeviceRemoveComplete = 0x8004;
    private const int DbtDevNodesChanged = 0x0007;

    private readonly MainViewModel _vm;
    private readonly DispatcherTimer _deviceRefreshTimer;
    private HwndSource? _hwndSource;

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        // 詳細オプションを開いても、下の進捗と一覧が隠れない高さにする（入りきらない分はスクロール）
        SizeChanged += (_, e) => OptionsScroll.MaxHeight = Math.Max(220, e.NewSize.Height - 540);
        _vm = viewModel;
        DataContext = viewModel;

        _deviceRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _deviceRefreshTimer.Tick += async (_, _) =>
        {
            _deviceRefreshTimer.Stop();
            await _vm.Player.RefreshDevicesAsync(notify: true, autoScanIfConnected: true);
        };

        RestoreWindowPlacement();
        viewModel.LogAppended += (_, _) => ScrollLogToEnd();
        viewModel.OpenLibraryTabRequested += (_, _) => MainTabs.SelectedItem = LibraryTab;
        viewModel.OpenOrganizeTabRequested += (_, _) => MainTabs.SelectedItem = OrganizeTab;
        viewModel.OpenPlayerTabRequested += (_, _) => MainTabs.SelectedItem = PlayerTab;
        viewModel.OpenTagManagerTabRequested += (_, _) => MainTabs.SelectedItem = TagManagerTab;

        LibraryList.SizeChanged += (_, e) => _vm.Library.SetAvailableWidth(e.NewSize.Width - SystemParameters.VerticalScrollBarWidth - 8);
        LibraryList.PreviewMouseDown += (_, _) => LibraryList.Focus();
        LibraryList.PreviewKeyDown += OnLibraryKeyDown;
        PlayerAlbumList.SizeChanged += (_, e) => _vm.Player.SetAlbumAvailableWidth(e.NewSize.Width - SystemParameters.VerticalScrollBarWidth - 8);
        PreviewKeyDown += OnWindowPreviewKeyDown;
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == MainTabs)
            {
                if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
                else if (MainTabs.SelectedItem == PlayerTab && !_vm.Player.HasStorages) _ = _vm.Player.RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
                else if (MainTabs.SelectedItem == TagManagerTab) _ = _vm.TagManager.EnsureLoadedAsync();
                else if (MainTabs.SelectedItem == HealthTab) _ = _vm.Health.EnsureLoadedAsync();
            }
        };
        Loaded += (_, _) =>
        {
            if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
            else if (MainTabs.SelectedItem == TagManagerTab) _ = _vm.TagManager.EnsureLoadedAsync();
            else if (MainTabs.SelectedItem == HealthTab) _ = _vm.Health.EnsureLoadedAsync();
            _ = _vm.Player.RefreshDevicesAsync(notify: false, autoScanIfConnected: true);
        };

        AddHandler(PreviewDragOverEvent, new DragEventHandler(OnPreviewDragOver), handledEventsToo: true);
        AddHandler(PreviewDropEvent, new DragEventHandler(OnPreviewDrop), handledEventsToo: true);
    }

    private static bool IsInsideButton(DependencyObject? source, DependencyObject? stopAt)
    {
        var cur = source;
        while (cur != null && !ReferenceEquals(cur, stopAt))
        {
            if (cur is System.Windows.Controls.Primitives.ButtonBase) return true;
            cur = System.Windows.Media.VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
        }
        return false;
    }

    private void OnLibraryCardLeftButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: LibraryItemViewModel item } fe) return;
        // カード内のチェックボックスや直接歌詞DLボタンのクリックはそのまま通す
        if (IsInsideButton(e.OriginalSource as DependencyObject, fe)) return;

        LibraryList.Focus();
        var mods = System.Windows.Input.Keyboard.Modifiers;
        bool ctrl = mods.HasFlag(System.Windows.Input.ModifierKeys.Control);
        bool shift = mods.HasFlag(System.Windows.Input.ModifierKeys.Shift);

        if (e.ClickCount == 2 && !ctrl && !shift)
        {
            if (_vm.Library.OpenCommand.CanExecute(item))
                _vm.Library.OpenCommand.Execute(item);
            e.Handled = true;
            return;
        }

        _vm.Library.HandleItemClick(item, ctrl, shift);
        e.Handled = true;
    }

    private void OnLibraryCardRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LibraryItemViewModel item })
            _vm.Library.HandleItemRightClick(item);
        // ContextMenu がそのまま開くよう e.Handled は立てない
    }

    private void OnAlbumTrackRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AlbumTrackRowViewModel row })
            _vm.Library.ActiveAlbumTrack = row;
        // ContextMenu がそのまま開くよう e.Handled は立てない
    }

    private void OnWindowPreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var mods = System.Windows.Input.Keyboard.Modifiers;

        if (e.Key == System.Windows.Input.Key.Escape && mods == System.Windows.Input.ModifierKeys.None && _vm.IsAnyTaskRunning)
        {
            _vm.StopAll();
            e.Handled = true;
            return;
        }

        // 入力欄で実行したときも、入力したばかりの値を使う
        if (e.Key is System.Windows.Input.Key.F5 or System.Windows.Input.Key.S or System.Windows.Input.Key.E
            && (e.Key == System.Windows.Input.Key.F5 || mods == System.Windows.Input.ModifierKeys.Control))
            FocusedInput.Commit();

        if (e.Key == System.Windows.Input.Key.F5 && mods == System.Windows.Input.ModifierKeys.None)
        {
            System.Windows.Input.ICommand? cmd = MainTabs.SelectedItem switch
            {
                var t when ReferenceEquals(t, LibraryTab)    => _vm.Library.ReloadCommand,
                var t when ReferenceEquals(t, OrganizeTab)   => _vm.StartCommand,
                var t when ReferenceEquals(t, PlayerTab)     => _vm.Player.ScanAndCompareCommand,
                var t when ReferenceEquals(t, TagManagerTab) => _vm.TagManager.ReloadCommand,
                var t when ReferenceEquals(t, HealthTab)     => _vm.Health.ReloadCommand,
                _ => null,
            };
            if (cmd != null && cmd.CanExecute(null))
            {
                cmd.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (mods == System.Windows.Input.ModifierKeys.Control && e.Key == System.Windows.Input.Key.S)
        {
            System.Windows.Input.ICommand? cmd = MainTabs.SelectedItem switch
            {
                var t when ReferenceEquals(t, LibraryTab)  => _vm.Library.SaveTagsCommand,
                var t when ReferenceEquals(t, OrganizeTab) => _vm.SaveLogCommand,
                _ => null,
            };
            if (cmd != null && cmd.CanExecute(null))
            {
                cmd.Execute(null);
                e.Handled = true;
            }
            return;
        }

        if (mods == System.Windows.Input.ModifierKeys.Control && e.Key == System.Windows.Input.Key.E)
        {
            System.Windows.Input.ICommand? cmd = MainTabs.SelectedItem switch
            {
                var t when ReferenceEquals(t, LibraryTab)  => _vm.Library.ExportCsvCommand,
                var t when ReferenceEquals(t, OrganizeTab) => _vm.ExportCsvCommand,
                _ => null,
            };
            if (cmd != null && cmd.CanExecute(null))
            {
                cmd.Execute(null);
                e.Handled = true;
            }
        }
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwndSource = HwndSource.FromHwnd(new WindowInteropHelper(this).Handle);
        _hwndSource?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmDeviceChange)
        {
            int evt = wParam.ToInt32();
            if (evt is DbtDeviceArrival or DbtDeviceRemoveComplete or DbtDevNodesChanged)
            {
                // USB オーディオプレイヤーの接続・切断をデバウンスして自動再検出＆照合
                _deviceRefreshTimer.Stop();
                _deviceRefreshTimer.Start();
            }
        }
        return IntPtr.Zero;
    }

    private void OnLibraryKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        var mods = System.Windows.Input.Keyboard.Modifiers;
        if (mods == System.Windows.Input.ModifierKeys.Control && e.Key == System.Windows.Input.Key.A)
        {
            _vm.Library.SelectAllItems();
            e.Handled = true;
            return;
        }
        if (mods == System.Windows.Input.ModifierKeys.None && e.Key == System.Windows.Input.Key.Escape && !_vm.IsAnyTaskRunning && _vm.Library.HasSelection)
        {
            _vm.Library.ClearSelection();
            e.Handled = true;
            return;
        }

        bool extend = mods.HasFlag(System.Windows.Input.ModifierKeys.Shift);
        IReadOnlyList<LibraryItemViewModel>? targetRow = e.Key switch
        {
            System.Windows.Input.Key.Left  => _vm.Library.MoveSelection(-1, extend),
            System.Windows.Input.Key.Right => _vm.Library.MoveSelection(1, extend),
            System.Windows.Input.Key.Up    => _vm.Library.MoveSelectionRow(-1, extend),
            System.Windows.Input.Key.Down  => _vm.Library.MoveSelectionRow(1, extend),
            _ => null,
        };
        if (targetRow != null)
        {
            LibraryList.ScrollIntoView(targetRow);
            e.Handled = true;
            return;
        }
        if (e.Key == System.Windows.Input.Key.Enter && _vm.Library.OpenCommand.CanExecute(null))
        {
            _vm.Library.OpenCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void ScrollLogToEnd()
    {
        if (!_vm.AutoScroll || LogListBox.Items.Count == 0) return;
        LogListBox.ScrollIntoView(LogListBox.Items[^1]);
    }

    private const double DefaultLibraryPreviewWidth = 435;

    private static string? DropTarget(DragEventArgs e) =>
        (e.OriginalSource as DependencyObject) is { } src && FindTaggedTextBox(src) is { Tag: string tag } ? tag : null;

    private static TextBox? FindTaggedTextBox(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is TextBox { Tag: string } tb) return tb;
            d = System.Windows.Media.VisualTreeHelper.GetParent(d) ?? LogicalTreeHelper.GetParent(d);
        }
        return null;
    }

    private void OnPreviewDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop) && DropTarget(e) != null)
        {
            e.Effects = DragDropEffects.Link;
            e.Handled = true;
        }
    }

    private void OnPreviewDrop(object sender, DragEventArgs e)
    {
        if (DropTarget(e) is not { } target) return;
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            _vm.SetDroppedFolder(target, paths[0]);
            e.Handled = true;
        }
    }

    private void RestoreWindowPlacement()
    {
        var p = _vm.Preferences;
        if (p.WindowWidth >= MinWidth) Width = p.WindowWidth;
        if (p.WindowHeight >= MinHeight) Height = p.WindowHeight;

        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!double.IsNaN(p.WindowLeft) && !double.IsNaN(p.WindowTop)
            && screen.Contains(new Point(p.WindowLeft + 50, p.WindowTop + 20)))
        {
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = p.WindowLeft;
            Top = p.WindowTop;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        if (p.WindowMaximized) WindowState = WindowState.Maximized;
        if (p.SelectedTab >= 0 && p.SelectedTab < MainTabs.Items.Count) MainTabs.SelectedIndex = p.SelectedTab;
        if (p.LibraryPreviewWidth >= LibraryPreviewColumn.MinWidth)
            LibraryPreviewColumn.Width = new GridLength(Math.Min(p.LibraryPreviewWidth, 1200));
        LibrarySplitter.MouseDoubleClick += (_, _) => LibraryPreviewColumn.Width = new GridLength(DefaultLibraryPreviewWidth);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // 画面の読み込み（InitializeComponent）に失敗したウィンドウが終了時に閉じられる場合は、何もせずに閉じる
        if (_vm is null)
        {
            base.OnClosing(e);
            return;
        }
        if (_vm.IsAnyTaskRunning)
        {
            if (_vm.Preferences.ConfirmOnExitWhileRunning
                && !Dialogs.Confirm("処理（整理・プレイヤー転送・タグ書き込み・解析）を実行中です。\n中断して終了しますか？", "終了の確認", warning: true, action: "中断して終了"))
            {
                e.Cancel = true;
                return;
            }
            _vm.StopAll();
        }
        else if (_vm.Library.HasUnsavedTagEdits)
        {
            if (_vm.Preferences.ConfirmOnUnsavedTagDiscard
                && !Dialogs.Confirm("ライブラリで編集中のタグが未保存です。\n変更を破棄して終了しますか？", "未保存のタグ変更", warning: true, action: "破棄して終了"))
            {
                e.Cancel = true;
                return;
            }
        }

        _deviceRefreshTimer.Stop();
        _hwndSource?.RemoveHook(WndProc);

        var p = _vm.Preferences;
        var bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        p.WindowLeft = bounds.Left;
        p.WindowTop = bounds.Top;
        p.WindowWidth = bounds.Width;
        p.WindowHeight = bounds.Height;
        p.WindowMaximized = WindowState == WindowState.Maximized;
        p.SelectedTab = MainTabs.SelectedIndex;
        if (LibraryPreviewColumn.ActualWidth > 0) p.LibraryPreviewWidth = LibraryPreviewColumn.ActualWidth;
        _vm.SavePreferences();
        base.OnClosing(e);
    }
}
