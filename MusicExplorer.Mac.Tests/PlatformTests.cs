using MusicExplorer.Domain;
using MusicExplorer.Infrastructure;
using MusicExplorer.Mac.Tools;
using MusicExplorer.Mac.Services;
using SkiaSharp;

namespace MusicExplorer.Mac.Tests;

public sealed class PlatformTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("MusicExplorerMac").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void CoverArt_IsResizedToBaselineJpeg()
    {
        var optimized = new SkiaCoverArtOptimizer().OptimizeToBaselineJpeg(DemoLibrary.Cover(SKColors.Teal, 1600), maxDimensionPx: 800);
        Assert.NotNull(optimized);
        var size = AudioFormats.ReadImageDimensions(optimized)!.Value;
        Assert.Equal((800, 800, false), (size.Width, size.Height, size.IsProgressive));
    }

    [Fact]
    public void CoverArt_AlreadySmall_IsKeptAsIs() =>
        Assert.Null(new SkiaCoverArtOptimizer().OptimizeToBaselineJpeg(DemoLibrary.Cover(SKColors.Teal, 500), maxDimensionPx: 800));

    [Theory]
    [InlineData("<key>RemovableMedia</key><true/>", true)]
    [InlineData("<key>RemovableMedia</key><false/>", false)]
    [InlineData("<key>Internal</key><true/>", false)]
    [InlineData("<key>BusProtocol</key><string>USB</string><key>RemovableMedia</key><true/>", true)]
    [InlineData("<key>BusProtocol</key><string>Disk Image</string><key>RemovableMedia</key><true/>", false)]
    public void Diskutil_RemovableMedia(string entries, bool expected) =>
        Assert.Equal(expected, MacVolumes.IsRemovableMedia($"<plist version=\"1.0\"><dict>{entries}</dict></plist>"));

    /// <summary>macOS 標準のデコーダで読んだ結果が、WAV を直接読んだ結果と一致する（macOS でだけ確かめられる）</summary>
    [Theory]
    [InlineData("wav", null)]
    [InlineData("flac", "flac")]
    [InlineData("m4a", "alac")]
    public void CoreAudio_MeasuresSameLoudnessAsWav(string extension, string? codec)
    {
        if (!OperatingSystem.IsMacOS()) return;
        var wav = Path.Combine(_dir, "tone.wav");
        DemoLibrary.WriteWav(wav, 48000, 24, seconds: 2, amplitude: 0.25);
        var file = wav;
        if (codec != null)
        {
            file = Path.Combine(_dir, "音 tone." + extension);
            using var p = System.Diagnostics.Process.Start("/usr/bin/afconvert",
                ["-f", extension == "flac" ? "flac" : "m4af", "-d", codec, wav, file]);
            p.WaitForExit();
            Assert.Equal(0, p.ExitCode);
        }
        var expected = new ReplayGainAnalyzer(new WavPcmSampleDecoder()).AnalyzeTrack(wav)!;
        var actual = new ReplayGainAnalyzer(new CoreAudioSampleDecoder()).AnalyzeTrack(file);
        Assert.NotNull(actual);
        Assert.Equal(expected.LoudnessLufs, actual.LoudnessLufs, 0.05);
    }
}
