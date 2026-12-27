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
        new(AccentKey,                   "#2563EB", "#60A5FA"),
        new("PanelBrush",                "#F7F7F8", "#2B2B2B"),
        new("BorderBrush",               "#D2D2D7", "#4A4A4A"),
        new("SubtleBorderBrush",         "#E5E5EA", "#3A3A3A"),
        new("GridLineBrush",             "#EEEEF0", "#333333"),
        new("BarTrackBrush",             "#EEEEF0", "#3A3A3A"),
        new("ImageBackdropBrush",        "#F0F0F2", "#181818"),
        new("DialogBgBrush",             "#FFFFFF", "#2B2B2B"),
        new("MutedBrush",                "#63636A", "#A8A8AE"),
        new("HeadingBrush",              "#1D1D1F", "#F5F5F7"),
        new("CardHoverBrush",            "#F3F3F5", "#2E2E2E"),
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
        new("DangerBannerBgBrush",       "#FEF2F2", "#3F1D1D"),
    ];

    private const string AccentKey = "AccentBrush";

    /// <summary>標準部品が持つ、Windows の個人設定のアクセント色（文字にも使える濃さ）。なければ AccentBrush の既定色を使う</summary>
    private const string SystemAccentKey = "AccentTextFillColorPrimaryBrush";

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
