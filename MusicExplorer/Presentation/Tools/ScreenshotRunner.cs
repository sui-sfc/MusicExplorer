using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ATL;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.Services;
using MusicExplorer.Presentation.ViewModels;
using MusicExplorer.Presentation.Views;
using Color = System.Windows.Media.Color;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace MusicExplorer.Presentation.Tools;

/// <summary>
/// README 用のスクリーンショットを作る（MusicExplorer.exe --screenshots &lt;出力フォルダ&gt;）。
/// デモ用のハイレゾ WAV / MP3、埋め込みジャケット、歌詞ファイル (.lrc)、CUE/LOG を生成して
/// 実際に DRY_RUN と COPY を実行し、各タブを PNG に保存する。
/// </summary>
internal static class ScreenshotRunner
{
    public static async Task RunAsync(WpfApplication app, MainWindow window, MainViewModel vm, string outputDir)
    {
        int exitCode = 0;
        try
        {
            Dialogs.AutoAnswer = true;
            Directory.CreateDirectory(outputDir);
            var root = Path.Combine(Path.GetPathRoot(Path.GetTempPath()) ?? Path.GetTempPath(), "MusicExplorerDemo");
            try { Directory.CreateDirectory(root); }
            catch { root = Path.Combine(Path.GetTempPath(), "MusicExplorerDemo"); }

            var inbox  = Path.Combine(root, "Inbox");
            var output = Path.Combine(root, "Music");
            var trash  = Path.Combine(root, "重複");
            foreach (var d in new[] { inbox, output, trash })
                if (Directory.Exists(d)) Directory.Delete(d, true);

            await Task.Run(() => CreateDemoLibrary(inbox));

            window.Width = 1440;
            window.Height = 1000;
            window.WindowState = WindowState.Normal;
            window.Left = 0;
            window.Top = 0;

            vm.InputDirectory = inbox;
            vm.OutputDirectory = output;
            vm.TrashDirectory = trash;
            vm.FolderTemplate = "{quality}/{albumartist}/{year} - {album} [{spec}]/{disc_folder}";
            vm.FileNameTemplate = "{track} - {title}";
            vm.ExportEmbeddedCoverArt = true;
            vm.ExportEmbeddedLyrics = true;
            vm.IncludeLyricsSidecars = true;
            vm.IncludeAlbumCompanions = true;
            vm.MaxParallelism = 4;
            vm.AutoScroll = false;

            vm.OperationMode = OperationMode.DryRun;
            await vm.StartAsync();
            vm.OperationMode = OperationMode.Copy;
            await vm.StartAsync();

            var tabs = (TabControl)window.FindName("MainTabs");
            var subTabs = window.FindName("OrganizeSubTabs") as TabControl;

            async Task CaptureTab(string tabName, string? subTabName, string fileName, Func<Task>? afterSelect = null)
            {
                if (window.FindName(tabName) is TabItem ti) tabs.SelectedItem = ti;
                if (subTabName != null && subTabs != null && window.FindName(subTabName) is TabItem sti)
                    subTabs.SelectedItem = sti;
                await Settle(window, 600);
                if (afterSelect != null) await afterSelect();
                Save(window, Path.Combine(outputDir, fileName + ".png"));
            }

            await CaptureTab("OrganizeTab", "LogSubTab", "01-log", async () =>
            {
                if (window.FindName("LogListBox") is ListBox log && log.Items.Count > 0)
                {
                    log.ScrollIntoView(log.Items[0]);
                    await Settle(window, 300);
                }
            });
            await CaptureTab("OrganizeTab", "FilesSubTab", "02-files");
            await CaptureTab("LibraryTab", null, "07-library", async () =>
            {
                await vm.Library.EnsureLoadedAsync();
                await Settle(window, 400);
                vm.Library.Selected = vm.Library.Rows.FirstOrDefault()?.FirstOrDefault();
                await Settle(window, 2500);
            });
            await CaptureTab("PlayerTab", null, "08-player");
            await CaptureTab("StatsTab", null, "03-statistics");
            await CaptureTab("OrganizeTab", "DuplicatesSubTab", "04-duplicates", () => Settle(window, 1500));

            await CaptureTab("OrganizeTab", "LogSubTab", "06-options", async () =>
            {
                if (window.FindName("OptionsExpander") is Expander exp) exp.IsExpanded = true;
                await Settle(window, 600);
            });
            await CaptureTab("SettingsTab", null, "05-settings");

            // ダークテーマ（実行中に切り替えても色が残らないことの確認も兼ねる）
            AppTheme.Set(ThemeChoice.Dark);
            await CaptureTab("LibraryTab", null, "09-library-dark", () => Settle(window, 1500));
            await CaptureTab("OrganizeTab", "LogSubTab", "10-log-dark");
            await CaptureTab("TagManagerTab", null, "11-tags-dark");

            // 絞り込みを開いた状態と、確認ダイアログ
            ((TabControl)window.FindName("MainTabs")).SelectedItem = window.FindName("LibraryTab");
            if (window.FindName("FilterToggle") is System.Windows.Controls.Primitives.ToggleButton filter) filter.IsChecked = true;
            await Settle(window, 600);
            Save(window, Path.Combine(outputDir, "12-filter-dark.png"));
            var dialog = new ConfirmDialog("曲を保存先へ移動します。元の場所からはなくなります。\n\n実行後でも「元に戻す」で取り消せます。", "移動しますか？", "移動する", warning: true) { Owner = window };
            dialog.Show();
            await Settle(dialog, 600);
            Save(dialog, Path.Combine(outputDir, "13-confirm-dark.png"));
            dialog.Close();
        }
        catch (Exception ex)
        {
            exitCode = 1;
            try { File.WriteAllText(Path.Combine(outputDir, "screenshot-error.txt"), ex.ToString()); } catch { }
        }
        finally
        {
            app.Shutdown(exitCode);
        }
    }

    private static void CreateDemoLibrary(string inbox)
    {
        var albums = new[]
        {
            (Artist: "Miles Davis", Album: "Kind of Blue", Year: 1959, Genre: "Jazz", Label: "Columbia", SampleRate: 96000, BitDepth: 24, ColorHex: "#1E3A8A",
                Tracks: new[] { "So What", "Freddie Freeloader", "Blue in Green" }),
            (Artist: "Bill Evans", Album: "Waltz for Debby", Year: 1961, Genre: "Jazz", Label: "Riverside", SampleRate: 192000, BitDepth: 24, ColorHex: "#065F46",
                Tracks: new[] { "My Foolish Heart", "Waltz for Debby", "Detour Ahead" }),
            (Artist: "Ryuichi Sakamoto", Album: "1996", Year: 1996, Genre: "Classical", Label: "Milan", SampleRate: 44100, BitDepth: 16, ColorHex: "#7C2D12",
                Tracks: new[] { "A Day a Gorilla Gives a Banana", "Rain", "Merry Christmas Mr. Lawrence" }),
        };

        for (int aIdx = 0; aIdx < albums.Length; aIdx++)
        {
            var alb = albums[aIdx];
            var dir = Path.Combine(inbox, $"Album_{aIdx + 1}");
            Directory.CreateDirectory(dir);
            var coverBytes = CreateCoverJpeg(alb.Artist, alb.Album, alb.ColorHex);

            if (aIdx == 0)
            {
                File.WriteAllBytes(Path.Combine(dir, "cover.jpg"), coverBytes);
                File.WriteAllText(Path.Combine(dir, "rip.log"), "Exact Audio Copy V1.6\nAll tracks accurately ripped\n");
            }

            for (int t = 0; t < alb.Tracks.Length; t++)
            {
                var path = Path.Combine(dir, $"{t + 1:D2}_{alb.Tracks[t].Replace(' ', '_')}.wav");
                WriteSilentWav(path, alb.SampleRate, alb.BitDepth, channels: 2, durationMs: 250);

                var tr = new Track(path)
                {
                    Title = alb.Tracks[t],
                    Artist = alb.Artist,
                    AlbumArtist = alb.Artist,
                    Album = alb.Album,
                    Year = alb.Year,
                    Genre = alb.Genre,
                    Publisher = alb.Label,
                    TrackNumber = t + 1,
                    TrackTotal = alb.Tracks.Length,
                    DiscNumber = 1,
                    DiscTotal = 1,
                    Popularity = t == 0 ? 1.0f : 0.8f,
                };
                tr.EmbeddedPictures.Add(PictureInfo.fromBinaryData(coverBytes, PictureInfo.PIC_TYPE.Front));
                tr.Save();

                if (t == 0)
                {
                    File.WriteAllText(Path.ChangeExtension(path, ".lrc"),
                        $"[00:00.00] {alb.Tracks[t]}\n[00:05.00] {alb.Artist} - {alb.Album}\n",
                        Encoding.UTF8);
                }
            }
        }

        // 重複デモ用コピー
        var dupDir = Path.Combine(inbox, "Backup_Copy");
        Directory.CreateDirectory(dupDir);
        var src = Path.Combine(inbox, "Album_1", "01_So_What.wav");
        File.Copy(src, Path.Combine(dupDir, "01_So_What (1).wav"));
    }

    private static void WriteSilentWav(string path, int sampleRate, int bitDepth, int channels, int durationMs)
    {
        int bytesPerSample = bitDepth / 8;
        int numSamples = sampleRate * durationMs / 1000;
        int dataSize = numSamples * channels * bytesPerSample;
        using var fs = File.Create(path);
        using var bw = new BinaryWriter(fs);
        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(36 + dataSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));
        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)channels);
        bw.Write(sampleRate);
        bw.Write(sampleRate * channels * bytesPerSample);
        bw.Write((short)(channels * bytesPerSample));
        bw.Write((short)bitDepth);
        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        bw.Write(new byte[dataSize]);
    }

    private static byte[] CreateCoverJpeg(string artist, string album, string hexColor)
    {
        var visual = new DrawingVisual();
        var color = (Color)System.Windows.Media.ColorConverter.ConvertFromString(hexColor)!;
        using (var dc = visual.RenderOpen())
        {
            var bg = new LinearGradientBrush(color, Color.FromRgb(15, 23, 42), 45);
            dc.DrawRectangle(bg, null, new Rect(0, 0, 400, 400));
            var ftArtist = new FormattedText(artist, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 28, System.Windows.Media.Brushes.White, 1.0);
            var ftAlbum = new FormattedText(album, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 22, System.Windows.Media.Brushes.LightGray, 1.0);
            dc.DrawText(ftArtist, new Point(28, 280));
            dc.DrawText(ftAlbum, new Point(28, 325));
        }
        var rtb = new RenderTargetBitmap(400, 400, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    private static async Task Settle(Window window, int ms)
    {
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(ms);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
    }

    private static void Save(Window window, string filePath)
    {
        var size = new Size(window.ActualWidth, window.ActualHeight);
        var rtb = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        // ウィンドウの背景（Mica）は画像に写らないので、テーマに合う色を先に塗る
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
            dc.DrawRectangle(AppTheme.IsDark ? new SolidColorBrush(Color.FromRgb(0x20, 0x20, 0x20)) : Brushes.White, null, new Rect(size));
        rtb.Render(background);
        rtb.Render(window);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        enc.Save(fs);
    }
}
