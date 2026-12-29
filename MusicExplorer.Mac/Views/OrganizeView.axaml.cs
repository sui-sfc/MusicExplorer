using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac.Views;

public partial class OrganizeView : UserControl
{
    public OrganizeView()
    {
        InitializeComponent();
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
        // 別のタブを見ている間は送れないので、ログが表示されたとき（大きさが変わったときも）に最後の行まで送る
        LogListBox.SizeChanged += (_, _) =>
        {
            if (DataContext is MainViewModel { AutoScroll: true }) ScrollLogToEnd();
        };
        // 詳細オプションを開いたときや小さな画面でも下の一覧がつぶれないように、設定の方をスクロールさせる
        SizeChanged += (_, e) => SettingsScroll.MaxHeight = Math.Max(160, e.NewSize.Height - 350);
    }

    private bool _scrollPending;

    /// <summary>追加した行が並べ終わってから送る。続けて呼ばれた分は 1 回にまとめる</summary>
    public void ScrollLogToEnd()
    {
        if (_scrollPending) return;
        _scrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _scrollPending = false;
            if (LogListBox.ItemCount > 0) LogListBox.ScrollIntoView(LogListBox.ItemCount - 1);
        }, DispatcherPriority.Background);
    }

    private void OnAssetsGridDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is MainViewModel vm && AssetsGrid.SelectedItem is { } item && vm.OpenFileCommand.CanExecute(item))
            vm.OpenFileCommand.Execute(item);
    }

    /// <summary>フォルダを受け取る入力欄（Tag に Input / Output / Trash が付いている）</summary>
    private static string? DropTarget(DragEventArgs e) =>
        (e.Source as Control)?.FindAncestorOfType<TextBox>(includeSelf: true)?.Tag as string;

    private static void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = DropTarget(e) != null && e.DataTransfer.Contains(DataFormat.File) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (DropTarget(e) is { } target && DataContext is MainViewModel vm
            && e.DataTransfer.TryGetFiles()?.FirstOrDefault()?.TryGetLocalPath() is { } path)
        {
            vm.SetDroppedFolder(target, path);
            e.Handled = true;
        }
    }
}
