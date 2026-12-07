using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

/// <summary>ライブラリに並べる 1 曲</summary>
public sealed record LibraryTrack(
    TrackAsset Asset,
    string CurrentPath,
    bool Exists,
    string AlbumArtist,
    string Artist,
    string Album,
    string Title,
    int? Year,
    string Genre,
    string Format,
    AudioQualityTier QualityTier,
    string Spec,
    int Rating,
    string? CoverImagePath,
    string? LyricsFilePath,
    bool HasCueSheet,
    bool HasRipLog)
{
    public string FileName => Path.GetFileName(CurrentPath);
    public bool HasAnyArt => CoverImagePath != null || Asset.Metadata?.HasEmbeddedArt == true;
    public bool HasAnyLyrics => LyricsFilePath != null || Asset.Metadata?.HasEmbeddedLyrics == true;
    public bool HasSyncedLyrics =>
        (LyricsFilePath != null && (LyricsFilePath.EndsWith(".lrc", StringComparison.OrdinalIgnoreCase)
                                    || LyricsFilePath.EndsWith(".krc", StringComparison.OrdinalIgnoreCase)
                                    || LyricsFilePath.EndsWith(".srt", StringComparison.OrdinalIgnoreCase)
                                    || LyricsFilePath.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase)))
        || Asset.Metadata?.HasSyncedLyrics == true;
    public bool IsOffVocal => AudioFormats.IsOffVocalOrInstrumental(Title, FileName);
    public bool IsTvSize => AudioFormats.IsTvOrShortSize(Title, FileName);
    public string Series => string.IsNullOrWhiteSpace(Asset.Metadata?.Grouping) ? "" : Asset.Metadata!.Grouping!;
}

/// <summary>ライブラリの「アルバムごと」表示の 1 枚分</summary>
public sealed record LibraryAlbum(
    string Key,
    string Album,
    string AlbumArtist,
    string Folder,
    IReadOnlyList<LibraryTrack> Tracks)
{
    /// <summary>ジャケット・代表として使う曲（ディスク・トラック番号が最初の曲）</summary>
    public LibraryTrack Representative { get; } = Tracks
        .OrderBy(t => t.CoverImagePath == null && t.Asset.Metadata?.HasEmbeddedArt != true ? 1 : 0)
        .ThenBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
        .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? 0)
        .ThenBy(t => t.FileName, StringComparer.OrdinalIgnoreCase)
        .First();

    /// <summary>収録曲（ディスク・トラック番号順）</summary>
    public IReadOnlyList<LibraryTrack> OrderedTracks { get; } = Tracks
        .OrderBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
        .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? 0)
        .ThenBy(t => t.FileName, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public AudioQualityTier BestQuality => Tracks.Min(t => t.QualityTier);
    public int? Year => Tracks.Select(t => t.Year).Where(y => y is > 0).Min();
    public long TotalBytes => Tracks.Sum(t => t.Asset.FileSize);
    public double TotalSeconds => Tracks.Sum(t => t.Asset.Metadata?.DurationSeconds ?? 0);
    public bool AnyExists => Tracks.Any(t => t.Exists);
    public int LyricsTrackCount => Tracks.Count(t => t.HasAnyLyrics);
    public int VocalTrackCount => Tracks.Count(t => t.Exists && !t.IsOffVocal);
    public int MissingLyricsTrackCount => Tracks.Count(t => t.Exists && !t.HasAnyLyrics && !t.IsOffVocal);
    public bool HasAllVocalLyrics => VocalTrackCount > 0 && MissingLyricsTrackCount == 0;
}

public enum LibrarySort
{
    ArtistAlbumTrack,
    NewestYear,
    OldestYear,
    QualityDesc,
    RatingDesc,
    FileName,
    FileSizeDesc,
}

/// <summary>ライブラリの絞り込み条件（null / 空は「すべて」）</summary>
public sealed class LibraryCriteria
{
    public string? Artist { get; init; }
    public string? Album { get; init; }
    public string? Genre { get; init; }
    public string? Series { get; init; }
    public AudioQualityTier? Quality { get; init; }
    public string? Format { get; init; }
    public int MinRating { get; init; }
    public int? YearFrom { get; init; }
    public int? YearTo { get; init; }
    public string? Search { get; init; }
    public bool OnlyWithLyrics { get; init; }
    public bool OnlyWithoutLyrics { get; init; }
    public bool OnlyWithoutArtwork { get; init; }
    public bool HideOffVocal { get; init; }
    public bool IncludeMissing { get; init; }
    public bool IncludeDuplicates { get; init; }
    public LibrarySort Sort { get; init; } = LibrarySort.ArtistAlbumTrack;
}

/// <summary>
/// 整理の記録（music_explorer.db）から楽曲ライブラリを構築する。
/// 現在のフォルダ内にある外部ジャケット（cover.jpg / folder.jpg 等）や歌詞ファイル（.lrc / .txt）も自動認識する。
/// </summary>
public sealed partial class LibraryService
{
    private readonly IAssetRepository _repository;
    private readonly INormalizer _normalizer;
    private readonly IMetadataExtractor _metadataExtractor;

    public LibraryService(IAssetRepository repository, INormalizer normalizer, IMetadataExtractor metadataExtractor)
    {
        _repository = repository;
        _normalizer = normalizer;
        _metadataExtractor = metadataExtractor;
    }

    public Task<IReadOnlyList<LibraryTrack>> LoadAsync(CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var assets = await _repository.LoadAllAsync(cancellationToken).ConfigureAwait(false);

            // フォルダ単位でファイル一覧をまとめて取得（存在確認＋外部ジャケット・歌詞・CUE/LOG 検出を高速化）
            var dirs = assets.SelectMany(x => new[] { x.SourcePath, x.OutputPath })
                .OfType<string>()
                .Select(p => Path.GetDirectoryName(p) ?? "")
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct(PathUtil.Comparer)
                .ToList();

            var dirFiles = new System.Collections.Concurrent.ConcurrentDictionary<string, HashSet<string>>(PathUtil.Comparer);
            var dirCover = new System.Collections.Concurrent.ConcurrentDictionary<string, string?>(PathUtil.Comparer);
            var dirCue   = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(PathUtil.Comparer);
            var dirLog   = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(PathUtil.Comparer);

            Parallel.ForEach(dirs,
                new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancellationToken },
                dir =>
                {
                    if (!Directory.Exists(dir)) return;
                    try
                    {
                        var files = Directory.EnumerateFiles(dir).ToList();
                        dirFiles[dir] = new HashSet<string>(files, PathUtil.Comparer);
                        dirCover[dir] = FindBestCoverInDirectory(files);
                        dirCue[dir]   = files.Any(f => f.EndsWith(".cue", StringComparison.OrdinalIgnoreCase));
                        dirLog[dir]   = files.Any(f => AudioFormats.ClassifyAlbumCompanion(Path.GetFileName(f)) == CompanionKind.RipLog);
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                });

            bool Exists(string path)
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir) && dirFiles.TryGetValue(dir, out var set))
                    return set.Contains(path);
                return File.Exists(path);
            }

            string? FindLyrics(string trackPath)
            {
                var dir = Path.GetDirectoryName(trackPath);
                if (string.IsNullOrEmpty(dir) || !dirFiles.TryGetValue(dir, out var set)) return null;
                var stem = Path.GetFileNameWithoutExtension(trackPath);
                var name = Path.GetFileName(trackPath);
                foreach (var ext in new[] { ".lrc", ".krc", ".srt", ".vtt", ".txt" })
                {
                    var byStem = Path.Combine(dir, stem + ext);
                    if (set.Contains(byStem)) return byStem;
                    var byExact = Path.Combine(dir, name + ext);
                    if (set.Contains(byExact)) return byExact;
                }
                return null;
            }

            return Build(assets, _normalizer, Exists,
                dir => dirCover.TryGetValue(dir, out var c) ? c : null,
                FindLyrics,
                dir => dirCue.TryGetValue(dir, out var b) && b,
                dir => dirLog.TryGetValue(dir, out var b) && b,
                cancellationToken);
        }, cancellationToken);

    private static readonly Lazy<System.Text.Encoding> ShiftJisEncoding = new(() =>
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        return System.Text.Encoding.GetEncoding(932);
    });

    /// <summary>トラックの歌詞テキストを読み込む（外部 .lrc/.txt を優先し、なければ埋め込み歌詞を読む。Shift-JIS 自動対応）</summary>
    public (string? Text, string SourceLabel) LoadLyricsText(LibraryTrack track)
    {
        if (track.LyricsFilePath != null && File.Exists(track.LyricsFilePath))
        {
            try
            {
                return (ReadTextWithJapaneseFallback(track.LyricsFilePath), Path.GetFileName(track.LyricsFilePath));
            }
            catch { }
        }
        if (track.Exists && track.Asset.Metadata?.HasEmbeddedLyrics == true)
        {
            var extracted = _metadataExtractor.TryExtractLyrics(track.CurrentPath);
            if (extracted != null)
                return (extracted.Text, extracted.IsSynced ? "埋め込み同期歌詞" : "埋め込み歌詞");
        }
        return (null, string.Empty);
    }

    internal static string ReadTextWithJapaneseFallback(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return System.Text.Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return System.Text.Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            var strictUtf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return strictUtf8.GetString(bytes);
        }
        catch
        {
            return ShiftJisEncoding.Value.GetString(bytes);
        }
    }

    internal static string? FindBestCoverInDirectory(IEnumerable<string> files)
    {
        string? fallbackArt = null;
        foreach (var f in files.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(f);
            if (AudioFormats.IsFrontCoverFileName(name))
            {
                // cover.* / folder.* / front.* を最優先
                var stem = Path.GetFileNameWithoutExtension(name);
                if (stem.Equals("cover", StringComparison.OrdinalIgnoreCase)
                    || stem.Equals("folder", StringComparison.OrdinalIgnoreCase)
                    || stem.Equals("front", StringComparison.OrdinalIgnoreCase))
                    return f;
                fallbackArt ??= f;
            }
            else if (fallbackArt == null && AudioFormats.ClassifyAlbumCompanion(name) == CompanionKind.Artwork)
            {
                fallbackArt = f;
            }
        }
        return fallbackArt;
    }

    internal static IReadOnlyList<LibraryTrack> Build(
        IEnumerable<TrackAsset> assets,
        INormalizer normalizer,
        Func<string, bool> fileExists,
        Func<string, string?>? findCoverInDir = null,
        Func<string, string?>? findLyricsForTrack = null,
        Func<string, bool>? hasCueInDir = null,
        Func<string, bool>? hasLogInDir = null,
        CancellationToken cancellationToken = default)
    {
        var byPath = new Dictionary<string, LibraryTrack>(PathUtil.Comparer);
        foreach (var a in assets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (path, exists) = ResolveCurrentPath(a, fileExists);
            var m = a.Metadata;
            var dir = Path.GetDirectoryName(path) ?? string.Empty;

            var albumArtist = !string.IsNullOrWhiteSpace(a.NormalizedAlbumArtist) && a.NormalizedAlbumArtist != "Unknown"
                ? a.NormalizedAlbumArtist!
                : normalizer.NormalizeArtist(m?.EffectiveAlbumArtist);
            var artist = !string.IsNullOrWhiteSpace(a.NormalizedArtist) && a.NormalizedArtist != "Unknown"
                ? a.NormalizedArtist!
                : normalizer.NormalizeArtist(m?.Artist ?? m?.EffectiveAlbumArtist);
            var genre = !string.IsNullOrWhiteSpace(a.NormalizedGenre) && a.NormalizedGenre != "Unknown"
                ? a.NormalizedGenre!
                : normalizer.NormalizeGenre(m?.Genre);

            var track = new LibraryTrack(
                Asset: a,
                CurrentPath: path,
                Exists: exists,
                AlbumArtist: albumArtist,
                Artist: artist,
                Album: m?.Album ?? "Unknown",
                Title: m?.Title ?? Path.GetFileNameWithoutExtension(path),
                Year: m?.EffectiveYear,
                Genre: genre,
                Format: a.FormatLabel,
                QualityTier: a.QualityTier,
                Spec: a.SpecDisplay,
                Rating: Math.Clamp(m?.Rating ?? 0, 0, 5),
                CoverImagePath: exists && !string.IsNullOrEmpty(dir) ? findCoverInDir?.Invoke(dir) : null,
                LyricsFilePath: exists ? findLyricsForTrack?.Invoke(path) : null,
                HasCueSheet: (exists && !string.IsNullOrEmpty(dir) && (hasCueInDir?.Invoke(dir) ?? false)) || m?.HasEmbeddedCueSheet == true,
                HasRipLog: exists && !string.IsNullOrEmpty(dir) && (hasLogInDir?.Invoke(dir) ?? false));

            if (!byPath.TryGetValue(path, out var existing) || Preferred(track, existing))
                byPath[path] = track;
        }
        return byPath.Values.ToList();
    }

    internal static (string Path, bool Exists) ResolveCurrentPath(TrackAsset a, Func<string, bool> fileExists)
    {
        bool moved = a.Status is AssetStatus.Processed or AssetStatus.Skipped
                     || (a.Status == AssetStatus.Duplicate && a.OutputPath != null);
        if (moved && a.OutputPath != null && fileExists(a.OutputPath)) return (a.OutputPath, true);
        if (fileExists(a.SourcePath)) return (a.SourcePath, true);
        if (a.OutputPath != null && fileExists(a.OutputPath)) return (a.OutputPath, true);
        return (moved && a.OutputPath != null ? a.OutputPath : a.SourcePath, false);
    }

    private static bool Preferred(LibraryTrack candidate, LibraryTrack existing)
    {
        if (candidate.Asset.HasCoreTags != existing.Asset.HasCoreTags) return candidate.Asset.HasCoreTags;
        return (candidate.Asset.ProcessedAt ?? DateTime.MinValue) > (existing.Asset.ProcessedAt ?? DateTime.MinValue);
    }

    /// <summary>
    /// 曲をアルバムにまとめる（並び順は渡した曲の順で、各アルバムの最初の曲の位置）。
    /// アルバムタグがあれば「アルバム名 + アルバムのフォルダ」、なければフォルダでまとめる。
    /// アルバムアーティストでは分けないので、アルバムアーティストのないコンピレーションも 1 枚になる。
    /// 「Disc 1」「CD2」のようなディスクごとのフォルダは親フォルダを 1 枚のアルバムとして扱う。
    /// </summary>
    public static IReadOnlyList<LibraryAlbum> GroupByAlbum(IEnumerable<LibraryTrack> tracks)
    {
        var order = new List<string>();
        var groups = new Dictionary<string, List<LibraryTrack>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tracks)
        {
            var folder = AlbumFolderOf(t.CurrentPath);
            var hasAlbum = !string.IsNullOrWhiteSpace(t.Album) && t.Album != "Unknown";
            var key = hasAlbum ? $"{t.Album.Trim()}\u0001{folder}" : $"\u0001{folder}";
            if (!groups.TryGetValue(key, out var list))
            {
                list = [];
                groups[key] = list;
                order.Add(key);
            }
            list.Add(t);
        }

        return order.Select(key =>
        {
            var list = groups[key];
            var albumName = list.Select(t => t.Album).FirstOrDefault(a => !string.IsNullOrWhiteSpace(a) && a != "Unknown");
            var folder = AlbumFolderOf(list[0].CurrentPath);
            var artists = list.Select(t => t.AlbumArtist).Where(a => !string.IsNullOrWhiteSpace(a) && a != "Unknown")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var albumArtist = artists.Count switch
            {
                0 => "Unknown",
                1 => artists[0],
                _ => "Various Artists",
            };
            return new LibraryAlbum(key, albumName ?? Path.GetFileName(folder.TrimEnd('\\', '/')), albumArtist, folder, list);
        }).ToList();
    }

    /// <summary>曲のアルバムフォルダ（「Disc 1」「CD2」などのディスク別フォルダなら親フォルダ）</summary>
    public static string AlbumFolderOf(string trackPath)
    {
        var dir = Path.GetDirectoryName(trackPath) ?? "";
        var name = Path.GetFileName(dir.TrimEnd('\\', '/'));
        if (DiscFolderPattern().IsMatch(name))
            return Path.GetDirectoryName(dir.TrimEnd('\\', '/')) ?? dir;
        return dir;
    }

    /// <summary>「Disc 1」「CD2」などディスク別フォルダの名前か</summary>
    public static bool IsDiscFolderName(string folderName) => DiscFolderPattern().IsMatch(folderName);

    [System.Text.RegularExpressions.GeneratedRegex(@"^(disc|disk|cd|dvd)[\s._-]*\d{1,2}([\s._-].*)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex DiscFolderPattern();

    public static IReadOnlyList<LibraryTrack> Filter(IEnumerable<LibraryTrack> tracks, LibraryCriteria c)
    {
        var term = string.IsNullOrWhiteSpace(c.Search) ? null : c.Search.Trim();

        var q = tracks.Where(t =>
            (c.IncludeMissing || t.Exists)
            && (c.IncludeDuplicates || t.Asset.Status != AssetStatus.Duplicate)
            && (string.IsNullOrEmpty(c.Artist) || string.Equals(t.AlbumArtist, c.Artist, StringComparison.OrdinalIgnoreCase)
                || string.Equals(t.Artist, c.Artist, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(c.Album) || string.Equals(t.Album, c.Album, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(c.Genre) || string.Equals(t.Genre, c.Genre, StringComparison.OrdinalIgnoreCase))
            && (string.IsNullOrEmpty(c.Series) || string.Equals(t.Series, c.Series, StringComparison.OrdinalIgnoreCase))
            && (c.Quality == null || t.QualityTier == c.Quality)
            && (string.IsNullOrEmpty(c.Format) || string.Equals(t.Format, c.Format, StringComparison.OrdinalIgnoreCase))
            && t.Rating >= c.MinRating
            && (c.YearFrom == null || (t.Year.HasValue && t.Year.Value >= c.YearFrom.Value))
            && (c.YearTo == null || (t.Year.HasValue && t.Year.Value <= c.YearTo.Value))
            && (!c.OnlyWithLyrics || t.HasAnyLyrics)
            && (!c.OnlyWithoutLyrics || !t.HasAnyLyrics)
            && (!c.OnlyWithoutArtwork || !t.HasAnyArt)
            && (!c.HideOffVocal || !t.IsOffVocal)
            && (term == null
                || t.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Artist.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.AlbumArtist.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Album.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Genre.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Series.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Format.Contains(term, StringComparison.OrdinalIgnoreCase)
                || t.Spec.Contains(term, StringComparison.OrdinalIgnoreCase)
                || (t.Asset.Metadata?.Composer?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || (t.Asset.Metadata?.Arranger?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || (t.Asset.Metadata?.Lyricist?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || (t.Asset.Metadata?.Label?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || (t.Asset.Metadata?.CatalogNumber?.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false)
                || t.CurrentPath.Contains(term, StringComparison.OrdinalIgnoreCase)));

        q = c.Sort switch
        {
            LibrarySort.NewestYear => q.OrderByDescending(t => t.Year ?? 0)
                                       .ThenBy(t => t.AlbumArtist, StringComparer.OrdinalIgnoreCase)
                                       .ThenBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                                       .ThenBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
                                       .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? 0),
            LibrarySort.OldestYear => q.OrderBy(t => t.Year ?? int.MaxValue)
                                       .ThenBy(t => t.AlbumArtist, StringComparer.OrdinalIgnoreCase)
                                       .ThenBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                                       .ThenBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
                                       .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? 0),
            LibrarySort.QualityDesc => q.OrderBy(t => (int)t.QualityTier)
                                        .ThenByDescending(t => t.Asset.Metadata?.SampleRate ?? 0)
                                        .ThenByDescending(t => t.Asset.Metadata?.BitDepth ?? 0)
                                        .ThenBy(t => t.AlbumArtist, StringComparer.OrdinalIgnoreCase),
            LibrarySort.RatingDesc => q.OrderByDescending(t => t.Rating)
                                       .ThenBy(t => t.AlbumArtist, StringComparer.OrdinalIgnoreCase)
                                       .ThenBy(t => t.Album, StringComparer.OrdinalIgnoreCase),
            LibrarySort.FileName => q.OrderBy(t => t.FileName, StringComparer.OrdinalIgnoreCase),
            LibrarySort.FileSizeDesc => q.OrderByDescending(t => t.Asset.FileSize),
            _ => q.OrderBy(t => t.AlbumArtist, StringComparer.OrdinalIgnoreCase)
                  .ThenBy(t => t.Year ?? int.MaxValue)
                  .ThenBy(t => t.Album, StringComparer.OrdinalIgnoreCase)
                  .ThenBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
                  .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? 0)
                  .ThenBy(t => t.FileName, StringComparer.OrdinalIgnoreCase),
        };
        return q.ToList();
    }

    public static IReadOnlyList<(string Value, int Count)> Facet(IEnumerable<LibraryTrack> tracks, Func<LibraryTrack, string?> key) =>
        tracks.Select(key)
              .Where(v => !string.IsNullOrWhiteSpace(v) && v != "Unknown")
              .Select(v => v!)
              .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
              .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
              .Select(g => (g.First(), g.Count()))
              .ToList();
}
