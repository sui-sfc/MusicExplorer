using System.Collections;
using System.Windows.Input;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace Explorer.Common.Mac;

// WPF 版と ViewModel を共有するため、WPF と同じ名前・同じ使い方の部品を用意する。
// 各アプリは GlobalUsings.cs で、WPF の型とここの型のどちらを使うかを切り替える。

/// <summary>WPF の CommandManager 相当。操作のたびにボタンの有効・無効を調べ直す</summary>
public static class CommandManager
{
    private static bool _pending;

    public static event EventHandler? RequerySuggested;

    static CommandManager()
    {
        InputElement.PointerReleasedEvent.AddClassHandler<TopLevel>((_, _) => InvalidateRequerySuggested(), RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.KeyUpEvent.AddClassHandler<TopLevel>((_, _) => InvalidateRequerySuggested(), RoutingStrategies.Tunnel, handledEventsToo: true);
        InputElement.LostFocusEvent.AddClassHandler<TopLevel>((_, _) => InvalidateRequerySuggested(), RoutingStrategies.Bubble, handledEventsToo: true);
    }

    /// <summary>続けて呼ばれても、手が空いたときに 1 回だけ調べ直す</summary>
    public static void InvalidateRequerySuggested()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(InvalidateRequerySuggested);
            return;
        }
        if (_pending) return;
        _pending = true;
        Dispatcher.UIThread.Post(() =>
        {
            _pending = false;
            RequerySuggested?.Invoke(null, EventArgs.Empty);
        }, DispatcherPriority.Background);
    }
}

public static class CollectionViewSource
{
    /// <summary>並べ替え・絞り込みのできるビューを作る（WPF と違い、呼ぶたびに新しいビューになる）</summary>
    public static DataGridCollectionView GetDefaultView(IEnumerable source) => new(source);
}

public static class Clipboard
{
    public static void SetText(string text) => _ = AppWindow.Main?.Clipboard?.SetTextAsync(text);
}

/// <summary>Windows のタスクバーの進捗。macOS では表示しない</summary>
public enum TaskbarItemProgressState { None, Indeterminate, Normal, Error, Paused }

public static class UiThread
{
    /// <summary>画面の操作を妨げないよう、手が空いたときに UI スレッドで実行する</summary>
    public static void PostBackground(Action action) => Dispatcher.UIThread.Post(action, DispatcherPriority.Background);

    /// <summary>
    /// 非同期の処理が終わるまで、画面を動かしたまま待つ（WPF の ShowDialog のように、続きを同期的に書けるようにする）。
    /// UI スレッドから呼ぶ
    /// </summary>
    public static T Wait<T>(Task<T> task)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.UIThread.PushFrame(frame);
        }
        return task.GetAwaiter().GetResult();
    }
}

public static class FocusedInput
{
    /// <summary>
    /// 入力中の値を確定する。フォーカスを外したときに反映される入力欄は、ショートカットキーで実行しただけでは
    /// 入力したばかりの値が使われないため、実行の前に呼ぶ。
    /// </summary>
    public static void Commit()
    {
        if (AppWindow.Main?.FocusManager?.GetFocusedElement() is TextBox box)
            Avalonia.Data.BindingOperations.GetBindingExpressionBase(box, TextBox.TextProperty)?.UpdateSource();
    }
}

public static class AppWindow
{
    public static Window? Main => (Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
}
