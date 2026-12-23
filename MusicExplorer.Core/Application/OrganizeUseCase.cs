using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

/// <summary>
/// 音楽整理のメイン処理:
/// スキャン → メタデータ読み取り → 絞り込み → 正規化 → 出力先決定 → 重複検出
/// → 楽曲＋歌詞サイドカー＋アルバム付属ファイル（ジャケット/CUE/LOG/ブックレット）のコピー/移動
/// → 埋め込みジャケット/埋め込み歌詞の自動書き出し → 保存
/// </summary>
public sealed class OrganizeUseCase : IOrganizeUseCase
{
    private const int MaxPerFileLogLines = 300;
    private const string DryRunOutputPlaceholder = "<保存先フォルダ>";

    private readonly IFileScanner _scanner;
    private readonly IMetadataExtractor _metadataExtractor;
    private readonly INormalizer _normalizer;
    private readonly IPathResolver _pathResolver;
    private readonly IDuplicateDetector<TrackAsset> _duplicateDetector;
    private readonly IFileOperator _fileOperator;
    private readonly IAssetRepository _repository;
    private readonly OperationJournal _journal;
    private readonly StatsHistoryRepository _history;
    private readonly MappingConfigProvider? _mappings;

    public OrganizeUseCase(
        IFileScanner scanner,
        IMetadataExtractor metadataExtractor,
        INormalizer normalizer,
        IPathResolver pathResolver,
        IDuplicateDetector<TrackAsset> duplicateDetector,
        IFileOperator fileOperator,
        IAssetRepository repository,
        OperationJournal journal,
        StatsHistoryRepository history,
        MappingConfigProvider? mappings = null)
    {
        _scanner = scanner;
        _metadataExtractor = metadataExtractor;
        _normalizer = normalizer;
        _pathResolver = pathResolver;
        _duplicateDetector = duplicateDetector;
        _fileOperator = fileOperator;
        _repository = repository;
        _journal = journal;
        _history = history;
        _mappings = mappings;
    }

    public Task<OrganizeResult> ExecuteAsync(
        AppSettings settings,
        IProgress<OrganizeProgress>? progress = null,
        IProgress<LogEntry>? log = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => RunAsync(settings.Clone(), progress, log, cancellationToken), CancellationToken.None);

    private sealed class RunContext
    {
        public required AppSettings Settings { get; init; }
        public required IProgress<OrganizeProgress>? Progress { get; init; }
        public required IProgress<LogEntry>? LiveLog { get; init; }
        public string RunId { get; } = Guid.NewGuid().ToString("N");
        public List<LogEntry> Log { get; } = [];
        public List<TrackAsset> Assets { get; set; } = [];
        public int PerFileLines;
        public int TransferredLyrics;
        public int ExportedLyrics;
        public int TransferredAlbumCompanions;
        public int ExportedCoverArt;
        private long _lastReport;

        public void Add(LogEntry e)
        {
            if (e.Level == LogLevel.Debug && !Settings.VerboseLog) return;
            lock (Log) Log.Add(e);
            LiveLog?.Report(e);
        }

        public void PerFile(LogEntry e)
        {
            if (e.Level >= LogLevel.Warning || Settings.VerboseLog || Interlocked.Increment(ref PerFileLines) <= MaxPerFileLogLines)
            {
                Add(e);
                return;
            }
            if (PerFileLines == MaxPerFileLogLines + 1)
                Add(LogEntry.Info("…以降のファイルごとのログは省略します（全件は「ファイル一覧」タブと CSV 出力で確認できます）"));
        }

        public void Report(RunPhase phase, int total, int done, string file, string message, bool force = false, long processedBytes = 0)
        {
            if (Progress == null) return;
            var now = Environment.TickCount64;
            if (!force && done != total && now - Interlocked.Read(ref _lastReport) < 60) return;
            Interlocked.Exchange(ref _lastReport, now);
            Progress.Report(new OrganizeProgress(phase, total, done, file, message, processedBytes));
        }
    }

    private async Task<OrganizeResult> RunAsync(
        AppSettings s,
        IProgress<OrganizeProgress>? progress,
        IProgress<LogEntry>? liveLog,
        CancellationToken ct)
    {
        // 同じファイルを移動・書き換えする他の処理（プレイヤー転送・タグ書き込みなど）と重なる場合だけ止める。
        // 重ならなければ並行して実行できる。
        //   MOVE: 入力フォルダの曲がなくなるので「移動」。それ以外も、ライブラリの記録を更新するので「書き換え」として扱う。
        var scopeDirs = new List<string> { s.InputDirectory };
        if (s.Mode != OperationMode.DryRun)
            scopeDirs.AddRange(new[] { s.OutputDirectory, s.TrashDirectory }.Where(d => !string.IsNullOrWhiteSpace(d)));
        using var reservation = FileAccessGate.Shared.Reserve(
            $"整理（{ModeLabel(s.Mode)}）",
            s.Mode == OperationMode.Move ? FileAccessKind.Relocate : FileAccessKind.Write,
            files: null,
            directories: scopeDirs);
        var ctx = new RunContext { Settings = s, Progress = progress, LiveLog = liveLog };
        var sw = Stopwatch.StartNew();
        var startedAt = DateTime.Now;
        bool cancelled = false;
        int filteredOut = 0, trashed = 0;
        var dupGroups = new List<DuplicateGroup>();
        ScanStatistics? stats = null;

        s.MaxDegreeOfParallelism = Math.Clamp(s.MaxDegreeOfParallelism, 1, 32);
        bool writes = s.Mode != OperationMode.DryRun;
        var outputRoot = string.IsNullOrWhiteSpace(s.OutputDirectory) ? DryRunOutputPlaceholder : s.OutputDirectory;

        bool isInPlace = !string.IsNullOrWhiteSpace(s.OutputDirectory)
            && !string.IsNullOrWhiteSpace(s.InputDirectory)
            && PathUtil.PathEquals(s.InputDirectory, s.OutputDirectory);

        ctx.Add(LogEntry.Info($"開始: モード={ModeLabel(s.Mode)}  入力={s.InputDirectory}  保存先={outputRoot}"));
        if (writes && s.Mode == OperationMode.Move && (isInPlace || s.FastDirectMove))
        {
            var flags = new List<string>();
            if (isInPlace) flags.Add("その場直接移動（In-place）");
            if (s.FastDirectMove) flags.Add("高速直接移動（検証・ディスク同期省略・自己責任）");
            ctx.Add(LogEntry.Warn("高速オプション有効: " + string.Join(" / ", flags)));
        }

        try
        {
            ctx.Report(RunPhase.Preparing, 0, 0, "", "準備中...", force: true);
            if (_mappings?.LastError is { } mapErr)
                ctx.Add(LogEntry.Warn(mapErr));

            // ----- 1. スキャン -----
            ctx.Report(RunPhase.Scanning, 0, 0, "", "楽曲ファイルを探しています...", force: true);
            var excluded = new List<string>();
            if (!string.IsNullOrWhiteSpace(s.OutputDirectory) && !isInPlace) excluded.Add(s.OutputDirectory);
            if (!string.IsNullOrWhiteSpace(s.TrashDirectory)) excluded.Add(s.TrashDirectory);

            var scanOptions = new ScanOptions(
                IncludeLyricsSidecars: s.IncludeLyricsSidecars,
                IncludeAlbumCompanions: s.IncludeAlbumCompanions,
                IncludeAllFolderImages: s.IncludeAllFolderImages,
                ExcludedDirectories: excluded);

            var scanProgress = new Progress<int>(n => ctx.Report(RunPhase.Scanning, 0, n, "", $"楽曲ファイルを探しています... {n:N0} 曲"));
            var files = await _scanner.ScanAsync(s.InputDirectory, scanOptions, scanProgress, ct).ConfigureAwait(false);

            int lyricsCount = files.Sum(f => f.TrackSidecars.Count);
            int albumCompCount = files.SelectMany(f => f.AlbumCompanions).Select(c => c.FullPath).Distinct(PathUtil.Comparer).Count();
            var scanSummary = new List<string> { $"楽曲 {files.Count:N0} 件" };
            if (lyricsCount > 0) scanSummary.Add($"歌詞ファイル {lyricsCount:N0} 件");
            if (albumCompCount > 0) scanSummary.Add($"アルバム付属（ジャケット/CUE/LOG 等） {albumCompCount:N0} 件");
            ctx.Add(LogEntry.Info("スキャン完了: " + string.Join(" / ", scanSummary)));

            ctx.Assets = files.Select(f => new TrackAsset
            {
                SourcePath      = f.FullPath,
                FileSize        = f.FileSize,
                FileCreatedAt   = f.CreatedAt,
                FileModifiedAt  = f.ModifiedAt,
                TrackSidecars   = f.TrackSidecars.ToList(),
                AlbumCompanions = f.AlbumCompanions.ToList(),
                Status          = AssetStatus.Scanned,
            }).ToList();
            var assets = ctx.Assets;

            if (assets.Count == 0)
            {
                ctx.Add(LogEntry.Warn("対象の楽曲ファイルが見つかりませんでした。"));
            }
            else
            {
                await ReadMetadataAsync(ctx, ct).ConfigureAwait(false);
                filteredOut = ApplyFilters(ctx);
                var active = assets.Where(a => a.Status != AssetStatus.Filtered).ToList();

                // ----- 3. 正規化・出力先決定 -----
                ctx.Report(RunPhase.Analyzing, 0, 0, "", "出力先を計算しています...", force: true);
                var pathOptions = new PathOptions(outputRoot, s.FolderTemplate, s.FileNameTemplate, s.NoMetadataFolderName);
                foreach (var a in active)
                {
                    ct.ThrowIfCancellationRequested();
                    var m = a.Metadata;
                    a.NormalizedArtist      = _normalizer.NormalizeArtist(m?.Artist);
                    a.NormalizedAlbumArtist = _normalizer.NormalizeArtist(m?.EffectiveAlbumArtist);
                    a.NormalizedGenre       = _normalizer.NormalizeGenre(m?.Genre);
                    a.NormalizedLabel       = _normalizer.NormalizeLabel(m?.Label);
                    a.OutputPath            = _pathResolver.Resolve(a, pathOptions);
                }

                // ----- 4. 重複検出 -----
                if (s.DetectDuplicates)
                {
                    var hashProgress = new Progress<(int Done, int Total)>(p =>
                        ctx.Report(RunPhase.Hashing, p.Total, p.Done, "", $"重複を確認しています... {p.Done:N0}/{p.Total:N0}"));
                    await _duplicateDetector.DetectDuplicatesAsync(active, s.MaxDegreeOfParallelism, hashProgress, ct)
                        .ConfigureAwait(false);

                    ApplyPreferredDuplicateKeep(active, s.PreferredDuplicateKeepPaths);

                    dupGroups = active
                        .Where(a => a.DuplicateGroupId != null)
                        .GroupBy(a => a.DuplicateGroupId!)
                        .Select(g => new DuplicateGroup(g.Key, g.OrderByDescending(a => a.IsKeptInDuplicateGroup).ToList()))
                        .OrderByDescending(g => g.Files.Count).ThenBy(g => g.Files[0].SourcePath)
                        .ToList();
                    int dupCount = active.Count(a => a.Status == AssetStatus.Duplicate);
                    ctx.Add(dupCount > 0
                        ? LogEntry.Warn($"重複: {dupGroups.Count:N0} グループ / 余分なファイル {dupCount:N0} 件" +
                                        (string.IsNullOrWhiteSpace(s.TrashDirectory) ? "（退避先が未設定のため元の場所に残します）" : $"（{s.TrashDirectory} へ退避します）"))
                        : LogEntry.Info("重複ファイルはありませんでした。"));
                }

                WarnAboutNameCollisions(ctx, active);
                WarnAboutCueRename(ctx, active);
                stats = ScanStatistics.Build(active, filteredOut);

                // ----- 5. 実行 -----
                if (!writes)
                    LogDryRun(ctx, active);
                else
                    trashed = await TransferAsync(ctx, active, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            cancelled = true;
            ctx.Add(LogEntry.Warn(writes
                ? "中断しました。ここまでに行ったコピー・移動・書き出しは「統計」タブの履歴から元に戻せます。"
                : "中断しました。"));
        }

        // ----- 保存（中断時も行う） -----
        ctx.Report(RunPhase.Saving, 0, 0, "", "結果を保存しています...", force: true);
        var all = ctx.Assets;
        stats ??= ScanStatistics.Build(all.Where(a => a.Status != AssetStatus.Filtered).ToList(), filteredOut);

        try { await _repository.SaveAllAsync(all, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception ex) { ctx.Add(LogEntry.Warn($"処理状態の保存に失敗しました: {ex.Message}")); }

        int processed = all.Count(a => a.Status == AssetStatus.Processed);
        if (!writes) processed = all.Count(a => a.Status is AssetStatus.MetadataOk or AssetStatus.PartialMetadata or AssetStatus.NoMetadata);
        int skipped = all.Count(a => a.Status == AssetStatus.Skipped);
        int duplicates = all.Count(a => a.Status == AssetStatus.Duplicate);
        int errors = all.Count(a => a.Status == AssetStatus.Error);

        sw.Stop();
        try
        {
            _history.SaveRun(new RunSummary(ctx.RunId, startedAt, s.Mode, s.InputDirectory, s.OutputDirectory,
                stats, processed, skipped, duplicates, errors, sw.Elapsed.TotalSeconds, cancelled));
        }
        catch (Exception ex) { ctx.Add(LogEntry.Warn($"実行履歴の保存に失敗しました: {ex.Message}")); }

        var extraParts = new List<string>();
        if (ctx.TransferredLyrics > 0) extraParts.Add($"歌詞追従 {ctx.TransferredLyrics:N0}");
        if (ctx.ExportedLyrics > 0) extraParts.Add($"歌詞書出 {ctx.ExportedLyrics:N0}");
        if (ctx.TransferredAlbumCompanions > 0) extraParts.Add($"アルバム付属 {ctx.TransferredAlbumCompanions:N0}");
        if (ctx.ExportedCoverArt > 0) extraParts.Add($"ジャケ書出 {ctx.ExportedCoverArt:N0}");
        var extraText = extraParts.Count > 0 ? $"  [{string.Join(" / ", extraParts)}]" : "";

        var summary = writes
            ? $"{(cancelled ? "中断" : "完了")}: {ModeLabel(s.Mode)} {processed:N0} 曲 / スキップ {skipped:N0} / 重複 {duplicates:N0}（退避 {trashed:N0}）/ 除外 {filteredOut:N0} / エラー {errors:N0}{extraText}  （{FormatElapsed(sw.Elapsed)}）"
            : $"{(cancelled ? "中断" : "完了")}: DRY_RUN — 整理予定 {processed:N0} 曲 / 重複 {duplicates:N0} / 除外 {filteredOut:N0} / エラー {errors:N0}  （{FormatElapsed(sw.Elapsed)}）";
        ctx.Add(errors > 0 ? LogEntry.Warn(summary) : LogEntry.Ok(summary));
        ctx.Report(RunPhase.Completed, 1, 1, "", summary, force: true);

        return new OrganizeResult
        {
            RunId                           = ctx.RunId,
            Mode                            = s.Mode,
            Cancelled                       = cancelled,
            Elapsed                         = sw.Elapsed,
            TotalScanned                    = all.Count,
            TotalProcessed                  = processed,
            TotalSkipped                    = skipped,
            TotalDuplicates                 = duplicates,
            TotalFiltered                   = filteredOut,
            TotalErrors                     = errors,
            TransferredLyricsCount          = ctx.TransferredLyrics,
            ExportedLyricsCount             = ctx.ExportedLyrics,
            TransferredAlbumCompanionsCount = ctx.TransferredAlbumCompanions,
            ExportedCoverArtCount           = ctx.ExportedCoverArt,
            Assets                          = all,
            Log                             = ctx.Log.ToList(),
            Statistics                      = stats,
            DuplicateGroups                 = dupGroups,
        };
    }

    private async Task ReadMetadataAsync(RunContext ctx, CancellationToken ct)
    {
        var s = ctx.Settings;
        var assets = ctx.Assets;
        int cacheHits = 0;

        if (s.UseMetadataCache)
        {
            ctx.Report(RunPhase.ReadingMetadata, 0, 0, "", "前回の読み取り結果を確認しています...", force: true);
            try
            {
                var cached = await _repository.LoadByPathsAsync(assets.Select(a => a.SourcePath), ct).ConfigureAwait(false);
                foreach (var a in assets)
                {
                    if (!cached.TryGetValue(a.SourcePath, out var c)) continue;
                    if (c.FileSize != a.FileSize || c.FileModifiedAt != a.FileModifiedAt) continue;
                    a.PartialHash = c.PartialHash;
                    a.FullHash = c.FullHash;
                    if (c.MetadataExtracted)
                    {
                        a.Metadata = c.Metadata;
                        a.MetadataExtracted = true;
                        cacheHits++;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                ctx.Add(LogEntry.Warn($"前回の読み取り結果を利用できませんでした: {ex.Message}"));
            }
        }

        var needs = assets.Where(a => !a.MetadataExtracted).ToList();
        if (needs.Count > 0)
        {
            ctx.Report(RunPhase.ReadingMetadata, needs.Count, 0, "", "タグ・音質スペックを読み取っています...", force: true);
            var readProgress = new Progress<int>(n =>
                ctx.Report(RunPhase.ReadingMetadata, needs.Count, n, "",
                    $"タグ・音質スペックを読み取っています... {n:N0}/{needs.Count:N0}"));

            var results = await _metadataExtractor.ExtractAsync(
                needs.Select(a => a.SourcePath).ToList(),
                Math.Clamp(s.MaxDegreeOfParallelism * 2, 2, 16),
                readProgress, ct).ConfigureAwait(false);
            // 中断されたときは読めた分だけが返る。下でタグを反映してから中断し、最後にキャッシュへ保存する
            if (ct.IsCancellationRequested)
                ctx.Add(LogEntry.Warn($"タグの読み取りを中断しました（{results.Count:N0} / {needs.Count:N0} 曲は読み取り済みとして保存し、次回は続きから読みます）"));

            int failures = 0;
            foreach (var a in needs)
            {
                results.TryGetValue(a.SourcePath, out var r);
                if (r?.Data != null)
                {
                    a.Metadata = r.Data;
                    a.MetadataExtracted = true;
                }
                else if (r?.Error != null)
                {
                    failures++;
                    a.ErrorMessage = $"メタデータ読み取り失敗: {r.Error}";
                    if (failures <= 20) ctx.Add(LogEntry.Warn($"タグを読み取れません: {a.FileName} - {r.Error}"));
                }
                else if (r != null)
                {
                    a.MetadataExtracted = true;
                }
                // r == null: 中断で読まなかったファイル。読み取り済みにせず、次回読む
            }
            if (failures > 20) ctx.Add(LogEntry.Warn($"…ほか {failures - 20:N0} 件のファイルでタグを読み取れませんでした。"));

            // 中断されていた場合、ここまでに読めた分を反映し終えたのでキャンセルを送出してキャッシュ保存へ進む
            ct.ThrowIfCancellationRequested();
        }

        if (cacheHits > 0 || needs.Count > 0)
        {
            var parts = new List<string>();
            if (cacheHits > 0) parts.Add($"前回の結果を再利用 {cacheHits:N0} 曲");
            if (needs.Count > 0) parts.Add($"新規読み取り {needs.Count:N0} 曲");
            ctx.Add(LogEntry.Info("メタデータ取得: " + string.Join(" / ", parts)));
        }

        foreach (var a in assets)
        {
            a.Status = a.HasAlbumTags ? AssetStatus.MetadataOk
                : a.HasCoreTags ? AssetStatus.PartialMetadata
                : AssetStatus.NoMetadata;
        }

        int dsd = assets.Count(a => a.QualityTier == AudioQualityTier.Dsd);
        int hiRes = assets.Count(a => a.QualityTier == AudioQualityTier.HiRes);
        int lossless = assets.Count(a => a.QualityTier == AudioQualityTier.Lossless);
        int lossy = assets.Count(a => a.QualityTier == AudioQualityTier.Lossy);
        int withArt = assets.Count(a => a.HasAnyArtwork);
        int withLyrics = assets.Count(a => a.HasAnyLyrics);
        ctx.Add(LogEntry.Info($"内訳: DSD {dsd:N0} / ハイレゾ {hiRes:N0} / ロスレス {lossless:N0} / ロッシー {lossy:N0} （ジャケあり {withArt:N0} / 歌詞あり {withLyrics:N0}）"));

        if (s.VerboseLog)
        {
            foreach (var a in assets)
            {
                var m = a.Metadata;
                ctx.Add(LogEntry.Debug(m == null
                    ? $"{a.FileName}: メタデータなし"
                    : $"{a.FileName}: Artist={m.EffectiveAlbumArtist ?? "-"} Album={m.Album ?? "-"} Title={m.Title ?? "-"} " +
                      $"Year={m.EffectiveYear?.ToString() ?? "-"} {a.FormatLabel} {a.SpecDisplay} " +
                      $"Art={(a.HasAnyArtwork ? "○" : "-")} Lyrics={(a.HasAnyLyrics ? "○" : "-")}"));
            }
        }
    }

    private static void ApplyPreferredDuplicateKeep(List<TrackAsset> active, IReadOnlyCollection<string>? preferredPaths)
    {
        if (preferredPaths == null || preferredPaths.Count == 0) return;
        var prefSet = new HashSet<string>(preferredPaths, PathUtil.Comparer);
        foreach (var group in active.Where(a => a.DuplicateGroupId != null).GroupBy(a => a.DuplicateGroupId!))
        {
            var members = group.ToList();
            var preferred = members.FirstOrDefault(a => prefSet.Contains(a.SourcePath));
            if (preferred == null || preferred.IsKeptInDuplicateGroup) continue;

            foreach (var m in members)
            {
                bool keep = ReferenceEquals(m, preferred);
                m.IsKeptInDuplicateGroup = keep;
                if (keep)
                {
                    m.Status = m.HasAlbumTags ? AssetStatus.MetadataOk
                        : m.HasCoreTags ? AssetStatus.PartialMetadata
                        : AssetStatus.NoMetadata;
                }
                else
                {
                    m.Status = AssetStatus.Duplicate;
                }
            }
        }
    }

    private static int ApplyFilters(RunContext ctx)
    {
        var s = ctx.Settings;
        bool hasYear = s.FilterStartYear.HasValue || s.FilterEndYear.HasValue;
        bool hasQuality = s.QualityFilter != AudioQualityFilter.All;
        bool hasRating = s.MinRating > 0;
        if (!hasYear && !hasQuality && !hasRating) return 0;

        int filtered = 0, yearOut = 0, qualityOut = 0, ratingOut = 0;
        foreach (var a in ctx.Assets)
        {
            bool yOut = false;
            if (hasYear)
            {
                int? y = a.Metadata?.EffectiveYear;
                yOut = !y.HasValue
                    || (s.FilterStartYear.HasValue && y.Value < s.FilterStartYear.Value)
                    || (s.FilterEndYear.HasValue && y.Value > s.FilterEndYear.Value);
            }

            bool qOut = s.QualityFilter switch
            {
                AudioQualityFilter.LosslessAndAbove => a.QualityTier == AudioQualityTier.Lossy,
                AudioQualityFilter.HiResAndAbove    => a.QualityTier is AudioQualityTier.Lossless or AudioQualityTier.Lossy,
                AudioQualityFilter.DsdOnly          => a.QualityTier != AudioQualityTier.Dsd,
                AudioQualityFilter.LossyOnly        => a.QualityTier != AudioQualityTier.Lossy,
                _ => false,
            };

            bool rOut = hasRating && Math.Clamp(a.Metadata?.Rating ?? 0, 0, 5) < s.MinRating;

            if (yOut) yearOut++;
            if (qOut) qualityOut++;
            if (rOut) ratingOut++;
            if (yOut || qOut || rOut)
            {
                a.Status = AssetStatus.Filtered;
                a.ErrorMessage = null;
                filtered++;
            }
        }

        if (hasYear)
            ctx.Add(LogEntry.Info($"発売年フィルタ {s.FilterStartYear?.ToString() ?? ""}〜{s.FilterEndYear?.ToString() ?? ""}: 対象外 {yearOut:N0} 曲"));
        if (hasQuality)
            ctx.Add(LogEntry.Info($"音質フィルタ {QualityFilterLabel(s.QualityFilter)}: 対象外 {qualityOut:N0} 曲"));
        if (hasRating)
            ctx.Add(LogEntry.Info($"レーティングフィルタ ★{s.MinRating} 以上: 対象外 {ratingOut:N0} 曲"));
        ctx.Add(LogEntry.Info($"絞り込みの結果: 対象 {ctx.Assets.Count - filtered:N0} 曲 / 対象外 {filtered:N0} 曲"));
        return filtered;
    }

    private static void WarnAboutNameCollisions(RunContext ctx, List<TrackAsset> active)
    {
        var collisions = active
            .Where(a => a.Status != AssetStatus.Duplicate && a.OutputPath != null)
            .GroupBy(a => a.OutputPath!, PathUtil.Comparer)
            .Where(g => g.Count() > 1)
            .ToList();
        if (collisions.Count == 0) return;

        int files = collisions.Sum(g => g.Count() - 1);
        ctx.Add(LogEntry.Warn($"同じ出力先になる曲が {files:N0} 件あります（中身が違うため、_001 のような連番を付けて保存します）。"));
        foreach (var g in collisions.Take(5))
            ctx.Add(LogEntry.Info($"  例: {Path.GetFileName(g.Key)} ← {string.Join(", ", g.Select(a => a.SourcePath).Take(3))}"));
    }

    private static void WarnAboutCueRename(RunContext ctx, List<TrackAsset> active)
    {
        if (string.IsNullOrWhiteSpace(ctx.Settings.FileNameTemplate)) return;
        int cueFolders = active
            .Where(a => a.AlbumCompanions.Any(c => c.Kind == CompanionKind.CueSheet))
            .Select(a => Path.GetDirectoryName(a.SourcePath) ?? "")
            .Distinct(PathUtil.Comparer)
            .Count();
        if (cueFolders > 0)
        {
            ctx.Add(LogEntry.Warn($"CUE シート（.cue）を含むアルバムが {cueFolders:N0} 件あります。ファイル名を変更した曲は、整理先の CUE の FILE 参照を新しい名前に合わせます（元の CUE は「元に戻す」で元どおりになります）。"));
        }
    }

    /// <summary>
    /// その場整理（入力と出力が同じフォルダ）で、CUE の FILE 参照をリネーム後の曲名に書き換える。
    /// 元の内容はデータフォルダへ退避してジャーナルに残し、「元に戻す」で書き換え前に戻せるようにする。
    /// （取り消しは新しい順なので、書き換えた CUE の削除 → 退避した元の CUE を戻す、の順になる）
    /// </summary>
    private async Task RewriteCueInPlaceAsync(RunContext ctx, string cuePath, IReadOnlyDictionary<string, string> renamedMap, CancellationToken ct)
    {
        string? backup = null;
        bool journaled = false;
        try
        {
            var backupDir = Path.Combine(AppPaths.DataDirectory, "cue-backup", ctx.RunId);
            Directory.CreateDirectory(backupDir);
            backup = Path.Combine(backupDir, $"{Guid.NewGuid():N}_{Path.GetFileName(cuePath)}");
            File.Copy(cuePath, backup);
            var originalHash = await FileHasher.ComputeFullAsync(backup, ct).ConfigureAwait(false);

            var updatedRefs = CueSheetUpdater.RewriteFileReferences(cuePath, renamedMap);
            if (updatedRefs == 0)
            {
                File.Delete(backup);
                return;
            }
            var newHash = await FileHasher.ComputeFullAsync(cuePath, ct).ConfigureAwait(false);
            _journal.Record(ctx.RunId, OperationKind.Move, cuePath, backup, originalHash, new FileInfo(backup).Length);
            _journal.Record(ctx.RunId, OperationKind.Create, "(CUE の FILE 参照を更新)", cuePath, newHash, new FileInfo(cuePath).Length);
            journaled = true;
            ctx.Add(LogEntry.Info($"CUE シートの FILE 参照をリネーム後の曲名へ自動更新しました（{updatedRefs} 件）: {Path.GetFileName(cuePath)}"));
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ctx.Add(LogEntry.Warn($"CUE シートの FILE 参照を更新できませんでした（元のまま残しました）: {cuePath} - {ex.Message}"));
        }
        finally
        {
            // 途中で失敗・中断したら、書きかけの CUE を退避した元の内容に戻す
            if (!journaled && backup != null && File.Exists(backup))
            {
                try { File.Copy(backup, cuePath, overwrite: true); File.Delete(backup); } catch { }
            }
        }
    }

    private static void LogDryRun(RunContext ctx, List<TrackAsset> active)
    {
        var s = ctx.Settings;
        ctx.Add(LogEntry.Info("DRY_RUN: ファイルは一切変更しません。以下は実行した場合の予定です。"));
        foreach (var a in active)
        {
            if (a.Status == AssetStatus.Error) continue;
            if (a.Status == AssetStatus.Duplicate)
            {
                var dest = string.IsNullOrWhiteSpace(s.TrashDirectory) ? "そのまま残す" : $"{s.TrashDirectory} へ退避";
                ctx.PerFile(LogEntry.Info($"[予定] 重複: {a.SourcePath} → {dest}"));
                continue;
            }
            var suffix = new List<string>();
            if (s.IncludeLyricsSidecars && a.TrackSidecars.Count > 0)
                suffix.Add($"歌詞+{a.TrackSidecars.Count}");
            else if (s.ExportEmbeddedLyrics && a.Metadata?.HasEmbeddedLyrics == true)
                suffix.Add(a.Metadata.HasSyncedLyrics ? "埋込歌詞→.lrc" : "埋込歌詞→.txt");

            var note = suffix.Count > 0 ? $"  ({string.Join(", ", suffix)})" : "";
            ctx.PerFile(LogEntry.Info($"[予定] {a.SourcePath} → {a.OutputPath}{note}"));
        }

        // アルバム付属・ジャケット書き出し予定もサマリで案内
        if (s.IncludeAlbumCompanions)
        {
            var bySrcDir = ctx.Assets.GroupBy(a => Path.GetDirectoryName(a.SourcePath) ?? "", PathUtil.Comparer);
            int plannedCompanions = 0;
            foreach (var g in bySrcDir)
            {
                var comps = g.SelectMany(a => a.AlbumCompanions).Select(c => c.FullPath).Distinct(PathUtil.Comparer).ToList();
                if (comps.Count == 0) continue;
                var destDirs = g.Where(a => a.Status is not AssetStatus.Duplicate and not AssetStatus.Filtered and not AssetStatus.Error && a.OutputPath != null)
                    .Select(a => Path.GetDirectoryName(a.OutputPath!) ?? "")
                    .Where(d => !string.IsNullOrEmpty(d))
                    .Distinct(PathUtil.Comparer)
                    .ToList();
                if (destDirs.Count == 1) plannedCompanions += comps.Count;
                else if (destDirs.Count > 1)
                    ctx.Add(LogEntry.Warn($"[予定] フォルダ内の曲が複数のアルバム先（{destDirs.Count} 箇所）に分かれるため、フォルダ単位の付属ファイル {comps.Count} 件はスキップします: {g.Key}"));
            }
            if (plannedCompanions > 0)
                ctx.Add(LogEntry.Info($"[予定] アルバム付属ファイル（ジャケット / CUE / LOG / ブックレット等） {plannedCompanions:N0} 件を整理先アルバムフォルダへ配置します。"));
        }

        if (s.ExportEmbeddedCoverArt)
        {
            var destGroups = active
                .Where(a => a.Status is not AssetStatus.Duplicate and not AssetStatus.Error && a.OutputPath != null)
                .GroupBy(a => Path.GetDirectoryName(a.OutputPath!) ?? "", PathUtil.Comparer)
                .ToList();

            int plannedArtExports = 0;
            foreach (var g in destGroups)
            {
                bool hasExternalFront = g.Any(a => a.AlbumCompanions.Any(c => c.Kind == CompanionKind.Artwork && AudioFormats.IsFrontCoverFileName(c.FileName)));
                if (!hasExternalFront && g.Any(a => a.Metadata?.HasEmbeddedArt == true))
                    plannedArtExports++;
            }
            if (plannedArtExports > 0)
                ctx.Add(LogEntry.Info($"[予定] 外部ジャケットのない {plannedArtExports:N0} アルバムに埋め込みジャケットを {SanitizeCoverBase(s.CoverArtBaseName)}.* として書き出します。"));
        }
    }

    /// <summary>空き容量の確認用に、書き込む予定のファイルを並べる</summary>
    private static IEnumerable<PlannedTransfer> PlanTransfers(List<TrackAsset> targets, AppSettings s, bool move)
    {
        foreach (var a in targets)
        {
            if (a.Status != AssetStatus.Duplicate)
                yield return new PlannedTransfer(a.SourcePath, a.OutputPath!, a.FileSize, move);
            else if (!string.IsNullOrWhiteSpace(s.TrashDirectory))
                yield return new PlannedTransfer(a.SourcePath, Path.Combine(s.TrashDirectory, a.FileName), a.FileSize, Move: true);
        }
        if (!s.IncludeAlbumCompanions) yield break;
        var companions = targets
            .Where(a => a.Status != AssetStatus.Duplicate)
            .SelectMany(a => a.AlbumCompanions.Select(c => (File: c, Dir: Path.GetDirectoryName(a.OutputPath!)!)))
            .DistinctBy(x => (x.File.FullPath, x.Dir));
        foreach (var (file, dir) in companions)
            yield return new PlannedTransfer(file.FullPath, Path.Combine(dir, file.FileName), file.FileSize, move);
    }

    private async Task<int> TransferAsync(RunContext ctx, List<TrackAsset> active, CancellationToken ct)
    {
        var s = ctx.Settings;
        bool move = s.Mode == OperationMode.Move;
        var kind = move ? OperationKind.Move : OperationKind.Copy;
        var targets = active.Where(a => a.Status != AssetStatus.Error).ToList();
        int done = 0, trashed = 0;
        long processedBytes = 0;
        int workers = Math.Clamp(s.MaxDegreeOfParallelism, 1, 8);

        DiskSpace.EnsureEnough(PlanTransfers(targets, s, move));

        ctx.Add(LogEntry.Info($"{ModeLabel(s.Mode)} を開始します（{targets.Count:N0} 曲、同時 {workers} 件、コピー検証: {(s.VerifyCopies ? "あり" : "なし")}）"));

        var groups = targets
            .Select((a, index) => (a, index))
            .GroupBy(x => DestinationKey(x.a, s), PathUtil.Comparer)
            .OrderBy(g => g.Min(x => x.index))
            .Select(g => g.OrderBy(x => x.index).Select(x => x.a).ToList())
            .ToList();

        var movedSourceDirs = move && s.CleanEmptySourceFolders
            ? new ConcurrentDictionary<string, byte>(PathUtil.Comparer)
            : null;

        // 1. 楽曲ファイル ＋ トラック単位サイドカー（歌詞） ＋ 埋め込み歌詞書き出し
        await Parallel.ForEachAsync(groups,
            new ParallelOptions { MaxDegreeOfParallelism = workers, CancellationToken = ct },
            async (group, token) =>
            {
                foreach (var a in group)
                {
                    token.ThrowIfCancellationRequested();
                    ctx.Report(RunPhase.Transferring, targets.Count, Volatile.Read(ref done), a.FileName,
                        $"{ModeLabel(s.Mode)}中... {Volatile.Read(ref done):N0}/{targets.Count:N0}",
                        processedBytes: Volatile.Read(ref processedBytes));
                    var (wasTrashed, transferredBytes) = await TransferOneAsync(ctx, a, move, kind, token).ConfigureAwait(false);
                    if (wasTrashed) Interlocked.Increment(ref trashed);
                    if (transferredBytes > 0) Interlocked.Add(ref processedBytes, transferredBytes);
                    if (movedSourceDirs != null && (a.Status == AssetStatus.Processed || wasTrashed))
                    {
                        var dir = Path.GetDirectoryName(a.SourcePath);
                        if (!string.IsNullOrEmpty(dir)) movedSourceDirs[dir] = 0;
                    }
                    Interlocked.Increment(ref done);
                }
            }).ConfigureAwait(false);

        // 2. アルバムフォルダ付属ファイル（ジャケット・CUE・リッピングログ・ブックレット・プレイリスト）
        if (s.IncludeAlbumCompanions)
            await TransferAlbumCompanionsAsync(ctx, active, move, kind, ct).ConfigureAwait(false);

        // 3. 埋め込みジャケットをアルバムフォルダに cover.jpg / folder.jpg 等として書き出す
        if (s.ExportEmbeddedCoverArt)
            await ExportEmbeddedCoverArtAsync(ctx, active, ct).ConfigureAwait(false);

        // 4. MOVE 後に空になった入力側のサブフォルダを片付ける（アルバム付属ファイルの移動後に実行！）
        if (movedSourceDirs != null && movedSourceDirs.Count > 0)
        {
            foreach (var dir in movedSourceDirs.Keys.OrderByDescending(d => d.Length))
                PathUtil.DeleteEmptyParents(dir, s.InputDirectory);
            ctx.Add(LogEntry.Info("移動後に空になった入力側のサブフォルダを片付けました。"));
        }

        ctx.Report(RunPhase.Transferring, targets.Count, done, "", $"{ModeLabel(s.Mode)} 完了", force: true, processedBytes: processedBytes);
        return trashed;
    }

    private async Task<(bool Trashed, long TransferredBytes)> TransferOneAsync(
        RunContext ctx, TrackAsset a, bool move, OperationKind kind, CancellationToken ct)
    {
        var s = ctx.Settings;
        try
        {
            if (a.Status == AssetStatus.Duplicate)
            {
                if (string.IsNullOrWhiteSpace(s.TrashDirectory))
                {
                    a.OutputPath = null;
                    ctx.PerFile(LogEntry.Info($"重複のため残しました: {a.SourcePath}"));
                    return (false, 0);
                }
                var t = await _fileOperator.MoveToTrashAsync(a.SourcePath, s.TrashDirectory, ct).ConfigureAwait(false);
                _journal.Record(ctx.RunId, OperationKind.Trash, a.SourcePath, t.Path, t.Hash, a.FileSize);
                await MoveTrackSidecarsToTrashAsync(ctx, a, ct).ConfigureAwait(false);
                a.OutputPath = t.Path;
                ctx.PerFile(LogEntry.Info($"重複を退避: {a.SourcePath} → {t.Path}"));
                return (true, a.FileSize);
            }

            var r = move
                ? await _fileOperator.MoveAsync(a.SourcePath, a.OutputPath!, s.VerifyCopies, a.FullHash, ct, fastCrossVolume: s.FastDirectMove).ConfigureAwait(false)
                : await _fileOperator.CopyAsync(a.SourcePath, a.OutputPath!, s.VerifyCopies, a.FullHash, ct).ConfigureAwait(false);

            a.FullHash ??= r.Hash;
            if (r.Outcome == FileOpOutcome.AlreadyExists)
            {
                a.Status = AssetStatus.Skipped;
                a.OutputPath = r.Path;
                // 再実行時でも、不足している歌詞ファイルがあれば安全に補完できるようにする
                if (s.IncludeLyricsSidecars && a.TrackSidecars.Count > 0)
                    await TransferTrackSidecarsAsync(ctx, a, r.Path, move: false, OperationKind.Copy, ct).ConfigureAwait(false);
                if (s.ExportEmbeddedLyrics)
                    await TryExportEmbeddedLyricsAsync(ctx, a, r.Path, ct).ConfigureAwait(false);
                ctx.PerFile(LogEntry.Info($"スキップ（保存先に同じ曲があります）: {a.SourcePath}"));
                return (false, 0);
            }

            _journal.Record(ctx.RunId, kind, a.SourcePath, r.Path, r.Hash, a.FileSize);
            a.OutputPath = r.Path;
            a.Status = AssetStatus.Processed;
            a.ProcessedAt = DateTime.Now;

            bool transferredExternalLyrics = false;
            if (s.IncludeLyricsSidecars && a.TrackSidecars.Count > 0)
                transferredExternalLyrics = await TransferTrackSidecarsAsync(ctx, a, r.Path, move, kind, ct).ConfigureAwait(false);

            if (s.ExportEmbeddedLyrics && !transferredExternalLyrics)
                await TryExportEmbeddedLyricsAsync(ctx, a, r.Path, ct).ConfigureAwait(false);

            ctx.PerFile(LogEntry.Ok($"{a.SourcePath} → {r.Path}"));
            return (false, a.FileSize);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            a.Status = AssetStatus.Error;
            a.ErrorMessage = ex.Message;
            ctx.Add(LogEntry.Error($"{ModeLabel(s.Mode)}できませんでした: {a.SourcePath} - {ex.Message}"));
        }
        return (false, 0);
    }

    private async Task<bool> TransferTrackSidecarsAsync(
        RunContext ctx, TrackAsset a, string mainDest, bool move, OperationKind kind, CancellationToken ct)
    {
        bool anyLyrics = false;
        foreach (var sc in a.TrackSidecars)
        {
            if (!File.Exists(sc.FullPath)) continue;
            try
            {
                var dest = TrackSidecarDestination(sc.FullPath, a.SourcePath, mainDest);
                if (PathUtil.PathEquals(sc.FullPath, dest))
                {
                    if (sc.Kind == CompanionKind.Lyrics) anyLyrics = true;
                    continue;
                }
                var size = new FileInfo(sc.FullPath).Length;
                var r = move
                    ? await _fileOperator.MoveAsync(sc.FullPath, dest, verify: !ctx.Settings.FastDirectMove, null, ct, fastCrossVolume: ctx.Settings.FastDirectMove).ConfigureAwait(false)
                    : await _fileOperator.CopyAsync(sc.FullPath, dest, verify: ctx.Settings.VerifyCopies, null, ct).ConfigureAwait(false);
                if (r.Outcome == FileOpOutcome.Done)
                {
                    _journal.Record(ctx.RunId, kind, sc.FullPath, r.Path, r.Hash, size);
                    Interlocked.Increment(ref ctx.TransferredLyrics);
                }
                if (sc.Kind == CompanionKind.Lyrics) anyLyrics = true;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                ctx.Add(LogEntry.Warn($"歌詞サイドカーを{(move ? "移動" : "コピー")}できませんでした: {sc.FullPath} - {ex.Message}"));
            }
        }
        return anyLyrics;
    }

    private async Task MoveTrackSidecarsToTrashAsync(RunContext ctx, TrackAsset a, CancellationToken ct)
    {
        foreach (var sc in a.TrackSidecars)
        {
            if (!File.Exists(sc.FullPath)) continue;
            try
            {
                var size = new FileInfo(sc.FullPath).Length;
                var r = await _fileOperator.MoveToTrashAsync(sc.FullPath, ctx.Settings.TrashDirectory, ct).ConfigureAwait(false);
                _journal.Record(ctx.RunId, OperationKind.Trash, sc.FullPath, r.Path, r.Hash, size);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                ctx.Add(LogEntry.Warn($"歌詞サイドカーを退避できませんでした: {sc.FullPath} - {ex.Message}"));
            }
        }
    }

    private async Task TryExportEmbeddedLyricsAsync(RunContext ctx, TrackAsset a, string destAudioPath, CancellationToken ct)
    {
        if (a.Metadata?.HasEmbeddedLyrics != true) return;
        var destDir = Path.GetDirectoryName(destAudioPath);
        if (string.IsNullOrEmpty(destDir)) return;

        // 既に外部歌詞ファイル（.lrc / .txt / .srt / .vtt / .krc）が整理先にある場合は生成しない
        var stem = Path.GetFileNameWithoutExtension(destAudioPath);
        foreach (var ext in new[] { ".lrc", ".txt", ".srt", ".vtt", ".krc" })
        {
            if (File.Exists(Path.Combine(destDir, stem + ext))) return;
        }

        var readPath = File.Exists(destAudioPath) ? destAudioPath : a.SourcePath;
        var extracted = _metadataExtractor.TryExtractLyrics(readPath);
        if (extracted == null || string.IsNullOrWhiteSpace(extracted.Text)) return;

        var targetExt = extracted.IsSynced ? ".lrc" : ".txt";
        var targetPath = Path.Combine(destDir, stem + targetExt);
        try
        {
            var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(extracted.Text);
            var r = await _fileOperator.WriteNewFileAsync(bytes, targetPath, ctx.Settings.VerifyCopies,
                skipIfDestinationExists: true, ct).ConfigureAwait(false);
            if (r.Outcome == FileOpOutcome.Done)
            {
                _journal.Record(ctx.RunId, OperationKind.Create, readPath, r.Path, r.Hash, bytes.LongLength);
                Interlocked.Increment(ref ctx.ExportedLyrics);
                ctx.PerFile(LogEntry.Info($"埋め込み歌詞を書き出しました: {r.Path}"));
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            ctx.Add(LogEntry.Warn($"埋め込み歌詞を書き出せませんでした: {targetPath} - {ex.Message}"));
        }
    }

    /// <summary>
    /// 元アルバムフォルダ内の付属ファイル（ジャケット写真・CUE・リッピングログ・ブックレット・プレイリスト）を
    /// 整理先のアルバムフォルダへ安全に配置する。
    /// </summary>
    private async Task TransferAlbumCompanionsAsync(
        RunContext ctx, List<TrackAsset> active, bool move, OperationKind kind, CancellationToken ct)
    {
        var s = ctx.Settings;
        var allBySourceDir = ctx.Assets
            .GroupBy(a => Path.GetDirectoryName(a.SourcePath) ?? "", PathUtil.Comparer)
            .ToDictionary(g => g.Key, g => g.ToList(), PathUtil.Comparer);

        var coverBase = SanitizeCoverBase(s.CoverArtBaseName);

        foreach (var (sourceDir, allInDir) in allBySourceDir)
        {
            ct.ThrowIfCancellationRequested();
            var companions = allInDir
                .SelectMany(a => a.AlbumCompanions)
                .GroupBy(c => c.FullPath, PathUtil.Comparer)
                .Select(g => g.First())
                .ToList();
            if (companions.Count == 0) continue;

            var transferred = allInDir
                .Where(a => a.Status is AssetStatus.Processed or AssetStatus.Skipped && a.OutputPath != null)
                .ToList();
            if (transferred.Count == 0) continue;

            var destDirs = transferred
                .Select(a => Path.GetDirectoryName(a.OutputPath!) ?? "")
                .Where(d => !string.IsNullOrEmpty(d))
                .Distinct(PathUtil.Comparer)
                .ToList();

            if (destDirs.Count > 1)
            {
                ctx.Add(LogEntry.Warn($"フォルダ内の曲が複数のアルバム先（{destDirs.Count} 箇所）に分かれるため、フォルダ単位の付属ファイル {companions.Count} 件は移動/コピーせず元の場所に残しました: {sourceDir}"));
                continue;
            }

            var destDir = destDirs[0];
            bool sameFolder = PathUtil.PathEquals(sourceDir, destDir);

            // MOVE モードでも、元フォルダに除外・エラー・未処理曲が残っている場合は付属ファイルを消さずにコピーに留める
            bool canSafelyMove = move && !sameFolder && allInDir.All(a =>
                a.Status == AssetStatus.Processed
                || (a.Status == AssetStatus.Duplicate && !string.IsNullOrWhiteSpace(s.TrashDirectory)));

            // リネームされた曲があれば、整理先 .cue 内の FILE "..." 参照も自動で追従させる
            var renamedMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tr in transferred)
            {
                if (tr.OutputPath == null) continue;
                var oldName = Path.GetFileName(tr.SourcePath);
                var newName = Path.GetFileName(tr.OutputPath);
                if (!string.Equals(oldName, newName, StringComparison.Ordinal))
                    renamedMap[oldName] = newName;
            }

            string? bestPlacedCover = null;
            foreach (var comp in companions)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(comp.FullPath)) continue;

                // CUE シートの FILE 参照をリネーム後の曲名へ合わせる必要があるか
                bool cueNeedsRewrite = comp.Kind == CompanionKind.CueSheet && renamedMap.Count > 0
                    && CueSheetUpdater.CountRewritableReferences(comp.FullPath, renamedMap) > 0;

                if (sameFolder)
                {
                    if (cueNeedsRewrite)
                        await RewriteCueInPlaceAsync(ctx, comp.FullPath, renamedMap, ct).ConfigureAwait(false);
                    if (comp.Kind == CompanionKind.Artwork
                        && (AudioFormats.IsFrontCoverFileName(comp.FileName) || bestPlacedCover == null))
                        bestPlacedCover = comp.FullPath;
                    continue;
                }

                var destPath = Path.Combine(destDir, comp.FileName);
                try
                {
                    var size = new FileInfo(comp.FullPath).Length;
                    // 書き換える CUE は MOVE でもコピーにする（元の CUE を残し、「元に戻す」で元どおりにできるように）
                    bool moveThis = canSafelyMove && !cueNeedsRewrite;
                    var r = moveThis
                        ? await _fileOperator.MoveAsync(comp.FullPath, destPath, s.VerifyCopies, null, ct, fastCrossVolume: s.FastDirectMove).ConfigureAwait(false)
                        : await _fileOperator.CopyAsync(comp.FullPath, destPath, s.VerifyCopies, null, ct).ConfigureAwait(false);
                    if (r.Outcome == FileOpOutcome.Done)
                    {
                        string? recordedHash = r.Hash;
                        long recordedSize = size;
                        if (cueNeedsRewrite)
                        {
                            var updatedRefs = CueSheetUpdater.RewriteFileReferences(r.Path, renamedMap);
                            if (updatedRefs > 0)
                            {
                                recordedSize = new FileInfo(r.Path).Length;
                                recordedHash = await FileHasher.ComputeFullAsync(r.Path, ct).ConfigureAwait(false);
                                ctx.Add(LogEntry.Info($"CUE シートの FILE 参照をリネーム後の曲名へ自動更新しました（{updatedRefs} 件）: {r.Path}"));
                            }
                        }
                        _journal.Record(ctx.RunId, moveThis ? OperationKind.Move : OperationKind.Copy, comp.FullPath, r.Path, recordedHash, recordedSize);
                        Interlocked.Increment(ref ctx.TransferredAlbumCompanions);
                    }
                    if (comp.Kind == CompanionKind.Artwork)
                    {
                        if (AudioFormats.IsFrontCoverFileName(comp.FileName) || bestPlacedCover == null)
                            bestPlacedCover = r.Path;
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    ctx.Add(LogEntry.Warn($"アルバム付属ファイルを{(canSafelyMove ? "移動" : "コピー")}できませんでした: {comp.FullPath} - {ex.Message}"));
                }
            }

            // 外部ジャケットを標準名（cover.jpg / folder.jpg 等）でも置きたい場合
            if (s.StandardizeCoverFileName && bestPlacedCover != null && File.Exists(bestPlacedCover))
            {
                if (!HasNamedCoverInDirectory(destDir, coverBase))
                {
                    var stdDest = Path.Combine(destDir, coverBase + Path.GetExtension(bestPlacedCover).ToLowerInvariant());
                    try
                    {
                        var size = new FileInfo(bestPlacedCover).Length;
                        var r = await _fileOperator.CopyAsync(bestPlacedCover, stdDest, s.VerifyCopies, null, ct).ConfigureAwait(false);
                        if (r.Outcome == FileOpOutcome.Done)
                        {
                            _journal.Record(ctx.RunId, OperationKind.Copy, bestPlacedCover, r.Path, r.Hash, size);
                            Interlocked.Increment(ref ctx.TransferredAlbumCompanions);
                            ctx.PerFile(LogEntry.Info($"ジャケットを標準名で配置しました: {r.Path}"));
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        ctx.Add(LogEntry.Warn($"標準名ジャケットを作成できませんでした: {stdDest} - {ex.Message}"));
                    }
                }
            }
        }
    }

    /// <summary>
    /// 整理先アルバムフォルダに外部ジャケット写真がない場合、
    /// 楽曲の埋め込みジャケットを cover.jpg / folder.jpg 等として同じフォルダへ自動書き出しする。
    /// </summary>
    private async Task ExportEmbeddedCoverArtAsync(RunContext ctx, List<TrackAsset> active, CancellationToken ct)
    {
        var s = ctx.Settings;
        var coverBase = SanitizeCoverBase(s.CoverArtBaseName);

        var byDestDir = active
            .Where(a => a.Status is AssetStatus.Processed or AssetStatus.Skipped && a.OutputPath != null)
            .GroupBy(a => Path.GetDirectoryName(a.OutputPath!) ?? "", PathUtil.Comparer);

        foreach (var group in byDestDir)
        {
            ct.ThrowIfCancellationRequested();
            var destDir = group.Key;
            if (string.IsNullOrEmpty(destDir) || !Directory.Exists(destDir)) continue;

            // 既に指定標準名または定番フロントジャケットが存在する場合は書き出さない
            if (HasNamedCoverInDirectory(destDir, coverBase) || HasAnyFrontCoverInDirectory(destDir))
                continue;

            var candidate = group.FirstOrDefault(a => a.Metadata?.HasEmbeddedArt == true);
            if (candidate == null) continue;

            var readPath = candidate.OutputPath != null && File.Exists(candidate.OutputPath)
                ? candidate.OutputPath
                : candidate.SourcePath;

            var art = _metadataExtractor.TryExtractCoverArt(readPath);
            if (art == null || art.Data.Length == 0) continue;

            var coverDest = Path.Combine(destDir, coverBase + art.Extension);
            try
            {
                var r = await _fileOperator.WriteNewFileAsync(art.Data, coverDest, s.VerifyCopies,
                    skipIfDestinationExists: true, ct).ConfigureAwait(false);
                if (r.Outcome == FileOpOutcome.Done)
                {
                    _journal.Record(ctx.RunId, OperationKind.Create, readPath, r.Path, r.Hash, art.Data.LongLength);
                    Interlocked.Increment(ref ctx.ExportedCoverArt);
                    ctx.PerFile(LogEntry.Info($"埋め込みジャケットを書き出しました: {r.Path}"));
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                ctx.Add(LogEntry.Warn($"埋め込みジャケットを書き出せませんでした: {coverDest} - {ex.Message}"));
            }
        }
    }

    private static bool HasNamedCoverInDirectory(string dir, string baseName)
    {
        foreach (var ext in new[] { ".jpg", ".jpeg", ".png", ".webp", ".bmp" })
            if (File.Exists(Path.Combine(dir, baseName + ext))) return true;
        return false;
    }

    private static bool HasAnyFrontCoverInDirectory(string dir)
    {
        try
        {
            return Directory.EnumerateFiles(dir).Any(f => AudioFormats.IsFrontCoverFileName(Path.GetFileName(f)));
        }
        catch
        {
            return false;
        }
    }

    internal static string SanitizeCoverBase(string? coverBaseName)
    {
        var clean = Normalizer.SanitizeLiteralSegment(string.IsNullOrWhiteSpace(coverBaseName) ? "cover" : coverBaseName);
        return clean == "Unknown" ? "cover" : clean;
    }

    private static string DestinationKey(TrackAsset a, AppSettings s)
    {
        if (a.Status == AssetStatus.Duplicate)
            return string.IsNullOrWhiteSpace(s.TrashDirectory)
                ? "keep:" + a.SourcePath
                : Path.Combine(s.TrashDirectory, a.FileName);
        return a.OutputPath ?? a.SourcePath;
    }

    /// <summary>本体の出力先名に合わせた歌詞サイドカーのパス（01_Song.lrc / 01_Song.flac.lrc の両形式に対応）</summary>
    internal static string TrackSidecarDestination(string sidecarPath, string sourcePath, string mainDest)
    {
        var sidecarName = Path.GetFileName(sidecarPath);
        var sidecarExt = Path.GetExtension(sidecarName);
        if (sidecarName.Equals(Path.GetFileName(sourcePath) + sidecarExt, StringComparison.OrdinalIgnoreCase))
            return mainDest + sidecarExt;
        return Path.ChangeExtension(mainDest, sidecarExt);
    }

    public static string ModeLabel(OperationMode mode) => mode switch
    {
        OperationMode.DryRun => "DRY_RUN",
        OperationMode.Copy   => "コピー",
        OperationMode.Move   => "移動",
        _ => mode.ToString(),
    };

    public static string QualityFilterLabel(AudioQualityFilter filter) => filter switch
    {
        AudioQualityFilter.LosslessAndAbove => "ロスレス以上（DSD / ハイレゾ / ロスレス）",
        AudioQualityFilter.HiResAndAbove    => "ハイレゾ以上（DSD / ハイレゾ）",
        AudioQualityFilter.DsdOnly          => "DSD のみ",
        AudioQualityFilter.LossyOnly        => "ロッシーのみ",
        _ => "すべての音質",
    };

    public static string FormatElapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}時間{t.Minutes}分"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}分{t.Seconds}秒"
        : $"{t.TotalSeconds:F1}秒";
}
