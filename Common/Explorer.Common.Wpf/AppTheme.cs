using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Explorer.Common.Wpf;

/// <summary>ライト／ダークの切り替え。Windows の設定に合わせている間は、Windows 側の変更にも追従する</summary>
public static class AppTheme
{
    private const string AccentKey = "AccentBrush";

    /// <summary>標準部品が持つ、Windows の個人設定のアクセント色（文字にも使える濃さ）。なければ AccentBrush の既定色を使う</summary>
    private const string SystemAccentKey = "AccentTextFillColorPrimaryBrush";

    private static IReadOnlyList<ThemeColor> _colors = ThemeColor.Shared;
    private static Action<bool>? _applyControls;
    private static ThemeChoice _choice;
    private static bool? _applied;

    public static bool IsDark => _applied == true;

    /// <summary>配色が実際に切り替わったあと（UI スレッド）</summary>
    public static event Action? Changed;

    /// <summary>ウィンドウを作る前に 1 回呼ぶ</summary>
    /// <param name="applyControls">標準部品（WPF UI）の配色を切り替える処理。引数はダークかどうか</param>
    /// <param name="appColors">そのアプリだけで使う配色</param>
    public static void Initialize(ThemeChoice choice, Action<bool> applyControls, params ThemeColor[] appColors)
    {
        _applyControls = applyControls;
        _colors = [.. ThemeColor.Shared, .. appColors];
        Set(choice);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.General)
                Application.Current?.Dispatcher.BeginInvoke(Refresh);
        };
    }

    public static void Set(ThemeChoice choice)
    {
        _choice = choice;
        Refresh();
    }

    private static void Refresh()
    {
        bool dark = _choice == ThemeChoice.Dark || (_choice == ThemeChoice.System && IsSystemDark());
        if (_applied == dark || Application.Current?.Resources is not { } resources) return;
        _applied = dark;
        _applyControls?.Invoke(dark);
        foreach (var c in _colors)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(dark ? c.Dark : c.Light));
            brush.Freeze();
            resources[c.Key] = brush;
        }
        if (Application.Current.TryFindResource(SystemAccentKey) is SolidColorBrush accent) resources[AccentKey] = accent;
        Changed?.Invoke();
    }

    private static bool IsSystemDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>設定画面の選択肢</summary>
    public static IReadOnlyList<KeyValuePair<ThemeChoice, string>> Options { get; } =
    [
        new(ThemeChoice.System, "Windows の設定に合わせる"),
        new(ThemeChoice.Light, "ライト"),
        new(ThemeChoice.Dark, "ダーク"),
    ];
}
