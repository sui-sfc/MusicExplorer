using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Explorer.Common.Wpf;

/// <summary>配色 1 つ分。画面からは {DynamicResource キー} で使う</summary>
public readonly record struct ThemeColor(string Key, string Light, string Dark);

/// <summary>ライト／ダークの切り替え。Windows の設定に合わせている間は、Windows 側の変更にも追従する</summary>
public static class AppTheme
{
    /// <summary>両アプリ共通の配色。文字色は背景とのコントラスト比 4.5 以上を目安にする</summary>
    private static readonly ThemeColor[] SharedColors =
    [
        new("AccentBrush",               "#2563EB", "#60A5FA"),
        new("PanelBrush",                "#F8FAFC", "#1E293B"),
        new("BorderBrush",               "#CBD5E1", "#475569"),
        new("SubtleBorderBrush",         "#E2E8F0", "#334155"),
        new("GridLineBrush",             "#EEF2F7", "#293548"),
        new("BarTrackBrush",             "#EEF2F7", "#334155"),
        new("MutedBrush",                "#5B6B82", "#94A3B8"),
        new("HeadingBrush",              "#1E293B", "#F1F5F9"),
        new("CardHoverBrush",            "#F1F5F9", "#263449"),
        new("CardSelectedBgBrush",       "#EFF6FF", "#1E3A5F"),
        new("SuccessTextBrush",          "#15803D", "#4ADE80"),
        new("WarningTextBrush",          "#B45309", "#FBBF24"),
        new("DangerTextBrush",           "#DC2626", "#F87171"),
        new("InfoTextBrush",             "#0369A1", "#38BDF8"),
        new("DuplicateTextBrush",        "#C2410C", "#FB923C"),
        new("InfoBannerBgBrush",         "#EFF6FF", "#1E3A5F"),
        new("InfoBannerBorderBrush",     "#BFDBFE", "#3B82F6"),
        new("SuccessBannerBgBrush",      "#ECFDF5", "#14332A"),
        new("SuccessBannerBorderBrush",  "#10B981", "#10B981"),
        new("WarningBannerBgBrush",      "#FFFBEB", "#3B280D"),
        new("WarningBannerBorderBrush",  "#FCD34D", "#B45309"),
    ];

    private static ThemeColor[] _colors = SharedColors;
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
        _colors = [.. SharedColors, .. appColors];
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
