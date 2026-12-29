using System.Security;

namespace Explorer.Common.Mac;

/// <summary>ログイン時に自動で起動する設定（~/Library/LaunchAgents に設定ファイルを置く）</summary>
/// <param name="identifier">アプリの識別子（例: com.github.sui-sfc.PhotoExplorer）</param>
/// <param name="argument">自動起動したときだけ渡す引数</param>
public sealed class LoginItem(string identifier, string argument)
{
    private string PlistPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", identifier + ".plist");

    public bool IsEnabled => File.Exists(PlistPath);

    /// <summary>有効・無効を切り替える。失敗したら例外</summary>
    public void Set(bool enabled)
    {
        if (!enabled)
        {
            File.Delete(PlistPath);
            return;
        }
        var bundle = FindBundle(AppContext.BaseDirectory)
            ?? throw new InvalidOperationException("アプリ（.app）の場所がわかりません。");
        Directory.CreateDirectory(Path.GetDirectoryName(PlistPath)!);
        File.WriteAllText(PlistPath, BuildPlist(bundle));
    }

    /// <summary>実行ファイルのフォルダから、それを含む .app を探す</summary>
    public static string? FindBundle(string directory)
    {
        for (var dir = new DirectoryInfo(directory); dir != null; dir = dir.Parent)
            if (dir.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase)) return dir.FullName;
        return null;
    }

    /// <summary>open 経由で起動する（二重に起動せず、Dock やメニューバーにもふつうのアプリとして出る）</summary>
    public string BuildPlist(string bundle) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key><string>{identifier}</string>
            <key>ProgramArguments</key>
            <array>
                <string>/usr/bin/open</string><string>-g</string><string>-a</string><string>{SecurityElement.Escape(bundle)}</string>
                <string>--args</string><string>{argument}</string>
            </array>
            <key>RunAtLoad</key><true/>
        </dict>
        </plist>
        """;
}
