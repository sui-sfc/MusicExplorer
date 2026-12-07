using System.Text;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Services;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Application;

/// <summary>トラック単位のクレジット補完プレビュー 1 行</summary>
public sealed class CreditMatchPreview
{
    public LibraryTrack LocalTrack            { get; init; } = null!;
    public OnlineTrackCredit? MatchedCredit   { get; init; }
    public OnlineReleaseCandidate Release     { get; init; } = null!;
    public TagPatch ProposedPatch             { get; init; } = new();
    public string ChangesSummary              { get; init; } = string.Empty;
    public bool HasChanges                    { get; init; }
}

/// <summary>
/// オンラインクレジット取得（MusicBrainz / VocaDB / テキスト貼り付け）・
/// 安全なタグ一括書き込み（Undo 対応・DB 即時同期）・
/// 歌詞自動ダウンロード（LRCLIB）を統括するアプリケーションサービス。
/// </summary>
public sealed class MetadataEnrichmentService
{
    private readonly ITagWriter _tagWriter;
    private readonly TagHistoryRepository _tagHistory;
    private readonly IAssetRepository _assetRepository;
    private readonly INormalizer _normalizer;
    private readonly OperationJournal? _journal;
    private readonly IFileOperator _fileOperator;

    public MetadataEnrichmentService(
        ITagWriter tagWriter,
        TagHistoryRepository tagHistory,
        IAssetRepository assetRepository,
        INormalizer normalizer,
        OperationJournal? journal = null,
        IFileOperator? fileOperator = null)
    {
        _tagWriter = tagWriter;
        _tagHistory = tagHistory;
        _assetRepository = assetRepository;
        _normalizer = normalizer;
        _journal = journal;
        _fileOperator = fileOperator ?? new FileOperator();
    }

    /// <summary>
    /// オンライン取得（または貼り付け解析）したリリース候補をローカルのアルバム曲一覧へ照合し、
    /// 書き込み前の差分プレビューを生成する。
    /// </summary>
    public static IReadOnlyList<CreditMatchPreview> BuildCreditPreview(
        IReadOnlyList<LibraryTrack> albumTracks,
        OnlineReleaseCandidate release,
        bool onlyFillEmpty = true,
        bool includeTitleAndArtist = false,
        bool includeAlbumArtist = false)
    {
        var orderedLocal = albumTracks
            .OrderBy(t => t.Asset.Metadata?.DiscNumber ?? 1)
            .ThenBy(t => t.Asset.Metadata?.TrackNumber ?? int.MaxValue)
            .ThenBy(t => t.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var previews = new List<CreditMatchPreview>(orderedLocal.Count);
        for (int i = 0; i < orderedLocal.Count; i++)
        {
            var local = orderedLocal[i];
            var m = local.Asset.Metadata;
            int disc = m?.DiscNumber ?? 1;
            int trackNo = m?.TrackNumber ?? (i + 1);

            var credit = MatchTrack(release.Tracks, disc, trackNo, local.Title, i);
            var patch = new TagPatch
            {
                Title         = includeTitleAndArtist ? credit?.Title : null,
                Artist        = includeTitleAndArtist ? credit?.Artist : null,
                AlbumArtist   = includeAlbumArtist ? release.AlbumArtist : null,
                Year          = release.Year,
                Composer      = credit?.Composer,
                Arranger      = credit?.Arranger,
                Lyricist      = credit?.Lyricist,
                Conductor     = credit?.Conductor,
                Label         = release.Label,
                CatalogNumber = release.CatalogNumber,
            };

            var diffs = DescribeChanges(m, patch, onlyFillEmpty);
            previews.Add(new CreditMatchPreview
            {
                LocalTrack     = local,
                MatchedCredit  = credit,
                Release        = release,
                ProposedPatch  = patch,
                ChangesSummary = diffs.Count > 0 ? string.Join(" / ", diffs) : "（変更なし）",
                HasChanges     = diffs.Count > 0,
            });
        }

        return previews;
    }

    /// <summary>
    /// 複数のトラックへ TagPatch を一括適用する。
    /// 書き込み前のタグを TagHistoryRepository へ保存して Undo 可能にし、SQLite の資産キャッシュも即時更新する。
    /// </summary>
    public Task<TagApplyResult> ApplyPatchesAsync(
        IReadOnlyList<(TrackAsset Asset, string CurrentPath, TagPatch Patch)> targets,
        string summary,
        bool onlyFillEmpty = false,
        IProgress<(int Done, int Total, string FileName)>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            using var reservation = FileAccessGate.Shared.Reserve(summary, FileAccessKind.Write, targets.Select(t => t.CurrentPath));
            var batchId = Guid.NewGuid().ToString("N");
            var messages = new List<string>();
            int updated = 0, skipped = 0, failed = 0;
            var updatedAssets = new List<TrackAsset>();

            for (int i = 0; i < targets.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var (asset, path, patch) = targets[i];
                progress?.Report((i, targets.Count, Path.GetFileName(path)));

                if (!File.Exists(path))
                {
                    skipped++;
                    messages.Add($"スキップ（ファイル不在）: {path}");
                    continue;
                }

                try
                {
                    var before = _tagWriter.ReadSnapshot(path);
                    bool didChange = _tagWriter.ApplyPatch(path, patch, onlyFillEmpty);
                    if (!didChange)
                    {
                        skipped++;
                        continue;
                    }

                    var after = _tagWriter.ReadSnapshot(path);
                    _tagHistory.Record(batchId, path, before, after, summary);

                    // SQLite の資産レコードも最新タグで即時更新
                    RefreshAssetFromDisk(asset, path);
                    updatedAssets.Add(asset);
                    updated++;
                }
                catch (Exception ex)
                {
                    failed++;
                    messages.Add($"失敗: {Path.GetFileName(path)} - {ex.Message}");
                }
            }

            if (updatedAssets.Count > 0)
                await _assetRepository.SaveAllAsync(updatedAssets, cancellationToken).ConfigureAwait(false);

            progress?.Report((targets.Count, targets.Count, "完了"));
            messages.Insert(0, $"{summary}: 更新 {updated:N0} 曲 / スキップ {skipped:N0} 曲 / 失敗 {failed:N0} 曲");
            return new TagApplyResult(batchId, updated, skipped, failed, messages);
        }, cancellationToken);

    /// <summary>直前のバッチタグ編集を Undo で元に戻し、SQLite キャッシュも再同期する</summary>
    public Task<TagUndoResult> UndoLastTagBatchAsync(CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var batchId = _tagHistory.GetLatestUndoableBatchId();
            if (string.IsNullOrWhiteSpace(batchId))
                return new TagUndoResult(null, 0, 0, ["元に戻せるタグ変更履歴がありません。"]);

            var records = _tagHistory.GetBatch(batchId);
            if (records.Count == 0)
                return new TagUndoResult(batchId, 0, 0, ["対象の変更レコードがありません。"]);
            using var reservation = FileAccessGate.Shared.Reserve("タグ変更の取り消し", FileAccessKind.Write, records.Select(r => r.FilePath));

            int restored = 0, failed = 0;
            var messages = new List<string>();
            var allAssets = await _assetRepository.LoadAllAsync(cancellationToken).ConfigureAwait(false);
            var assetByPath = new Dictionary<string, TrackAsset>(PathUtil.Comparer);
            foreach (var a in allAssets)
            {
                if (!string.IsNullOrWhiteSpace(a.OutputPath)) assetByPath[a.OutputPath!] = a;
                assetByPath[a.SourcePath] = a;
            }

            var toSave = new List<TrackAsset>();
            foreach (var rec in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (_tagWriter.RestoreSnapshot(rec.FilePath, rec.Before))
                    {
                        restored++;
                        if (assetByPath.TryGetValue(rec.FilePath, out var asset))
                        {
                            RefreshAssetFromDisk(asset, rec.FilePath);
                            toSave.Add(asset);
                        }
                    }
                    else
                    {
                        failed++;
                        messages.Add($"復元できませんでした: {rec.FilePath}");
                    }
                }
                catch (Exception ex)
                {
                    failed++;
                    messages.Add($"復元エラー: {Path.GetFileName(rec.FilePath)} - {ex.Message}");
                }
            }

            if (toSave.Count > 0)
                await _assetRepository.SaveAllAsync(toSave, cancellationToken).ConfigureAwait(false);

            _tagHistory.MarkBatchUndone(batchId);
            messages.Insert(0, $"直前のタグ編集（{records[0].Summary}）を取り消しました: 復元 {restored:N0} 曲 / 失敗 {failed:N0} 曲");
            return new TagUndoResult(batchId, restored, failed, messages);
        }, cancellationToken);

    /// <summary>アルバムジャケット画像をアルバムフォルダへ上書き禁止で保存する（Undo 対応）</summary>
    public async Task<string?> SaveAlbumCoverArtAsync(
        string albumDirectory,
        byte[] imageBytes,
        string baseName = "cover",
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(albumDirectory) || imageBytes.Length == 0) return null;
        var ext = AudioFormats.DetectImageExtension(imageBytes, null);
        var dest = Path.Combine(albumDirectory, baseName + ext);
        var res = await _fileOperator.WriteNewFileAsync(imageBytes, dest, verify: true, skipIfDestinationExists: true, cancellationToken)
            .ConfigureAwait(false);
        if (res.Outcome == FileOpOutcome.Done)
        {
            _journal?.Record(Guid.NewGuid().ToString("N"), OperationKind.Create, "(CoverArtArchive)", res.Path, res.Hash, imageBytes.LongLength);
            return res.Path;
        }
        return null;
    }

    /// <summary>
    /// 指定された曲一覧の歌詞を LRCLIB 等から自動ダウンロードし、
    /// 同期歌詞 (.lrc) 優先・なければ非同期歌詞 (.txt) を曲と同じフォルダに保存する（上書き禁止・ジャーナル記録）。
    /// </summary>
    public Task<LyricsDownloadBatchResult> DownloadLyricsBatchAsync(
        IReadOnlyList<LibraryTrack> tracks,
        ILyricsFetcher fetcher,
        bool skipIfAlreadyHasLyrics = true,
        bool preferSyncedLrc = true,
        bool alsoEmbedInAudioFile = false,
        IProgress<(int Done, int Total, string FileName)>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            using var reservation = FileAccessGate.Shared.Reserve("歌詞のダウンロード", FileAccessKind.Write, tracks.Select(t => t.CurrentPath));
            var runId = Guid.NewGuid().ToString("N");
            var results = new List<LyricsDownloadItemResult>(tracks.Count);
            int syncedCount = 0, plainCount = 0, skipped = 0, notFound = 0, failed = 0;
            var updatedAssets = new List<TrackAsset>();

            for (int i = 0; i < tracks.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var t = tracks[i];
                progress?.Report((i, tracks.Count, t.FileName));

                if (!t.Exists)
                {
                    skipped++;
                    results.Add(new LyricsDownloadItemResult(t.CurrentPath, t.Title, false, true, false, null, "ファイルが見つかりません"));
                    continue;
                }

                if (skipIfAlreadyHasLyrics && t.HasAnyLyrics)
                {
                    skipped++;
                    results.Add(new LyricsDownloadItemResult(t.CurrentPath, t.Title, false, true, false, t.LyricsFilePath, "既に歌詞あり（スキップ）"));
                    continue;
                }

                if (t.IsOffVocal)
                {
                    skipped++;
                    results.Add(new LyricsDownloadItemResult(t.CurrentPath, t.Title, false, true, false, null, "インスト / Off Vocal（スキップ）"));
                    continue;
                }

                try
                {
                    var m = t.Asset.Metadata;
                    var fetched = await fetcher.FetchAsync(
                        t.Title,
                        m?.Artist ?? t.Artist,
                        m?.Album ?? t.Album,
                        m?.DurationSeconds ?? 0,
                        cancellationToken).ConfigureAwait(false);

                    if (fetched == null || !fetched.HasLyrics)
                    {
                        notFound++;
                        results.Add(new LyricsDownloadItemResult(
                            t.CurrentPath, t.Title, false, false, false, null,
                            fetched?.IsInstrumental == true ? "インスト曲（歌詞なし）" : "見つかりませんでした"));
                        continue;
                    }

                    bool useSynced = preferSyncedLrc && !string.IsNullOrWhiteSpace(fetched.SyncedLyrics);
                    var lyricsText = useSynced ? fetched.SyncedLyrics! : (fetched.PlainLyrics ?? fetched.SyncedLyrics!);
                    var ext = useSynced ? ".lrc" : ".txt";
                    var dest = Path.Combine(Path.GetDirectoryName(t.CurrentPath)!, Path.GetFileNameWithoutExtension(t.CurrentPath) + ext);

                    var bytes = Encoding.UTF8.GetBytes(lyricsText.TrimEnd() + Environment.NewLine);
                    var writeRes = await _fileOperator.WriteNewFileAsync(bytes, dest, verify: true, skipIfDestinationExists: true, cancellationToken)
                        .ConfigureAwait(false);

                    if (writeRes.Outcome == FileOpOutcome.AlreadyExists)
                    {
                        skipped++;
                        results.Add(new LyricsDownloadItemResult(t.CurrentPath, t.Title, false, true, useSynced, writeRes.Path, "同名歌詞ファイルが既に存在"));
                        continue;
                    }

                    _journal?.Record(runId, OperationKind.Create, "(LRCLIB)", writeRes.Path, writeRes.Hash, bytes.LongLength);

                    if (alsoEmbedInAudioFile)
                    {
                        var before = _tagWriter.ReadSnapshot(t.CurrentPath);
                        if (_tagWriter.ApplyPatch(t.CurrentPath, new TagPatch
                        {
                            LyricsText = lyricsText,
                            LyricsIsSynced = useSynced,
                        }, onlyFillEmpty: true))
                        {
                            var after = _tagWriter.ReadSnapshot(t.CurrentPath);
                            _tagHistory.Record(runId, t.CurrentPath, before, after, "歌詞埋め込み (LRCLIB)");
                            RefreshAssetFromDisk(t.Asset, t.CurrentPath);
                            updatedAssets.Add(t.Asset);
                        }
                    }

                    if (useSynced) syncedCount++; else plainCount++;
                    results.Add(new LyricsDownloadItemResult(
                        t.CurrentPath, t.Title, true, false, useSynced, writeRes.Path,
                        useSynced ? $"同期歌詞 (.lrc) 保存: {Path.GetFileName(writeRes.Path)}" : $"テキスト歌詞 (.txt) 保存: {Path.GetFileName(writeRes.Path)}"));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    results.Add(new LyricsDownloadItemResult(t.CurrentPath, t.Title, false, false, false, null, $"エラー: {ex.Message}"));
                }
            }

            if (updatedAssets.Count > 0)
                await _assetRepository.SaveAllAsync(updatedAssets, cancellationToken).ConfigureAwait(false);

            progress?.Report((tracks.Count, tracks.Count, "完了"));
            return new LyricsDownloadBatchResult(runId, syncedCount, plainCount, skipped, notFound, failed, results);
        }, cancellationToken);

    /// <summary>
    /// 選択されたアルバム群の ReplayGain（EBU R128: Track Gain/Peak &amp; Album Gain/Peak）を解析してタグへ安全に書き込む（Undo 対応）。
    /// </summary>
    public Task<TagApplyResult> AnalyzeAndApplyReplayGainAsync(
        IReadOnlyList<LibraryTrack> tracks,
        ReplayGainAnalyzer analyzer,
        bool onlyMissingReplayGain = true,
        IProgress<(int Done, int Total, string FileName)>? progress = null,
        CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            using var reservation = FileAccessGate.Shared.Reserve("ReplayGain の書き込み", FileAccessKind.Write, tracks.Select(t => t.CurrentPath));
            var batchId = Guid.NewGuid().ToString("N");
            var messages = new List<string>();
            int updated = 0, skipped = 0, failed = 0, done = 0;
            var updatedAssets = new List<TrackAsset>();

            var byAlbumDir = tracks
                .Where(t => t.Exists)
                .GroupBy(t => Path.GetDirectoryName(t.CurrentPath) ?? string.Empty, PathUtil.Comparer)
                .ToList();

            int total = byAlbumDir.Sum(g => g.Count());
            foreach (var group in byAlbumDir)
            {
                var list = group.ToList();
                if (onlyMissingReplayGain && list.All(t => !string.IsNullOrWhiteSpace(t.Asset.Metadata?.ReplayGainTrackGain)
                                                        && !string.IsNullOrWhiteSpace(t.Asset.Metadata?.ReplayGainAlbumGain)))
                {
                    skipped += list.Count;
                    done += list.Count;
                    progress?.Report((done, total, "スキップ"));
                    continue;
                }

                var trackMeasurements = new List<(LibraryTrack Track, ReplayGainTrackMeasurement Measurement)>();
                var allBlocks = new List<double>();
                double albumPeak = 0;

                foreach (var t in list)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progress?.Report((done, total, $"解析中: {t.FileName}"));
                    try
                    {
                        var m = analyzer.AnalyzeTrack(t.CurrentPath, cancellationToken);
                        if (m != null)
                        {
                            trackMeasurements.Add((t, m));
                            allBlocks.AddRange(m.BlockEnergies);
                            if (m.TrackPeak > albumPeak) albumPeak = m.TrackPeak;
                        }
                        else
                        {
                            skipped++;
                            messages.Add($"未対応形式のためスキップ: {t.FileName}");
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        failed++;
                        messages.Add($"解析エラー: {t.FileName} - {ex.Message}");
                    }
                    done++;
                }

                if (trackMeasurements.Count == 0) continue;

                double albumLufs = ReplayGainAnalyzer.ComputeGatedLoudness(allBlocks);
                double albumGain = double.IsFinite(albumLufs) ? Math.Clamp(ReplayGainAnalyzer.ReferenceLufs - albumLufs, -30.0, 30.0) : 0.0;
                var albumGainStr = $"{albumGain:+0.00;-0.00;+0.00} dB";
                var albumPeakStr = albumPeak.ToString("0.000000", System.Globalization.CultureInfo.InvariantCulture);

                foreach (var (t, m) in trackMeasurements)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var before = _tagWriter.ReadSnapshot(t.CurrentPath);
                        var patch = new TagPatch
                        {
                            ReplayGainTrackGain = m.FormattedGain,
                            ReplayGainTrackPeak = m.FormattedPeak,
                            ReplayGainAlbumGain = albumGainStr,
                            ReplayGainAlbumPeak = albumPeakStr,
                        };
                        if (_tagWriter.ApplyPatch(t.CurrentPath, patch, onlyFillEmpty: onlyMissingReplayGain))
                        {
                            var after = _tagWriter.ReadSnapshot(t.CurrentPath);
                            _tagHistory.Record(batchId, t.CurrentPath, before, after, "ReplayGain 一括解析 (EBU R128)");
                            RefreshAssetFromDisk(t.Asset, t.CurrentPath);
                            updatedAssets.Add(t.Asset);
                            updated++;
                        }
                        else
                        {
                            skipped++;
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        messages.Add($"書込エラー: {t.FileName} - {ex.Message}");
                    }
                }
            }

            if (updatedAssets.Count > 0)
                await _assetRepository.SaveAllAsync(updatedAssets, cancellationToken).ConfigureAwait(false);

            progress?.Report((total, total, "完了"));
            messages.Insert(0, $"ReplayGain 解析完了: 更新 {updated:N0} 曲 / スキップ {skipped:N0} 曲 / 失敗 {failed:N0} 曲");
            return new TagApplyResult(batchId, updated, skipped, failed, messages);
        }, cancellationToken);

    /// <summary>表記揺れ統一結果を mappings.json にも追記保存する</summary>
    public static int AppendToMappingsFile(string mappingsPath, TagFieldKind field, IReadOnlyList<(string From, string To)> pairs)
    {
        if (field is not (TagFieldKind.Artist or TagFieldKind.AlbumArtist)) return 0;
        var cfg = File.Exists(mappingsPath) ? MappingConfig.Load(mappingsPath) : MappingConfig.CreateDefault();
        int added = 0;
        foreach (var (from, to) in pairs)
        {
            if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to)) continue;
            if (string.Equals(from, to, StringComparison.Ordinal)) continue;
            cfg.Artist[from] = to;
            added++;
        }
        if (added > 0) cfg.Save(mappingsPath);
        return added;
    }

    private void RefreshAssetFromDisk(TrackAsset asset, string currentPath)
    {
        var extracted = AtlMetadataExtractor.ExtractOne(currentPath);
        if (extracted.Data != null)
        {
            asset.Metadata = extracted.Data;
            asset.MetadataExtracted = true;
            asset.NormalizedArtist = _normalizer.NormalizeArtist(extracted.Data.Artist);
            asset.NormalizedAlbumArtist = _normalizer.NormalizeArtist(extracted.Data.EffectiveAlbumArtist);
            asset.NormalizedGenre = _normalizer.NormalizeGenre(extracted.Data.Genre);
            asset.NormalizedLabel = _normalizer.NormalizeLabel(extracted.Data.Label);
        }
        if (File.Exists(currentPath))
        {
            var fi = new FileInfo(currentPath);
            asset.FileSize = fi.Length;
            asset.FileModifiedAt = fi.LastWriteTime;
            // タグ書き換えによりファイルバイナリが変化するため、古いハッシュは無効化する
            asset.PartialHash = null;
            asset.FullHash = null;
        }
    }

    private static OnlineTrackCredit? MatchTrack(
        IReadOnlyList<OnlineTrackCredit> credits,
        int discNumber,
        int trackNumber,
        string localTitle,
        int fallbackIndex)
    {
        if (credits.Count == 0) return null;

        // 1. Disc + Track 番号の完全一致
        var exact = credits.FirstOrDefault(c => c.DiscNumber == discNumber && c.TrackNumber == trackNumber);
        if (exact != null) return exact;

        // 2. タイトル正規化一致
        var localKey = TagCleanupService.NormalizeLooseKey(localTitle);
        if (localKey.Length >= 2)
        {
            var byTitle = credits.FirstOrDefault(c =>
                !string.IsNullOrWhiteSpace(c.Title) && TagCleanupService.NormalizeLooseKey(c.Title!) == localKey);
            if (byTitle != null) return byTitle;
        }

        // 3. Disc 無視の Track 番号一致（単一ディスク扱い）
        var byTrack = credits.FirstOrDefault(c => c.TrackNumber == trackNumber);
        if (byTrack != null) return byTrack;

        // 4. 最後の並び順一致
        return fallbackIndex < credits.Count ? credits[fallbackIndex] : null;
    }

    private static List<string> DescribeChanges(Domain.ValueObjects.AudioMetadata? cur, TagPatch p, bool onlyFillEmpty)
    {
        var list = new List<string>();
        void Check(string label, string? next, string? existing)
        {
            if (string.IsNullOrWhiteSpace(next)) return;
            if (onlyFillEmpty && !string.IsNullOrWhiteSpace(existing)) return;
            if (string.Equals(next, existing, StringComparison.Ordinal)) return;
            list.Add(string.IsNullOrWhiteSpace(existing) ? $"{label}: +{next}" : $"{label}: {existing} → {next}");
        }

        Check("曲名", p.Title, cur?.Title);
        Check("アーティスト", p.Artist, cur?.Artist);
        Check("アルバムアーティスト", p.AlbumArtist, cur?.AlbumArtist);
        Check("作曲", p.Composer, cur?.Composer);
        Check("編曲", p.Arranger, cur?.Arranger);
        Check("作詞", p.Lyricist, cur?.Lyricist);
        Check("指揮", p.Conductor, cur?.Conductor);
        Check("レーベル", p.Label, cur?.Label);
        Check("品番", p.CatalogNumber, cur?.CatalogNumber);
        if (p.Year is > 0 && (!onlyFillEmpty || cur?.Year is null or <= 0) && p.Year != cur?.Year)
            list.Add(cur?.Year is > 0 ? $"年: {cur.Year} → {p.Year}" : $"年: +{p.Year}");

        return list;
    }
}
