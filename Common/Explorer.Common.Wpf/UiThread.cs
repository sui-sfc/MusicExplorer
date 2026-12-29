using System.Windows;
using System.Windows.Threading;

namespace Explorer.Common.Wpf;

public static class UiThread
{
    /// <summary>画面の操作を妨げないよう、手が空いたときに UI スレッドで実行する</summary>
    public static void PostBackground(Action action) =>
        Application.Current?.Dispatcher.InvokeAsync(action, DispatcherPriority.Background);
}
