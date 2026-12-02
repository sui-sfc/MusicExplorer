using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public class MetadataTimeoutTests
{
    [Fact]
    public async Task ExtractAsync_HungFile_TimesOutAndOtherFilesStillComplete()
    {
        using var release = new ManualResetEventSlim(false);
        var paths = Enumerable.Range(0, 60).Select(i => $"/music/{i:D2}.flac").ToList();
        const string hung = "/music/03.flac";

        var extractor = new AtlMetadataExtractor(path =>
        {
            if (path == hung) release.Wait(TimeSpan.FromSeconds(30)); // 壊れたファイルでライブラリが戻ってこない状況
            return new MetadataExtractionResult(new MusicExplorer.Domain.ValueObjects.AudioMetadata { Title = path }, null);
        }, TimeSpan.FromMilliseconds(300));

        int lastProgress = 0;
        var progress = new SynchronousProgress(n => lastProgress = Math.Max(lastProgress, n));
        var task = extractor.ExtractAsync(paths, maxDegreeOfParallelism: 4, progress);
        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10)));
        release.Set();

        Assert.Same(task, finished); // 全体が止まらずに終わる
        var results = await task;
        Assert.Equal(60, results.Count);
        Assert.Equal(60, lastProgress);
        Assert.Null(results[hung].Data);
        Assert.Contains("読み取りが終わらない", results[hung].Error);
        Assert.All(paths.Where(p => p != hung), p => Assert.NotNull(results[p].Data));
    }

    [Fact]
    public async Task ExtractAsync_ExtractorThrows_ReturnsError()
    {
        var extractor = new AtlMetadataExtractor(_ => throw new InvalidDataException("broken"), TimeSpan.FromSeconds(5));
        var results = await extractor.ExtractAsync(["/music/a.flac"]);
        Assert.Equal("broken", results["/music/a.flac"].Error);
    }

    private sealed class SynchronousProgress(Action<int> report) : IProgress<int>
    {
        private readonly object _gate = new();
        public void Report(int value) { lock (_gate) report(value); }
    }
}
