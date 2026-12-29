using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;

namespace Explorer.Common.Mac;

/// <summary>ライト／ダークの切り替え。macOS の設定に合わせている間は、macOS 側の変更にも追従する</summary>
public static class AppTheme
{
    /// <summary>WPF 版では WPF UI の部品が持っている配色</summary>
    private static readonly ThemeColor[] ControlColors =
    [
        new("CardBackgroundFillColorDefaultBrush", "#FFFFFF", "#2B2B2B"),
        new("CardStrokeColorDefaultBrush",         "#E5E5EA", "#3A3A3A"),
        new("AccentFillColorDefaultBrush",         "#2563EB", "#60A5FA"),
        new("WindowBackgroundBrush",               "#F5F5F7", "#202020"),
    ];

    private static IReadOnlyList<ThemeColor> _colors = ThemeColor.Shared;
    private static bool? _applied;

    public static bool IsDark => _applied == true;

    /// <summary>配色が実際に切り替わったあと（UI スレッド）</summary>
    public static event Action? Changed;

    /// <summary>ウィンドウを作る前に 1 回呼ぶ</summary>
    /// <param name="appColors">そのアプリだけで使う配色</param>
    public static void Initialize(ThemeChoice choice, params ThemeColor[] appColors)
    {
        _colors = [.. ThemeColor.Shared, .. ControlColors, .. appColors];
        Set(choice);
        Refresh();
        if (Application.Current is { } app) app.ActualThemeVariantChanged += (_, _) => Refresh();
    }

    public static void Set(ThemeChoice choice)
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = choice switch
        {
            ThemeChoice.Light => ThemeVariant.Light,
            ThemeChoice.Dark  => ThemeVariant.Dark,
            _                 => ThemeVariant.Default,
        };
    }

    public static IBrush Brush(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true && value is IBrush brush ? brush : Brushes.Gray;

    private static void Refresh()
    {
        if (Application.Current is not { } app) return;
        bool dark = app.ActualThemeVariant == ThemeVariant.Dark;
        if (_applied == dark) return;
        _applied = dark;
        foreach (var c in _colors)
        {
            // ブラシは入れ替えずに色だけを変える。変換器（Brush）で渡したブラシは、入れ替えると前の配色のまま残る
            var color = Color.Parse(dark ? c.Dark : c.Light);
            if (app.Resources.TryGetValue(c.Key, out var value) && value is SolidColorBrush brush) brush.Color = color;
            else app.Resources[c.Key] = new SolidColorBrush(color);
        }
        Changed?.Invoke();
    }

    /// <summary>設定画面の選択肢</summary>
    public static IReadOnlyList<KeyValuePair<ThemeChoice, string>> Options { get; } =
    [
        new(ThemeChoice.System, "macOS の設定に合わせる"),
        new(ThemeChoice.Light, "ライト"),
        new(ThemeChoice.Dark, "ダーク"),
    ];
}
