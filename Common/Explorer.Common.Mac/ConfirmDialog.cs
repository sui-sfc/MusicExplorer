using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Markup.Xaml.MarkupExtensions;
using Avalonia.Media;

namespace Explorer.Common.Mac;

/// <summary>
/// 確認ダイアログ。ボタンは「はい／いいえ」ではなく、押すと何が起きるかを動詞で示す。
/// 注意が必要な操作（warning）では、Enter の誤操作で進まないように「キャンセル」を既定にする。
/// お知らせ・エラーには <paramref name="cancel"/> を null にして、ボタン 1 つで使う
/// </summary>
public sealed class ConfirmDialog : Window
{
    /// <summary>実行するボタンを押して閉じたか</summary>
    public bool Accepted { get; private set; }

    public ConfirmDialog(string message, string title, string action, bool warning, string? cancel = "キャンセル")
    {
        Title = title;
        Width = 480;
        MaxHeight = 640;
        SizeToContent = SizeToContent.Height;
        CanResize = false;
        CanMinimize = false;
        ShowInTaskbar = false;
        FontSize = 13;
        this[!BackgroundProperty] = new DynamicResourceExtension("DialogBgBrush");
        this[!ForegroundProperty] = new DynamicResourceExtension("HeadingBrush");

        var heading = new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap };
        var body = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, LineHeight = 20 };

        // macOS の並びに合わせて、実行するボタンを右端に置く
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 20, 0, 0) };
        bool cancelIsDefault = warning && cancel != null;
        var proceed = MakeButton(action, isDefault: !cancelIsDefault);
        proceed.IsCancel = cancel == null;
        proceed.Click += (_, _) => { Accepted = true; Close(); };
        Button? cancelButton = null;
        if (cancel != null)
        {
            cancelButton = MakeButton(cancel, cancelIsDefault);
            cancelButton.IsCancel = true;
            cancelButton.Click += (_, _) => Close();
            buttons.Children.Add(cancelButton);
        }
        buttons.Children.Add(proceed);

        var root = new DockPanel { Margin = new Thickness(24, 20, 24, 20) };
        DockPanel.SetDock(heading, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        root.Children.Add(heading);
        root.Children.Add(buttons);
        root.Children.Add(new ScrollViewer { Content = body, Margin = new Thickness(0, 12, 0, 0), VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        Content = root;

        Opened += (_, _) => (cancelIsDefault ? cancelButton! : proceed).Focus();
    }

    private static Button MakeButton(string text, bool isDefault)
    {
        var button = new Button { Content = text, IsDefault = isDefault, MinWidth = 110, Padding = new Thickness(16, 7), HorizontalContentAlignment = HorizontalAlignment.Center };
        if (isDefault) button.Classes.Add("accent");
        return button;
    }
}
