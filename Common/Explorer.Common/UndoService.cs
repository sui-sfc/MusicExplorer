namespace Explorer.Common;

public sealed record UndoResult(int Restored, int Skipped, int Failed, IReadOnlyList<LogEntry> Log);

/// <summary>「元に戻す」を行った実行に印を付ける実行履歴</summary>
public interface IRunHistory
{
    void MarkUndone(string runId, DateTime at);
}

/// <summary>操作ジャーナルをもとに、ある実行で行ったコピー・移動・書き出し（ジャケット/歌詞）を取り消す</summary>
public sealed class UndoService
{
    private readonly OperationJournal _journal;
    private readonly IRunHistory _history;

    public UndoService(OperationJournal journal, IRunHistory history)
    {
        _journal = journal;
        _history = history;
    }

    public Task<UndoResult> UndoAsync(string runId, string? outputRoot, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var log = new List<LogEntry>();
            int restored = 0, skipped = 0, failed = 0;
            var failedIds = new HashSet<long>();
            var ops = _journal.GetOperations(runId);
            if (ops.Count == 0)
            {
                log.Add(LogEntry.Warn("この実行には取り消せるファイル操作がありません。"));
                return new UndoResult(0, 0, 0, log);
            }

            // 取り消しはファイルを削除・移動するので、同じファイルを使っている他の処理と重なる場合だけ止める
            using var reservation = FileAccessGate.Shared.Reserve(
                "元に戻す", FileAccessKind.Relocate, ops.SelectMany(o => new[] { o.Source, o.Destination }));

            log.Add(LogEntry.Info($"{ops.Count} 件の操作を新しい順に取り消します..."));

            foreach (var op in ops.Reverse())
            {
                cancellationToken.ThrowIfCancellationRequested();
                // 他の処理（転送・タグ書き込みなど）が同じファイルを使っている間は、そのファイルだけ順番を待つ
                using var fileLock = await FileAccessGate.Shared.LockAsync([op.Source, op.Destination], cancellationToken).ConfigureAwait(false);
                try
                {
                    switch (op.Kind)
                    {
                        case OperationKind.Copy:
                        case OperationKind.Create:
                            if (!File.Exists(op.Destination))
                            {
                                skipped++;
                                log.Add(LogEntry.Warn($"既に存在しません: {op.Destination}"));
                                break;
                            }
                            if (!await IsUnchangedAsync(op, cancellationToken).ConfigureAwait(false))
                            {
                                skipped++;
                                log.Add(LogEntry.Warn($"作成後に変更されているため残しました: {op.Destination}"));
                                break;
                            }
                            File.Delete(op.Destination);
                            restored++;
                            log.Add(LogEntry.Ok($"削除: {op.Destination}"));
                            if (outputRoot != null) PathUtil.DeleteEmptyParents(Path.GetDirectoryName(op.Destination), outputRoot);
                            break;

                        case OperationKind.CopySourceRemoved:
                            skipped++;
                            log.Add(LogEntry.Warn($"取り込み元から削除済みのため、取り込んだファイルは残しました: {op.Destination}"));
                            break;

                        case OperationKind.Move:
                        case OperationKind.Trash:
                            if (!File.Exists(op.Destination))
                            {
                                skipped++;
                                log.Add(LogEntry.Warn($"移動先にファイルがありません: {op.Destination}"));
                                break;
                            }
                            if (File.Exists(op.Source))
                            {
                                skipped++;
                                log.Add(LogEntry.Warn($"元の場所に同名ファイルがあるため戻せません: {op.Source}"));
                                break;
                            }
                            Directory.CreateDirectory(Path.GetDirectoryName(op.Source)!);
                            File.Move(op.Destination, op.Source);
                            restored++;
                            log.Add(LogEntry.Ok($"復元: {op.Destination} => {op.Source}"));
                            if (op.Kind == OperationKind.Move && outputRoot != null)
                                PathUtil.DeleteEmptyParents(Path.GetDirectoryName(op.Destination), outputRoot);
                            break;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    failed++;
                    failedIds.Add(op.Id);
                    log.Add(LogEntry.Error($"取り消し失敗: {op.Destination} - {ex.Message}"));
                }
            }

            if (failed == 0)
            {
                _history.MarkUndone(runId, DateTime.Now);
            }
            else
            {
                // 済んだ操作を外し、失敗した分だけをもう一度取り消せるようにする
                _journal.Remove(ops.Select(o => o.Id).Where(id => !failedIds.Contains(id)));
                log.Add(LogEntry.Warn($"失敗した {failed} 件は、ファイルを使っているアプリを閉じてから、もう一度「元に戻す」で取り消せます。"));
            }

            log.Add(LogEntry.Info($"取り消し完了: 復元 {restored} / スキップ {skipped} / 失敗 {failed}"));
            return new UndoResult(restored, skipped, failed, log);
        }, cancellationToken);

    private static async Task<bool> IsUnchangedAsync(JournalEntry op, CancellationToken ct)
    {
        if (new FileInfo(op.Destination).Length != op.Size) return false;
        if (op.Hash == null) return true;
        var hash = await FileHasher.ComputeFullAsync(op.Destination, ct).ConfigureAwait(false);
        return string.Equals(hash, op.Hash, StringComparison.OrdinalIgnoreCase);
    }
}
