namespace MusicExplorer.Application;

public enum LogLevel { Debug, Info, Success, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message)
{
    public string LevelTag => Level switch
    {
        LogLevel.Debug   => "詳細",
        LogLevel.Success => "完了",
        LogLevel.Warning => "注意",
        LogLevel.Error   => "エラー",
        _ => "情報",
    };

    public static LogEntry Debug(string message) => new(DateTime.Now, LogLevel.Debug, message);
    public static LogEntry Info(string message)  => new(DateTime.Now, LogLevel.Info, message);
    public static LogEntry Ok(string message)    => new(DateTime.Now, LogLevel.Success, message);
    public static LogEntry Warn(string message)  => new(DateTime.Now, LogLevel.Warning, message);
    public static LogEntry Error(string message) => new(DateTime.Now, LogLevel.Error, message);

    public override string ToString() => $"[{Time:HH:mm:ss}] [{LevelTag}] {Message}";
}
