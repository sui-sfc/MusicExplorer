using Avalonia.Controls;
using Avalonia.Input;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac.Views;

public partial class PlayerView : UserControl
{
    private const double ScrollBarWidth = 16;

    public PlayerView()
    {
        InitializeComponent();
        PlayerAlbumList.SizeChanged += (_, e) => (DataContext as PlayerViewModel)?.SetAlbumAvailableWidth(e.NewSize.Width - ScrollBarWidth - 8);
    }

    private void OnPlayerAlbumTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is PlayerViewModel player && sender is Control { DataContext: PlayerAlbumItemViewModel album })
            player.SelectAlbumCommand.Execute(album);
    }
}
