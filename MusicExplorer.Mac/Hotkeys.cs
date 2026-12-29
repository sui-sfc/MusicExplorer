using Avalonia.Input;

namespace MusicExplorer.Mac;

internal static class Hotkeys
{
    /// <summary>ショートカットの修飾キー（macOS は Command、それ以外での動作確認時は Ctrl）</summary>
    public static readonly KeyModifiers Command = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
}
