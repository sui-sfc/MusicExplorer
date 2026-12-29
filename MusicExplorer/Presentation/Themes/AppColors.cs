namespace MusicExplorer.Presentation.Themes;

/// <summary>MusicExplorer だけで使う配色（Windows 版と macOS 版で共有）。共通の配色は Explorer.Common の ThemeColor.Shared</summary>
internal static class AppColors
{
    /// <summary>タグの一覧表: 新しく取得・上書き・既存を維持・手で編集</summary>
    public static readonly ThemeColor[] All =
    [
        new("TagFetchedNewBgBrush",            "#DCFCE7", "#14332A"),
        new("TagFetchedNewFgBrush",            "#065F46", "#6EE7B7"),
        new("TagFetchedNewAccentBrush",        "#10B981", "#10B981"),
        new("TagFetchedOverwriteBgBrush",      "#FEF3C7", "#3B280D"),
        new("TagFetchedOverwriteFgBrush",      "#92400E", "#FCD34D"),
        new("TagFetchedOverwriteAccentBrush",  "#F59E0B", "#F59E0B"),
        new("TagFetchedKeptBgBrush",           "#E0F2FE", "#122D42"),
        new("TagFetchedKeptFgBrush",           "#075985", "#7DD3FC"),
        new("TagFetchedKeptAccentBrush",       "#0EA5E9", "#0EA5E9"),
        new("TagEditedBgBrush",                "#EDE9FE", "#2B1D4A"),
        new("TagEditedFgBrush",                "#5B21B6", "#C4B5FD"),
        new("TagEditedAccentBrush",            "#8B5CF6", "#8B5CF6"),
    ];
}
