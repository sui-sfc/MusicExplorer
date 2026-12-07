using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ATL;
using ATL.AudioData;
using MusicExplorer.Domain;
using MusicExplorer.Domain.ValueObjects;

namespace MusicExplorer.Infrastructure;

public sealed record MetadataExtractionResult(AudioMetadata? Data, string? Error);

public sealed record ExtractedCoverArt(byte[] Data, string Extension, string? MimeType);

public sealed record ExtractedLyrics(string Text, bool IsSynced);

public interface IMetadataExtractor
{
    Task<Dictionary<string, MetadataExtractionResult>> ExtractAsync(
        IReadOnlyList<string> filePaths,
        int maxDegreeOfParallelism = 4,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default);

    ExtractedCoverArt? TryExtractCoverArt(string audioPath);

    ExtractedLyrics? TryExtractLyrics(string audioPath);
}

/// <summary>
/// ATL.NET (z440.atl.core / MIT) を使った純 C# メタデータ読み取り実装。
/// 外部ツール不要で FLAC / DSF / DFF / WAV / AIFF / ALAC / WavPack / APE / MP3 / AAC / Ogg / Opus / WMA に対応。
/// </summary>
public sealed class AtlMetadataExtractor : IMetadataExtractor
{
    /// <summary>1 ファイルの読み取りにかけてよい時間。壊れたファイルなどでライブラリが戻ってこないときに全体が止まらないようにする</summary>
    public static readonly TimeSpan DefaultFileTimeout = TimeSpan.FromSeconds(5);

    private readonly Func<string, MetadataExtractionResult> _extractOne;
    private readonly TimeSpan _fileTimeout;

    public AtlMetadataExtractor() : this(ExtractOne, DefaultFileTimeout) { }

    internal AtlMetadataExtractor(Func<string, MetadataExtractionResult> extractOne, TimeSpan fileTimeout)
    {
        _extractOne = extractOne;
        _fileTimeout = fileTimeout;
    }

    public async Task<Dictionary<string, MetadataExtractionResult>> ExtractAsync(
        IReadOnlyList<string> filePaths,
        int maxDegreeOfParallelism = 4,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new ConcurrentDictionary<string, MetadataExtractionResult>(PathUtil.Comparer);
        if (filePaths.Count == 0) return new Dictionary<string, MetadataExtractionResult>(PathUtil.Comparer);

        int done = 0;
        int workers = Math.Clamp(maxDegreeOfParallelism, 1, Math.Min(16, filePaths.Count));
        var timedOut = new ConcurrentBag<string>();

        async Task ProcessQueueAsync(IReadOnlyList<string> queue, bool collectTimeouts, bool reportProgress)
        {
            if (queue.Count == 0) return;
            int nextIndex = -1;
            int workerCount = Math.Min(workers, queue.Count);
            var tasks = new Task[workerCount];
            for (int w = 0; w < workerCount; w++)
            {
                tasks[w] = Task.Run(async () =>
                {
                    var worker = new DedicatedWorker(_extractOne);
                    try
                    {
                        while (!cancellationToken.IsCancellationRequested)
                        {
                            int idx = Interlocked.Increment(ref nextIndex);
                            if (idx >= queue.Count) break;
                            var path = queue[idx];

                            var (r, expired) = await ExtractWithWorkerAsync(worker, path, cancellationToken).ConfigureAwait(false);
                            if (expired)
                            {
                                worker.Abandon();
                                worker = new DedicatedWorker(_extractOne);
                                if (collectTimeouts) timedOut.Add(path);
                                else results[path] = r;
                            }
                            else
                            {
                                results[path] = r;
                            }
                            if (reportProgress)
                                progress?.Report(Interlocked.Increment(ref done));
                        }
                    }
                    finally
                    {
                        worker.Dispose();
                    }
                }, CancellationToken.None);
            }
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        try
        {
            await ProcessQueueAsync(filePaths, collectTimeouts: true, reportProgress: true).ConfigureAwait(false);

            // 時間切れになったものを、ほかの読み取りが終わって空いた状態でもう一度だけ試す
            if (!timedOut.IsEmpty && !cancellationToken.IsCancellationRequested)
                await ProcessQueueAsync(timedOut.ToList(), collectTimeouts: false, reportProgress: false).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 中断されても、それまでに読めた分は返す（呼び出し側でキャッシュに保存し、次回は続きから読める）
        }

        return new Dictionary<string, MetadataExtractionResult>(results, PathUtil.Comparer);
    }

    /// <summary>
    /// 時間内に終わらなければあきらめてエラーとして次へ進む。
    /// 止まった読み取りは中断できないため裏で走り続けるが、結果は使わない。
    /// </summary>
    private async Task<(MetadataExtractionResult Result, bool Expired)> ExtractWithWorkerAsync(
        DedicatedWorker worker, string path, CancellationToken cancellationToken)
    {
        var task = worker.Submit(path);
        try
        {
            var result = await task.WaitAsync(_fileTimeout, cancellationToken).ConfigureAwait(false);
            return (result, false);
        }
        catch (TimeoutException)
        {
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return (new MetadataExtractionResult(null,
                $"{_fileTimeout.TotalSeconds:0} 秒たっても読み取りが終わらないため飛ばしました（ファイルが壊れているか、読み込みが非常に遅い可能性があります）"), true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }
        catch (Exception ex)
        {
            return (new MetadataExtractionResult(null, ex.Message), false);
        }
    }

    /// <summary>
    /// メタデータ読み取り専用の再利用バックグラウンドスレッド。
    /// 正常時は 1 スレッドで何万ファイルも処理し、壊れたファイルでハングしたときだけ切り離す。
    /// </summary>
    private sealed class DedicatedWorker : IDisposable
    {
        private readonly Func<string, MetadataExtractionResult> _extractOne;
        private readonly AutoResetEvent _workReady = new(false);
        private string? _path;
        private TaskCompletionSource<MetadataExtractionResult>? _tcs;
        private volatile bool _disposed;
        private volatile bool _abandoned;

        public DedicatedWorker(Func<string, MetadataExtractionResult> extractOne)
        {
            _extractOne = extractOne;
            var thread = new Thread(RunLoop) { IsBackground = true, Name = "MusicExplorer.MetadataWorker" };
            thread.Start();
        }

        public Task<MetadataExtractionResult> Submit(string path)
        {
            var tcs = new TaskCompletionSource<MetadataExtractionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _path = path;
            _tcs = tcs;
            _workReady.Set();
            return tcs.Task;
        }

        public void Abandon()
        {
            _abandoned = true;
            _disposed = true;
        }

        private void RunLoop()
        {
            while (!_disposed)
            {
                _workReady.WaitOne();
                if (_disposed) break;
                var path = _path!;
                var tcs = _tcs!;
                try
                {
                    tcs.TrySetResult(_extractOne(path));
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            }
            if (!_abandoned)
            {
                try { _workReady.Dispose(); } catch { }
            }
        }

        public void Dispose()
        {
            if (_abandoned || _disposed) return;
            _disposed = true;
            try { _workReady.Set(); } catch { }
        }
    }

    public static MetadataExtractionResult ExtractOne(string path)
    {
        // 書き込み中のファイルを読みかけの状態で読まないよう、そのファイルだけ順番を待つ
        using var fileLock = FileAccessGate.Shared.Lock(path);
        try
        {
            var track = new Track(path);
            var ext = Path.GetExtension(path);
            var formatName = track.AudioFormat?.ShortName;
            var fullFormatName = track.AudioFormat?.Name;

            bool? isLossless = DetermineLossless(track, ext, formatName, fullFormatName);
            string formatLabel = ResolveFormatLabel(ext, formatName, fullFormatName, isLossless);

            int? bitDepth = track.BitDepth > 0 ? track.BitDepth : null;
            if (AudioFormats.IsDsdExtension(ext) && bitDepth == null) bitDepth = 1;

            int? sampleRate = track.SampleRate > 0 ? (int)Math.Round(track.SampleRate) : null;
            int? bitrate = track.Bitrate > 0 ? track.Bitrate : null;
            int? channels = track.ChannelsArrangement?.NbChannels is > 0 ? track.ChannelsArrangement.NbChannels : null;
            double durationSec = track.DurationMs > 0 ? track.DurationMs / 1000.0 : track.Duration;

            var additional = track.AdditionalFields;
            bool isCompilation = IsCompilationTag(additional);
            string? rgTrack = FindAdditional(additional, "REPLAYGAIN_TRACK_GAIN", "replaygain_track_gain");
            string? rgAlbum = FindAdditional(additional, "REPLAYGAIN_ALBUM_GAIN", "replaygain_album_gain");
            string? dr = FindAdditional(additional, "DR", "DYNAMIC RANGE", "ALBUM DYNAMIC RANGE", "DYNAMIC_RANGE");
            bool hasCue = !string.IsNullOrWhiteSpace(FindAdditional(additional, "CUESHEET", "cuesheet"));

            string? label = Clean(track.Publisher)
                ?? Clean(FindAdditional(additional, "LABEL", "ORGANIZATION", "PUBLISHER", "TPUB"));
            string? catalog = Clean(track.CatalogNumber)
                ?? Clean(FindAdditional(additional, "CATALOGNUMBER", "CATALOG", "CATALOG #", "CATALOGNO"));
            string? grouping = Clean(track.Group)
                ?? Clean(FindAdditional(additional, "GROUPING", "CONTENTGROUP", "TIT1", "SERIES", "WORK"));
            string? arranger = Clean(FindAdditional(additional, "ARRANGER", "ARRANGED BY", "ARRANGEDBY", "TPE4", "TIPL:arranger"))
                ?? ExtractInvolvedPerson(additional, "arranger");
            string? lyricist = Clean(track.Lyricist)
                ?? Clean(FindAdditional(additional, "LYRICIST", "TEXT", "WRITER", "LYRICS BY", "LYRICSBY"));

            int? rating = ConvertPopularityToStars(track.Popularity);
            if (rating == null)
            {
                var rawRating = FindAdditional(additional, "RATING", "FMPS_RATING");
                rating = ParseRatingTag(rawRating);
            }

            var pics = track.EmbeddedPictures;
            bool hasArt = pics != null && pics.Count > 0 && pics.Any(p => p.PictureData is { Length: > 0 });
            string? artMime = hasArt ? PickBestPicture(pics!)?.MimeType : null;

            bool hasLyrics = false;
            bool hasSynced = false;
            if (track.Lyrics != null)
            {
                foreach (var l in track.Lyrics)
                {
                    if (l.SynchronizedLyrics is { Count: > 0 })
                    {
                        hasLyrics = true;
                        hasSynced = true;
                        break;
                    }
                    if (!string.IsNullOrWhiteSpace(l.UnsynchronizedLyrics))
                        hasLyrics = true;
                }
            }
            if (!hasLyrics)
            {
                var rawLyrics = FindAdditional(additional, "LYRICS", "UNSYNCEDLYRICS", "UNSYNCED LYRICS", "SYNCEDLYRICS");
                if (!string.IsNullOrWhiteSpace(rawLyrics))
                {
                    hasLyrics = true;
                    hasSynced = LooksLikeLrc(rawLyrics);
                }
            }

            var meta = new AudioMetadata
            {
                Title               = Clean(track.Title),
                Artist              = Clean(track.Artist),
                AlbumArtist         = Clean(track.AlbumArtist),
                Album               = Clean(track.Album),
                TrackNumber         = track.TrackNumber is > 0 ? track.TrackNumber : null,
                TrackTotal          = track.TrackTotal is > 0 ? track.TrackTotal : null,
                DiscNumber          = track.DiscNumber is > 0 ? track.DiscNumber : null,
                DiscTotal           = track.DiscTotal is > 0 ? track.DiscTotal : null,
                Year                = track.Year is > 0 ? track.Year : (track.Date?.Year is > 0 ? track.Date.Value.Year : null),
                OriginalYear        = track.OriginalReleaseYear is > 0 ? track.OriginalReleaseYear : (track.OriginalReleaseDate?.Year is > 0 ? track.OriginalReleaseDate.Value.Year : null),
                Genre               = Clean(track.Genre),
                Composer            = Clean(track.Composer),
                Arranger            = arranger,
                Lyricist            = lyricist,
                Conductor           = Clean(track.Conductor),
                Label               = label,
                CatalogNumber       = catalog,
                Grouping            = grouping,
                Isrc                = Clean(track.ISRC),
                Comment             = Clean(track.Comment),
                Rating              = rating,
                Bpm                 = track.BPM is > 0 ? (int)Math.Round(track.BPM.Value) : null,
                IsCompilation       = isCompilation,
                FormatLabel         = formatLabel,
                CodecName           = Clean(fullFormatName) ?? Clean(formatName),
                SampleRate          = sampleRate,
                BitDepth            = bitDepth,
                Bitrate             = bitrate,
                Channels            = channels,
                DurationSeconds     = durationSec,
                IsLossless          = isLossless,
                IsVbr               = track.IsVBR,
                ReplayGainTrackGain = Clean(rgTrack),
                ReplayGainAlbumGain = Clean(rgAlbum),
                DynamicRange        = Clean(dr),
                HasEmbeddedArt      = hasArt,
                EmbeddedArtCount    = pics?.Count(p => p.PictureData is { Length: > 0 }) ?? 0,
                EmbeddedArtMime     = Clean(artMime),
                HasEmbeddedLyrics   = hasLyrics,
                HasSyncedLyrics     = hasSynced,
                HasEmbeddedCueSheet = hasCue,
            };

            return new MetadataExtractionResult(meta.IsEmpty ? null : meta, null);
        }
        catch (Exception ex)
        {
            return new MetadataExtractionResult(null, ex.Message);
        }
    }

    public ExtractedCoverArt? TryExtractCoverArt(string audioPath)
    {
        try
        {
            var track = new Track(audioPath);
            if (track.EmbeddedPictures == null || track.EmbeddedPictures.Count == 0) return null;
            var pic = PickBestPicture(track.EmbeddedPictures);
            if (pic?.PictureData is not { Length: > 0 }) return null;
            var ext = AudioFormats.DetectImageExtension(pic.PictureData, pic.MimeType);
            return new ExtractedCoverArt(pic.PictureData, ext, pic.MimeType);
        }
        catch
        {
            return null;
        }
    }

    public ExtractedLyrics? TryExtractLyrics(string audioPath)
    {
        try
        {
            var track = new Track(audioPath);
            if (track.Lyrics is { Count: > 0 })
            {
                // 同期歌詞があれば LRC 形式で優先出力
                var synced = track.Lyrics.FirstOrDefault(l => l.SynchronizedLyrics is { Count: > 0 });
                if (synced != null)
                {
                    var sb = new StringBuilder();
                    foreach (var phrase in synced.SynchronizedLyrics.OrderBy(p => p.TimestampStart))
                    {
                        var ts = TimeSpan.FromMilliseconds(Math.Max(0, phrase.TimestampStart));
                        int mins = (int)ts.TotalMinutes;
                        int secs = ts.Seconds;
                        int cs = ts.Milliseconds / 10;
                        sb.Append('[').Append(mins.ToString("D2", CultureInfo.InvariantCulture))
                          .Append(':').Append(secs.ToString("D2", CultureInfo.InvariantCulture))
                          .Append('.').Append(cs.ToString("D2", CultureInfo.InvariantCulture))
                          .Append(']').AppendLine(phrase.Text ?? string.Empty);
                    }
                    var lrc = sb.ToString().TrimEnd();
                    if (!string.IsNullOrWhiteSpace(lrc))
                        return new ExtractedLyrics(lrc + Environment.NewLine, IsSynced: true);
                }

                // 非同期歌詞（既に LRC タイムタグを含んでいる場合も判定）
                var unsynced = track.Lyrics.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.UnsynchronizedLyrics));
                if (unsynced != null)
                {
                    var text = unsynced.UnsynchronizedLyrics.Trim();
                    return new ExtractedLyrics(text + Environment.NewLine, LooksLikeLrc(text));
                }
            }

            // AdditionalFields の LYRICS / UNSYNCEDLYRICS フォールバック
            var raw = FindAdditional(track.AdditionalFields, "SYNCEDLYRICS", "LYRICS", "UNSYNCEDLYRICS", "UNSYNCED LYRICS");
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var text = raw.Trim();
                return new ExtractedLyrics(text + Environment.NewLine, LooksLikeLrc(text));
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static PictureInfo? PickBestPicture(IList<PictureInfo> pictures) =>
        pictures.FirstOrDefault(p => p.PictureData is { Length: > 0 } && p.PicType == PictureInfo.PIC_TYPE.Front)
        ?? pictures.FirstOrDefault(p => p.PictureData is { Length: > 0 } && p.PicType == PictureInfo.PIC_TYPE.Generic)
        ?? pictures.FirstOrDefault(p => p.PictureData is { Length: > 0 });

    private static bool? DetermineLossless(Track track, string ext, string? shortName, string? fullName)
    {
        if (AudioFormats.IsDsdExtension(ext) || AudioFormats.IsAlwaysLosslessExtension(ext))
            return true;
        if (AudioFormats.IsAlwaysLossyExtension(ext))
            return false;
        if (track.CodecFamily == AudioDataIOFactory.CF_LOSSLESS)
            return true;
        if (track.CodecFamily == AudioDataIOFactory.CF_LOSSY)
            return false;
        if ((fullName?.Contains("ALAC", StringComparison.OrdinalIgnoreCase) == true)
            || (shortName?.Contains("ALAC", StringComparison.OrdinalIgnoreCase) == true)
            || (fullName?.Contains("Lossless", StringComparison.OrdinalIgnoreCase) == true))
            return true;
        return null;
    }

    private static string ResolveFormatLabel(string ext, string? shortName, string? fullName, bool? isLossless)
    {
        if (ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase))
        {
            if (isLossless == true
                || (fullName?.Contains("ALAC", StringComparison.OrdinalIgnoreCase) == true)
                || (shortName?.Contains("ALAC", StringComparison.OrdinalIgnoreCase) == true))
                return "ALAC";
            return "AAC";
        }
        return AudioFormats.DefaultFormatLabel(ext);
    }

    private static int? ConvertPopularityToStars(float? popularity)
    {
        if (popularity is null or <= 0f) return null;
        // ATL の Popularity は 0.0〜1.0 に正規化されている
        int stars = (int)Math.Round(Math.Clamp(popularity.Value, 0f, 1f) * 5f, MidpointRounding.AwayFromZero);
        return stars > 0 ? Math.Clamp(stars, 1, 5) : null;
    }

    private static int? ParseRatingTag(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        if (!double.TryParse(raw.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) || val <= 0)
            return null;
        if (val <= 1.0) return Math.Clamp((int)Math.Round(val * 5.0), 1, 5);
        if (val <= 5.0) return Math.Clamp((int)Math.Round(val), 1, 5);
        if (val <= 100.0) return Math.Clamp((int)Math.Round(val / 20.0), 1, 5);
        if (val <= 255.0) return Math.Clamp((int)Math.Round(val / 51.0), 1, 5);
        return null;
    }

    private static bool IsCompilationTag(IDictionary<string, string>? fields)
    {
        var v = FindAdditional(fields, "COMPILATION", "TCMP", "cpil", "ITUNESCOMPILATION");
        if (string.IsNullOrWhiteSpace(v)) return false;
        return v.Trim() is "1" or "true" or "True" or "TRUE" or "yes" or "Yes";
    }

    private static string? FindAdditional(IDictionary<string, string>? fields, params string[] keys)
    {
        if (fields == null || fields.Count == 0) return null;
        foreach (var k in keys)
        {
            if (fields.TryGetValue(k, out var exact) && !string.IsNullOrWhiteSpace(exact))
                return exact;
            foreach (var kv in fields)
            {
                if (kv.Key.Equals(k, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                    return kv.Value;
            }
        }
        return null;
    }

    private static string? ExtractInvolvedPerson(IDictionary<string, string>? fields, string role)
    {
        var raw = FindAdditional(fields, "TIPL", "IPLS", "INVOLVEDPEOPLE");
        if (string.IsNullOrWhiteSpace(raw)) return null;
        // ID3v2 TIPL / IPLS は "role:name;role:name" や "role\0name\0..." 等の形式で入ることがある
        var entries = raw.Split([';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        var matched = new List<string>();
        foreach (var entry in entries)
        {
            var sepIdx = entry.IndexOf(':');
            if (sepIdx > 0)
            {
                var k = entry[..sepIdx].Trim();
                var v = entry[(sepIdx + 1)..].Trim();
                if (k.Contains(role, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(v))
                    matched.Add(v);
            }
        }
        return matched.Count > 0 ? string.Join(" / ", matched.Distinct(StringComparer.OrdinalIgnoreCase)) : null;
    }

    internal static bool LooksLikeLrc(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        // [00:12.34] または [01:23] のタイムタグが含まれていれば同期歌詞（LRC）と判定
        for (int i = 0; i + 6 < text.Length; i++)
        {
            if (text[i] == '['
                && char.IsDigit(text[i + 1]) && char.IsDigit(text[i + 2])
                && text[i + 3] == ':'
                && char.IsDigit(text[i + 4]) && char.IsDigit(text[i + 5])
                && (text[i + 6] == ']' || text[i + 6] == '.'))
                return true;
        }
        return false;
    }

    private static string? Clean(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var trimmed = s.Trim('\0', ' ', '\t', '\r', '\n');
        return trimmed.Length == 0 ? null : trimmed;
    }
}
