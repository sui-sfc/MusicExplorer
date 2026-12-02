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
        _vm = viewModel;
        DataContext = viewModel;

        _deviceRefreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
        _deviceRefreshTimer.Tick += async (_, _) =>
        {
            _deviceRefreshTimer.Stop();
            await _vm.Player.RefreshDevicesAsync(notify: true);
        };

        RestoreWindowPlacement();
        viewModel.LogAppended += (_, _) => ScrollLogToEnd();
        viewModel.OpenPlayerTabRequested += (_, _) => MainTabs.SelectedItem = PlayerTab;
        viewModel.OpenTagManagerTabRequested += (_, _) => MainTabs.SelectedItem = TagManagerTab;

        LibraryList.SizeChanged += (_, e) => _vm.Library.SetAvailableWidth(e.NewSize.Width - SystemParameters.VerticalScrollBarWidth - 8);
        LibraryList.PreviewMouseDown += (_, _) => LibraryList.Focus();
        LibraryList.PreviewKeyDown += OnLibraryKeyDown;
        MainTabs.SelectionChanged += (_, e) =>
        {
            if (e.OriginalSource == MainTabs)
            {
                if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
                else if (MainTabs.SelectedItem == PlayerTab && !_vm.Player.HasStorages) _ = _vm.Player.RefreshDevicesAsync(notify: false);
                else if (MainTabs.SelectedItem == TagManagerTab) _ = _vm.TagManager.EnsureLoadedAsync();
                else if (MainTabs.SelectedItem == HealthTab) _ = _vm.Health.EnsureLoadedAsync();
            }
        };
        Loaded += (_, _) =>
        {
            if (MainTabs.SelectedItem == LibraryTab) _ = _vm.Library.EnsureLoadedAsync();
            else if (MainTabs.SelectedItem == TagManagerTab) _ = _vm.TagManager.EnsureLoadedAsync();
            else if (MainTabs.SelectedItem == HealthTab) _ = _vm.Health.EnsureLoadedAsync();
            _ = _vm.Player.RefreshDevicesAsync(notify: false);
        };

        AddHandler(PreviewDragOverEvent, new DragEventHandler(OnPreviewDragOver), handledEventsToo: true);
        AddHandler(PreviewDropEvent, new DragEventHandler(OnPreviewDrop), handledEventsToo: true);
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
                // USB オーディオプレイヤーの接続・切断をデバウンスして自動再検出
                _deviceRefreshTimer.Stop();
                _deviceRefreshTimer.Start();
            }
        }
        return IntPtr.Zero;
    }

    private void OnLibraryKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        IReadOnlyList<LibraryItemViewModel>? targetRow = e.Key switch
        {
            System.Windows.Input.Key.Left  => _vm.Library.MoveSelection(-1),
            System.Windows.Input.Key.Right => _vm.Library.MoveSelection(1),
            System.Windows.Input.Key.Up    => _vm.Library.MoveSelectionRow(-1),
            System.Windows.Input.Key.Down  => _vm.Library.MoveSelectionRow(1),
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
            return;
        }
        // Backspace: アルバムの曲一覧からアルバム一覧へ戻る
        if (e.Key == System.Windows.Input.Key.Back && _vm.Library.IsInsideAlbum)
        {
            _vm.Library.BackToAlbums();
            if (_vm.Library.SelectedRow is { } row) LibraryList.ScrollIntoView(row);
            e.Handled = true;
        }
    }

    private void ScrollLogToEnd()
    {
        if (!_vm.AutoScroll || LogListBox.Items.Count == 0) return;
        LogListBox.ScrollIntoView(LogListBox.Items[^1]);
    }

    private const double DefaultLibraryPreviewWidth = 360;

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
        if (_vm.IsRunning && !Services.Dialogs.Confirm("処理中です。中断して終了しますか？\n（ここまでの操作は次回起動後も元に戻せます）", "終了の確認", warning: true))
        {
            e.Cancel = true;
            return;
        }
        if (_vm.IsRunning && _vm.StopCommand.CanExecute(null)) _vm.StopCommand.Execute(null);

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
