using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace Explorer.Common.Wpf;

/// <summary>
/// 確認ダイアログ。ボタンは「はい／いいえ」ではなく、押すと何が起きるかを動詞で示す。
/// 注意が必要な操作（warning）では、Enter の誤操作で進まないように「キャンセル」を既定にする
/// </summary>
public sealed class ConfirmDialog : Window
{
    private const int DwmwaUseImmersiveDarkMode = 20;

    public ConfirmDialog(string message, string title, string action, bool warning)
    {
        Title = title;
        Width = 480;
        MaxHeight = 640;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        UseLayoutRounding = true;
        FontFamily = new FontFamily("Yu Gothic UI, Meiryo UI, Segoe UI");
        FontSize = 13;
        SetResourceReference(BackgroundProperty, "DialogBgBrush");
        SetResourceReference(ForegroundProperty, "HeadingBrush");

        var heading = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
        var body = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };
        foreach (var text in new[] { heading, body }) text.SetResourceReference(TextBlock.ForegroundProperty, "HeadingBrush");

        var proceed = new Button { Content = action, IsDefault = !warning, MinWidth = 110, Padding = new Thickness(16, 7, 16, 7) };
        proceed.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = "キャンセル", IsCancel = true, IsDefault = warning, MinWidth = 110, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(16, 7, 16, 7) };

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        buttons.Children.Add(proceed);
        buttons.Children.Add(cancel);

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(heading);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = body, Margin = new Thickness(0, 12, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        Loaded += (_, _) => Keyboard.Focus(warning ? cancel : proceed);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        int dark = AppTheme.IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
}
