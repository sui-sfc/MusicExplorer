namespace Explorer.Common;

/// <summary>配色 1 つ分。画面からは {DynamicResource キー} で使う</summary>
public readonly record struct ThemeColor(string Key, string Light, string Dark)
{
    /// <summary>両アプリ・両 OS 共通の配色。文字色は背景とのコントラスト比 4.5 以上を目安にする</summary>
    public static IReadOnlyList<ThemeColor> Shared { get; } =
    [
        new("AccentBrush",               "#2563EB", "#60A5FA"),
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
}
