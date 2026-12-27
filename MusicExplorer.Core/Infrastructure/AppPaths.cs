namespace MusicExplorer.Infrastructure;

/// <summary>設定・データベースの保存先（決め方は <see cref="AppDataPaths"/> を参照）</summary>
public static class AppPaths
{
    private static readonly AppDataPaths Paths = new("MusicExplorer");

    public static string DataDirEnvironmentVariable => Paths.DataDirEnvironmentVariable;
    public static string DataDirectory   => Paths.DataDirectory;
    public static bool IsPortable        => AppDataPaths.IsPortable;
    public static string AssetDatabase   => Path.Combine(DataDirectory, "music_explorer.db");
    public static string HistoryDatabase => Path.Combine(DataDirectory, "stats_history.db");
    public static string CrashLog        => Path.Combine(DataDirectory, "crash.log");

    public static void EnsureCreated() => Directory.CreateDirectory(DataDirectory);
}
