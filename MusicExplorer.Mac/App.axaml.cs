using System.Text;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;
using MusicExplorer.Mac.Services;
using MusicExplorer.Mac.Tools;
using MusicExplorer.Mac.Views;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac;

public partial class App : Avalonia.Application
{
    private ServiceProvider? _services;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            AppDomain.CurrentDomain.UnhandledException += (_, e) => WriteCrashLog(e.ExceptionObject as Exception);
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                WriteCrashLog(e.Exception);
                e.SetObserved();
            };
            Dispatcher.UIThread.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                ReportError(e.Exception, "エラーが発生しました");
            };

            var screenshotDir = ScreenshotRunner.Prepare(desktop.Args ?? []);
            try
            {
                AppPaths.EnsureCreated();
                var services = new ServiceCollection();
                ConfigureServices(services);
                _services = services.BuildServiceProvider();
                AppTheme.Initialize(_services.GetRequiredService<UserPreferences>().DarkTheme ? ThemeChoice.Dark : ThemeChoice.Light,
                    Presentation.Themes.AppColors.All);
                var window = _services.GetRequiredService<MainWindow>();
                desktop.MainWindow = window;
                if (screenshotDir != null)
                    window.Opened += (_, _) => _ = ScreenshotRunner.RunAsync(desktop, window,
                        _services.GetRequiredService<MainViewModel>(), screenshotDir);
                desktop.Exit += (_, _) => _services.Dispose();
            }
            catch (Exception ex)
            {
                // 画面を作れなかったときは、原因を見せてから終了する
                Dispatcher.UIThread.Post(() =>
                {
                    ReportError(ex, "起動に失敗しました");
                    desktop.Shutdown(1);
                });
            }
        }
        base.OnFrameworkInitializationCompleted();
    }

    public static void ApplyTheme(bool dark) => AppTheme.Set(dark ? ThemeChoice.Dark : ThemeChoice.Light);

    private void OnOpenSettings(object? sender, EventArgs e) =>
        _services?.GetRequiredService<MainViewModel>().OpenSettingsTabCommand.Execute(null);

    internal static void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton(_ => UserPreferences.Load());
        services.AddSingleton(_ => new MappingConfigProvider(MappingConfig.DefaultPath));
        services.AddSingleton<INormalizer>(sp => new Normalizer(sp.GetRequiredService<MappingConfigProvider>()));
        services.AddSingleton<IPathResolver, PathResolver>();
        services.AddSingleton<IDuplicateDetector<TrackAsset>, DuplicateDetector>();
        services.AddSingleton<IFileScanner, FileScanner>();
        services.AddSingleton<IMetadataExtractor, AtlMetadataExtractor>();
        services.AddSingleton<IFileOperator, FileOperator>();
        services.AddSingleton<IAssetRepository>(_ => new SqliteAssetRepository(AppPaths.AssetDatabase));
        services.AddSingleton(_ => new StatsHistoryRepository(AppPaths.HistoryDatabase));
        services.AddSingleton<IRunHistory>(sp => sp.GetRequiredService<StatsHistoryRepository>());
        services.AddSingleton(_ => new OperationJournal(AppPaths.HistoryDatabase));
        services.AddSingleton<UndoService>();
        services.AddSingleton(sp => new CustomLyricsService(sp.GetRequiredService<OperationJournal>()));
        services.AddSingleton<LibraryService>();
        services.AddSingleton<IOrganizeUseCase, OrganizeUseCase>();
        // macOS は MTP に標準対応していないので、ドライブとして見えるプレイヤー・SD カード・登録フォルダだけを扱う
        services.AddSingleton<IDeviceProvider>(sp => new RemovableDriveProvider(
            () => sp.GetRequiredService<UserPreferences>().CustomDeviceStorages, sp.GetRequiredService<IFileOperator>()));
        services.AddSingleton<ICoverArtOptimizer, SkiaCoverArtOptimizer>();
        services.AddSingleton<IAudioSampleDecoder>(_ => new CompositeAudioSampleDecoder(
            new CoreAudioSampleDecoder(),
            new WavPcmSampleDecoder()));
        services.AddSingleton<ReplayGainAnalyzer>();
        services.AddSingleton<PlayerSyncService>();
        services.AddSingleton<ITagWriter, AtlTagWriter>();
        services.AddSingleton(_ => new TagHistoryRepository(AppPaths.HistoryDatabase));
        services.AddSingleton<MusicBrainzClient>();
        services.AddSingleton<VocaDbClient>();
        services.AddSingleton<LrclibClient>();
        services.AddSingleton<TagCleanupService>();
        services.AddSingleton<LibraryHealthService>();
        services.AddSingleton<MetadataEnrichmentService>();

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private static void ReportError(Exception ex, string title)
    {
        var logPath = WriteCrashLog(ex);
        Dialogs.Error($"{title}。\n\n{ex.Message}\n\n詳細はログに記録しました:\n{logPath}");
    }

    private static string WriteCrashLog(Exception? ex)
    {
        try
        {
            AppPaths.EnsureCreated();
            var sb = new StringBuilder()
                .AppendLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({MainViewModel.BuildVersionText(typeof(App).Assembly)}) ====")
                .AppendLine(ex?.ToString() ?? "(例外情報なし)");
            File.AppendAllText(AppPaths.CrashLog, sb.ToString());
        }
        catch { }
        return AppPaths.CrashLog;
    }
}
