using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac.Views;

public partial class LibraryView : UserControl
{
    private const double DefaultPreviewWidth = 435;
    private const double ScrollBarWidth = 16;

    public LibraryView()
    {
        InitializeComponent();
        LibraryList.SizeChanged += (_, e) => Library?.SetAvailableWidth(e.NewSize.Width - ScrollBarWidth - 8);
        LibraryList.AddHandler(KeyDownEvent, OnLibraryKeyDown, RoutingStrategies.Tunnel);
        LibrarySplitter.DoubleTapped += (_, _) => PreviewWidth = DefaultPreviewWidth;
    }

    private LibraryViewModel? Library => DataContext as LibraryViewModel;

    private ColumnDefinition PreviewColumn => ((Grid)LibrarySplitter.Parent!).ColumnDefinitions[2];

    /// <summary>右側のプレビュー欄の幅（終了時に保存し、次の起動で復元する）</summary>
    public double PreviewWidth
    {
        get => PreviewColumn.ActualWidth;
        set
        {
            if (value >= PreviewColumn.MinWidth) PreviewColumn.Width = new GridLength(Math.Min(value, 1200));
        }
    }

    private void OnLibraryCardPressed(object? sender, PointerPressedEventArgs e)
    {
        if (Library is not { } library || sender is not Control { DataContext: LibraryItemViewModel item } card) return;
        var button = e.GetCurrentPoint(card).Properties;
        bool command = e.KeyModifiers.HasFlag(Hotkeys.Command);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        // macOS では Control + クリックも右クリック
        if (button.IsRightButtonPressed || (OperatingSystem.IsMacOS() && e.KeyModifiers.HasFlag(KeyModifiers.Control)))
        {
            library.HandleItemRightClick(item);
            return;
        }
        // カード内のチェックボックスや歌詞ボタンのクリックはそのまま通す
        if (!button.IsLeftButtonPressed || (e.Source as Control)?.FindAncestorOfType<Button>(includeSelf: true) != null) return;

        LibraryList.Focus();
        if (e.ClickCount == 2 && !command && !shift)
            Run(library.OpenCommand, item);
        else
            library.HandleItemClick(item, command, shift);
        e.Handled = true;
    }

    private void OnAlbumTrackPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(null).Properties.IsRightButtonPressed
            && Library is { } library && sender is Control { DataContext: AlbumTrackRowViewModel row })
            library.ActiveAlbumTrack = row;
    }

    private void OnAlbumTrackDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (Library is { } library && sender is Control { DataContext: AlbumTrackRowViewModel row })
            Run(library.PlayAlbumTrackCommand, row);
    }

    private void OnLibraryKeyDown(object? sender, KeyEventArgs e)
    {
        if (Library is not { } library) return;
        if (e.Key == Key.A && e.KeyModifiers == Hotkeys.Command)
        {
            library.SelectAllItems();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None && library.HasSelection)
        {
            library.ClearSelection();
            e.Handled = true;
            return;
        }

        bool extend = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var targetRow = e.Key switch
        {
            Key.Left  => library.MoveSelection(-1, extend),
            Key.Right => library.MoveSelection(1, extend),
            Key.Up    => library.MoveSelectionRow(-1, extend),
            Key.Down  => library.MoveSelectionRow(1, extend),
            _ => null,
        };
        if (targetRow != null)
        {
            LibraryList.ScrollIntoView(targetRow);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            e.Handled = Run(library.OpenCommand, null);
        }
    }

    private static bool Run(System.Windows.Input.ICommand command, object? parameter)
    {
        if (!command.CanExecute(parameter)) return false;
        command.Execute(parameter);
        return true;
    }
}
