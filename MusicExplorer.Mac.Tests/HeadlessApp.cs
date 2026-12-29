using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Logging;
using MusicExplorer.Mac;

namespace MusicExplorer.Mac.Tests;

/// <summary>画面を出さずに本物の App を動かす。テストはどれも同じ UI スレッドで順番に実行する</summary>
public static class HeadlessApp
{
    public static readonly ConcurrentQueue<string> BindingErrors = new();

    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
        .AfterSetup(_ => Logger.Sink = new BindingErrorSink());

    public static Task Run(Func<Task> test) =>
        Session.Dispatch(async () =>
        {
            // テストごとに App が作り直されるので、配色も必ず入れ直す
            AppTheme.Initialize(ThemeChoice.Dark, Presentation.Themes.AppColors.All);
            AppTheme.Initialize(ThemeChoice.Light, Presentation.Themes.AppColors.All);
            await test();
            return true;
        }, CancellationToken.None);

    private sealed class BindingErrorSink : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => area == LogArea.Binding && level >= LogEventLevel.Warning;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Log(level, area, source, messageTemplate, []);

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] values)
        {
            if (IsEnabled(level, area)) BindingErrors.Enqueue($"{source}: {messageTemplate} | {string.Join(" | ", values)}");
        }
    }
}
