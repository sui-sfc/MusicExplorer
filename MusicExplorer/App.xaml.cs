using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;
using MusicExplorer.Presentation.ViewModels;
using MusicExplorer.Presentation.Views;

namespace MusicExplorer;

public partial class App : WpfApplication
{
    private ServiceProvider? _serviceProvider;

    /// <summary>スクリーンショット作成中の出力先（通常の起動では null）</summary>
    private static string? _screenshotDir;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            ReportFatal(args.ExceptionObject as Exception, "予期しないエラー");
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            WriteCrashLog(args.Exception);
            args.SetObserved();
        };

        // README 用のスクリーンショットを作る: MusicExplorer.exe --screenshots <出力フォルダ>
        int shotIndex = Array.IndexOf(e.Args, "--screenshots");
        string? screenshotDir = _screenshotDir = shotIndex >= 0 && shotIndex + 1 < e.Args.Length ? e.Args[shotIndex + 1] : null;
        if (screenshotDir != null)
            Environment.SetEnvironmentVariable(AppPaths.DataDirEnvironmentVariable,
                Path.Combine(Path.GetTempPath(), "MusicExplorerScreenshots", "data"));

        try
        {
            AppPaths.EnsureCreated();
            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();

            var prefs = _serviceProvider.GetRequiredService<UserPreferences>();
            ApplyTheme(prefs.DarkTheme);

            var window = _serviceProvider.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();

            if (screenshotDir != null)
                _ = Presentation.Tools.ScreenshotRunner.RunAsync(this, window,
                    _serviceProvider.GetRequiredService<MainViewModel>(), screenshotDir);
        }
        catch (Exception ex)
        {
            ReportFatal(ex, "起動に失敗しました");
            Shutdown(1);
        }
    }

    public static void ApplyTheme(bool dark)
    {
        Wpf.Ui.Appearance.ApplicationThemeManager.Apply(
            dark ? Wpf.Ui.Appearance.ApplicationTheme.Dark : Wpf.Ui.Appearance.ApplicationTheme.Light);

        if (Current?.Resources is not { } res) return;

        static System.Windows.Media.SolidColorBrush Brush(string hex)
        {
            var b = (System.Windows.Media.SolidColorBrush)new System.Windows.Media.BrushConverter().ConvertFromString(hex)!;
            b.Freeze();
            return b;
        }

        if (dark)
        {
            res["AccentBrush"]                 = Brush("#60A5FA");
            res["PanelBrush"]                  = Brush("#1E293B");
            res["BorderBrush"]                 = Brush("#334155");
            res["SubtleBorderBrush"]           = Brush("#334155");
            res["GridLineBrush"]               = Brush("#293548");
            res["BarTrackBrush"]               = Brush("#334155");
            res["MutedBrush"]                  = Brush("#94A3B8");
            res["HeadingBrush"]                = Brush("#F1F5F9");
            res["InfoBannerBgBrush"]           = Brush("#1E3A5F");
            res["InfoBannerBorderBrush"]       = Brush("#3B82F6");
            res["CardHoverBrush"]              = Brush("#263449");
            res["CardSelectedBgBrush"]         = Brush("#1E3A5F");
            res["TagFetchedNewBgBrush"]        = Brush("#14332A");
            res["TagFetchedNewFgBrush"]        = Brush("#6EE7B7");
            res["TagFetchedNewAccentBrush"]    = Brush("#10B981");
            res["TagFetchedOverwriteBgBrush"]  = Brush("#3B280D");
            res["TagFetchedOverwriteFgBrush"]  = Brush("#FCD34D");
            res["TagFetchedOverwriteAccentBrush"] = Brush("#F59E0B");
            res["TagFetchedKeptBgBrush"]       = Brush("#122D42");
            res["TagFetchedKeptFgBrush"]       = Brush("#7DD3FC");
            res["TagFetchedKeptAccentBrush"]   = Brush("#0EA5E9");
            res["TagEditedBgBrush"]            = Brush("#2B1D4A");
            res["TagEditedFgBrush"]            = Brush("#C4B5FD");
            res["TagEditedAccentBrush"]        = Brush("#8B5CF6");
        }
        else
        {
            res["AccentBrush"]                 = Brush("#2563EB");
            res["PanelBrush"]                  = Brush("#F8FAFC");
            res["BorderBrush"]                 = Brush("#CBD5E1");
            res["SubtleBorderBrush"]           = Brush("#E2E8F0");
            res["GridLineBrush"]               = Brush("#EEF2F7");
            res["BarTrackBrush"]               = Brush("#EEF2F7");
            res["MutedBrush"]                  = Brush("#64748B");
            res["HeadingBrush"]                = Brush("#1E293B");
            res["InfoBannerBgBrush"]           = Brush("#EFF6FF");
            res["InfoBannerBorderBrush"]       = Brush("#BFDBFE");
            res["CardHoverBrush"]              = Brush("#F1F5F9");
            res["CardSelectedBgBrush"]         = Brush("#EFF6FF");
            res["TagFetchedNewBgBrush"]        = Brush("#DCFCE7");
            res["TagFetchedNewFgBrush"]        = Brush("#065F46");
            res["TagFetchedNewAccentBrush"]    = Brush("#10B981");
            res["TagFetchedOverwriteBgBrush"]  = Brush("#FEF3C7");
            res["TagFetchedOverwriteFgBrush"]  = Brush("#92400E");
            res["TagFetchedOverwriteAccentBrush"] = Brush("#F59E0B");
            res["TagFetchedKeptBgBrush"]       = Brush("#E0F2FE");
            res["TagFetchedKeptFgBrush"]       = Brush("#075985");
            res["TagFetchedKeptAccentBrush"]   = Brush("#0EA5E9");
            res["TagEditedBgBrush"]            = Brush("#EDE9FE");
            res["TagEditedFgBrush"]            = Brush("#5B21B6");
            res["TagEditedAccentBrush"]        = Brush("#8B5CF6");
        }
    }

    private static void ConfigureServices(IServiceCollection services)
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
        services.AddSingleton<IDeviceProvider>(sp => new CompositeDeviceProvider(
            new Presentation.Services.MtpDeviceProvider(sp.GetRequiredService<IFileOperator>()),
            new RemovableDriveProvider(() => sp.GetRequiredService<UserPreferences>().CustomDeviceStorages, sp.GetRequiredService<IFileOperator>())));
        services.AddSingleton<ICoverArtOptimizer, Presentation.Services.WindowsCoverArtOptimizer>();
        services.AddSingleton<IAudioSampleDecoder>(_ => new CompositeAudioSampleDecoder(
            new Presentation.Services.WindowsAudioSampleDecoder(),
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

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        ReportFatal(e.Exception, "エラーが発生しました");
    }

    private static void ReportFatal(Exception? ex, string title)
    {
        var logPath = WriteCrashLog(ex);
        if (_screenshotDir != null)
        {
            // 無人実行（CI）ではダイアログを閉じる人がいないので、原因を書き出してすぐ終わる
            try
            {
                Directory.CreateDirectory(_screenshotDir);
                File.WriteAllText(Path.Combine(_screenshotDir, "screenshot-error.txt"), $"{title}\n{ex}");
            }
            catch { }
            Environment.Exit(1);
        }
        var message = $"{title}。\n\n{ex?.Message}\n\n詳細はログに記録しました:\n{logPath}";
        try
        {
            System.Windows.MessageBox.Show(message, "MusicExplorer", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        catch { }
    }

    private static string WriteCrashLog(Exception? ex)
    {
        try
        {
            AppPaths.EnsureCreated();
            var sb = new StringBuilder()
                .AppendLine($"==== {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({Presentation.ViewModels.MainViewModel.BuildVersionText(typeof(App).Assembly)}) ====")
                .AppendLine(ex?.ToString() ?? "(例外情報なし)");
            File.AppendAllText(AppPaths.CrashLog, sb.ToString());
        }
        catch { }
        return AppPaths.CrashLog;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        base.OnExit(e);
    }
}
