namespace Explorer.Common;

/// <summary>
/// 設定・データベースの保存先。既定は %LocalAppData%\アプリ名。
/// ・環境変数「アプリ名（大文字）_DATA_DIR」があればそこを使う
/// ・実行ファイルの隣に portable.txt があれば、隣の Data フォルダを使う（USB メモリなどで持ち歩く用）
/// </summary>
public sealed class AppDataPaths(string appName)
{
    private string? _dataDirectory;

    public string DataDirEnvironmentVariable { get; } = $"{appName.ToUpperInvariant()}_DATA_DIR";

    public string DataDirectory => _dataDirectory ??= ResolveDataDirectory();

    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.txt"));

    private string ResolveDataDirectory()
    {
        var fromEnv = Environment.GetEnvironmentVariable(DataDirEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(fromEnv)) return Path.GetFullPath(fromEnv);
        if (IsPortable) return Path.Combine(AppContext.BaseDirectory, "Data");
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            appName);
    }
}
