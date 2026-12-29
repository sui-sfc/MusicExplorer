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
        // 別のタブを見ている間は送れないので、ログが表示されたときに最後の行まで送る
        LogListBox.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (DataContext is MainViewModel { AutoScroll: true }) ScrollLogToEnd();
        }, DispatcherPriority.Background);
        // 詳細オプションを開いても下の一覧がつぶれないように、画面の高さに合わせてスクロールさせる
        SizeChanged += (_, e) => OptionsScroll.MaxHeight = Math.Max(140, e.NewSize.Height - 640);
    }

    public void ScrollLogToEnd()
    {
        if (LogListBox.ItemCount > 0) LogListBox.ScrollIntoView(LogListBox.ItemCount - 1);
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
