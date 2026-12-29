using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace MusicExplorer.Mac;

/// <summary>文字の左にアイコンが付くボタン</summary>
public sealed class IconButton : Button
{
    public static readonly StyledProperty<Geometry?> IconProperty = AvaloniaProperty.Register<IconButton, Geometry?>(nameof(Icon));

    public Geometry? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }

    // 見た目（テーマ）は通常のボタンと同じ
    protected override Type StyleKeyOverride => typeof(Button);

    public IconButton() => ContentTemplate = new FuncDataTemplate<object?>((content, _) => new StackPanel
    {
        Orientation = Orientation.Horizontal,
        Spacing = 6,
        Children =
        {
            new PathIcon { Width = 14, Height = 14, [!PathIcon.DataProperty] = this[!IconProperty] },
            new TextBlock { Text = content?.ToString(), VerticalAlignment = VerticalAlignment.Center },
        },
    });

    // 件数の表示などで文字が伸びても親が並べ直さないことがあるので、見切れるときは並べ直しを頼む
    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (Bounds.Width > 0 && size.Width > Bounds.Width)
            Dispatcher.UIThread.Post(() => (Parent as Layoutable)?.InvalidateArrange());
        return size;
    }
}
