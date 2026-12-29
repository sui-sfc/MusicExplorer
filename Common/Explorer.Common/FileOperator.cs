using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Explorer.Common;

public enum FileOpOutcome
{
    /// <summary>コピー・移動・新規作成を行った</summary>
    Done,
    /// <summary>出力先に同一内容のファイルがあったので何もしなかった</summary>
    AlreadyExists,
}

/// <param name="BackupPath">置換（ReplaceAsync）で既存ファイルを退避した先。それ以外の操作では null。</param>
public sealed record FileOpResult(string Path, FileOpOutcome Outcome, string? Hash, string? BackupPath = null);

public interface IFileOperator
{
    /// <summary>コピーする。同名ファイルがあれば内容を比べ、同じならスキップ、違えば連番を付ける。</summary>
    Task<FileOpResult> CopyAsync(string sourcePath, string destPath, bool verify,
        string? knownSourceHash = null, CancellationToken cancellationToken = default);

    /// <summary>移動する。同一内容のファイルが出力先にある場合は元ファイルを残して AlreadyExists を返す。
    /// <paramref name="fastCrossVolume"/> が true のとき、別ドライブ間の移動で検証・ディスク同期を省略する（自己責任）。</summary>
    Task<FileOpResult> MoveAsync(string sourcePath, string destPath, bool verify,
        string? knownSourceHash = null, CancellationToken cancellationToken = default, bool fastCrossVolume = false);

    /// <summary>退避フォルダへ移動する（論理削除）</summary>
    Task<FileOpResult> MoveToTrashAsync(string sourcePath, string trashDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// メモリ上のデータ（抽出した cover.jpg / 書き出した .lrc 等）を上書きせずに書き出す。
    /// skipIfDestinationExists = true の場合、出力先に同名ファイルが既に存在すれば（中身が違っても）何もしない。
    /// </summary>
    Task<FileOpResult> WriteNewFileAsync(byte[] content, string destPath, bool verify,
        bool skipIfDestinationExists = true, CancellationToken cancellationToken = default);

    /// <summary>
    /// タグ同期など明示的な置換用途向け。一時ファイルへ書き出し・ディスク同期・検証・タイムスタンプ複製を行ったうえで、
    /// 既存ファイルを backupPath（同一ボリューム上の退避先。同名があれば連番）へ移動してから差し替える。
    /// 既存ファイルは削除しない。途中で失敗しても既存ファイルは元の場所に残る。
    /// 戻り値の BackupPath に退避先（既存ファイルが無かった場合は null）が入る。
    /// </summary>
    Task<FileOpResult> ReplaceAsync(string sourcePath, string existingDestPath, string backupPath, bool verify,
        CancellationToken cancellationToken = default);
}

/// <summary>上書きしないファイル操作の実装</summary>
public sealed class FileOperator : IFileOperator
{
    private const int BufferSize = 1 << 20; // 1 MB
    /// <summary>「本体のファイル名 + 拡張子」の名前になりうる付属ファイル（写真の XMP・曲の歌詞）</summary>
    private static readonly HashSet<string> SidecarExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".xmp", ".lrc", ".txt", ".srt", ".vtt", ".krc",
    };
    private readonly ConcurrentDictionary<string, byte> _createdDirs = new(PathUtil.Comparer);

    // 他の処理（タグ書き込み・転送など）が同じファイルを触っている間は、そのファイルだけ順番を待つ
    private static FileAccessGate Gate => FileAccessGate.Shared;

    public async Task<FileOpResult> CopyAsync(string sourcePath, string destPath, bool verify,
        string? knownSourceHash = null, CancellationToken cancellationToken = default)
    {
        using var _ = await Gate.LockAsync([sourcePath, destPath], cancellationToken).ConfigureAwait(false);
        return await CopyCoreAsync(sourcePath, destPath, verify, knownSourceHash, skipIdentical: true, flushToDisk: false, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<FileOpResult> MoveAsync(string sourcePath, string destPath, bool verify,
        string? knownSourceHash = null, CancellationToken cancellationToken = default, bool fastCrossVolume = false)
    {
        using var _ = await Gate.LockAsync([sourcePath, destPath], cancellationToken).ConfigureAwait(false);
        return await MoveCoreAsync(sourcePath, destPath, verify, knownSourceHash, skipIdentical: true, fastCrossVolume, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<FileOpResult> MoveToTrashAsync(string sourcePath, string trashDirectory,
        CancellationToken cancellationToken = default)
    {
        var dest = Path.Combine(trashDirectory, Path.GetFileName(sourcePath));
        using var _ = await Gate.LockAsync([sourcePath, dest], cancellationToken).ConfigureAwait(false);
        return await MoveCoreAsync(sourcePath, dest,
            verify: true, knownSourceHash: null, skipIdentical: false, fastCrossVolume: false, cancellationToken).ConfigureAwait(false);
    }

    public async Task<FileOpResult> ReplaceAsync(string sourcePath, string existingDestPath, string backupPath, bool verify,
        CancellationToken cancellationToken = default)
    {
        using var _ = await Gate.LockAsync([sourcePath, existingDestPath, backupPath], cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureDirectory(existingDestPath);
        var srcInfo = new FileInfo(sourcePath);
        long srcLength = srcInfo.Length;

        var dir = Path.GetDirectoryName(existingDestPath) ?? ".";
        var tmpPath = Path.Combine(dir, $".me_sync_{Guid.NewGuid():N}.tmp");

        try
        {
            string copiedHash;
            await using (var output = new FileStream(tmpPath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                BufferSize = BufferSize,
                Options = FileOptions.Asynchronous,
                PreallocationSize = srcLength,
            }))
            {
                copiedHash = await CopyWithHashAsync(sourcePath, output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            CopyTimestamps(srcInfo, tmpPath);

            if (verify)
            {
                var written = await FileHasher.ComputeFullAsync(tmpPath, cancellationToken).ConfigureAwait(false);
                if (!string.Equals(written, copiedHash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException($"同期後の検証に失敗しました（内容が一致しません）: {existingDestPath}");
            }

            // 既存ファイルは削除せず退避先へ移動してから差し替える（同一ボリューム内の移動なので一瞬）。
            // 差し替えに失敗したら退避したファイルを元の場所へ戻す。
            string? movedBackup = null;
            if (File.Exists(existingDestPath))
            {
                movedBackup = UniqueBackupPath(backupPath);
                Directory.CreateDirectory(Path.GetDirectoryName(movedBackup)!);
                File.Move(existingDestPath, movedBackup);
            }
            try
            {
                File.Move(tmpPath, existingDestPath);
            }
            catch
            {
                if (movedBackup != null && !File.Exists(existingDestPath))
                {
                    try { File.Move(movedBackup, existingDestPath); } catch { }
                }
                throw;
            }
            CopyTimestamps(srcInfo, existingDestPath);
            return new FileOpResult(existingDestPath, FileOpOutcome.Done, copiedHash, movedBackup);
        }
        catch
        {
            TryDelete(tmpPath);
            throw;
        }
    }

    private static string UniqueBackupPath(string path)
    {
        if (!File.Exists(path)) return path;
        for (int n = 1; ; n++)
        {
            var candidate = Numbered(path, n);
            if (!File.Exists(candidate)) return candidate;
        }
    }

    public async Task<FileOpResult> WriteNewFileAsync(byte[] content, string destPath, bool verify,
        bool skipIfDestinationExists = true, CancellationToken cancellationToken = default)
    {
        using var _ = await Gate.LockAsync(destPath, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        EnsureDirectory(destPath);
        var hash = FileHasher.ComputeBytes(content);

        if (File.Exists(destPath))
        {
            if (skipIfDestinationExists)
                return new FileOpResult(destPath, FileOpOutcome.AlreadyExists, hash);
            if (await HasContentAsync(destPath, content.LongLength, hash, cancellationToken).ConfigureAwait(false))
                return new FileOpResult(destPath, FileOpOutcome.AlreadyExists, hash);
        }

        for (int n = 0; ; n++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var candidate = n == 0 ? destPath : Numbered(destPath, n);

            if (File.Exists(candidate))
            {
                if (skipIfDestinationExists && n == 0)
                    return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, hash);
                if (await HasContentAsync(candidate, content.LongLength, hash, cancellationToken).ConfigureAwait(false))
                    return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, hash);
                continue;
            }

            FileStream output;
            try
            {
                output = new FileStream(candidate, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = Math.Min(BufferSize, Math.Max(4096, content.Length)),
                    Options = FileOptions.Asynchronous,
                });
            }
            catch (IOException) when (File.Exists(candidate))
            {
                if (skipIfDestinationExists && n == 0)
                    return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, hash);
                continue;
            }

            try
            {
                await using (output)
                {
                    await output.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                    await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                }

                if (verify)
                {
                    var written = await FileHasher.ComputeFullAsync(candidate, cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(written, hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"書き出し後の検証に失敗しました: {candidate}");
                }

                return new FileOpResult(candidate, FileOpOutcome.Done, hash);
            }
            catch
            {
                TryDelete(candidate);
                throw;
            }
        }
    }

    private void EnsureDirectory(string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (string.IsNullOrEmpty(dir)) return;
        if (_createdDirs.ContainsKey(dir) && Directory.Exists(dir)) return;
        Directory.CreateDirectory(dir);
        _createdDirs[dir] = 0;
    }

    /// <summary>
    /// 別ドライブへの移動の仕上げとして元ファイルを消す。消せなければ、記録に残らないコピーができないよう
    /// 作ったコピーを片付けてからエラーにする。元ファイルが残っていると確かめられないときは、コピーを消さない。
    /// </summary>
    public static void DeleteMovedSource(string src, string copy, Action<string>? delete = null)
    {
        try { (delete ?? File.Delete)(src); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!File.Exists(src)) return;
            TryDelete(copy);
            throw new IOException($"元のファイルを削除できないため、移動を取りやめました（読み取り専用か、使用中の可能性があります）: {src}", ex);
        }
    }

    private async Task<FileOpResult> MoveCoreAsync(string src, string dest, bool verify,
        string? knownSourceHash, bool skipIdentical, bool fastCrossVolume, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureDirectory(dest);

        if (!PathUtil.SameVolume(src, dest))
        {
            // 高速直接移動モード（自己責任）: 検証・fsync・SHA-256 計算を省略し、サイズ一致確認のみで元ファイルを削除
            var copied = fastCrossVolume
                ? await CopyFastNoHashAsync(src, dest, skipIdentical, ct).ConfigureAwait(false)
                : await CopyCoreAsync(src, dest, verify: true, knownSourceHash, skipIdentical, flushToDisk: true, ct).ConfigureAwait(false);
            if (copied.Outcome == FileOpOutcome.Done)
                DeleteMovedSource(src, copied.Path);
            return copied;
        }

        string? srcHash = knownSourceHash;
        long? srcLength = null;
        for (int n = 0; ; n++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = n == 0 ? dest : Numbered(dest, n);

            if (File.Exists(candidate))
            {
                if (PathUtil.PathEquals(candidate, src))
                    return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, srcHash);
                if (skipIdentical)
                {
                    srcLength ??= new FileInfo(src).Length;
                    if (new FileInfo(candidate).Length == srcLength.Value)
                    {
                        srcHash ??= await FileHasher.ComputeFullAsync(src, ct).ConfigureAwait(false);
                        if (await HasContentAsync(candidate, srcLength.Value, srcHash, ct).ConfigureAwait(false))
                            return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, srcHash);
                    }
                }
                continue;
            }

            try
            {
                File.Move(src, candidate, overwrite: false);
                return new FileOpResult(candidate, FileOpOutcome.Done, srcHash);
            }
            catch (IOException) when (File.Exists(candidate) && File.Exists(src))
            {
                // 競合時は次の連番で再試行
            }
        }
    }

    private async Task<FileOpResult> CopyCoreAsync(string src, string dest, bool verify,
        string? knownSourceHash, bool skipIdentical, bool flushToDisk, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureDirectory(dest);
        var srcInfo = new FileInfo(src);
        long srcLength = srcInfo.Length;
        string? srcHash = knownSourceHash;

        for (int n = 0; ; n++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = n == 0 ? dest : Numbered(dest, n);

            if (File.Exists(candidate))
            {
                if (skipIdentical)
                {
                    if (TryGetLength(candidate) == srcLength)
                    {
                        srcHash ??= await FileHasher.ComputeFullAsync(src, ct).ConfigureAwait(false);
                        if (await HasContentAsync(candidate, srcLength, srcHash, ct).ConfigureAwait(false))
                            return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, srcHash);
                    }
                }
                continue;
            }

            FileStream output;
            try
            {
                output = new FileStream(candidate, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = BufferSize,
                    Options = FileOptions.Asynchronous,
                    PreallocationSize = srcLength,
                });
            }
            catch (IOException) when (File.Exists(candidate))
            {
                continue;
            }

            try
            {
                string copiedHash;
                await using (output)
                {
                    copiedHash = await CopyWithHashAsync(src, output, ct).ConfigureAwait(false);
                    await output.FlushAsync(ct).ConfigureAwait(false);
                    if (flushToDisk)
                        output.Flush(flushToDisk: true);
                }

                CopyTimestamps(srcInfo, candidate);

                if (verify)
                {
                    var written = await FileHasher.ComputeFullAsync(candidate, ct).ConfigureAwait(false);
                    if (!string.Equals(written, copiedHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"コピー後の検証に失敗しました（内容が一致しません）: {candidate}");
                    if (knownSourceHash != null && !string.Equals(knownSourceHash, copiedHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException($"元ファイルが読み取り中に変化しました: {src}");
                }

                return new FileOpResult(candidate, FileOpOutcome.Done, copiedHash);
            }
            catch
            {
                TryDelete(candidate);
                throw;
            }
        }
    }

    private static async Task<string> CopyWithHashAsync(string src, Stream output, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        await using var input = FileHasher.OpenRead(src, BufferSize);
        var buffer = ArrayPool<byte>.Shared.Rent(BufferSize);
        try
        {
            int read;
            while ((read = await input.ReadAsync(buffer.AsMemory(0, BufferSize), ct).ConfigureAwait(false)) > 0)
            {
                var writeTask = output.WriteAsync(buffer.AsMemory(0, read), ct);
                hash.AppendData(buffer, 0, read);
                await writeTask.ConfigureAwait(false);
            }
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// 自己責任の高速直接移動用コピー。SHA-256 計算・fsync・再読込検証を一切行わず、
    /// 生の 1MB バッファ転送と書き出し後サイズ一致のみを確認して高速化する。
    /// </summary>
    private async Task<FileOpResult> CopyFastNoHashAsync(string src, string dest, bool skipIdentical, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        EnsureDirectory(dest);
        var srcInfo = new FileInfo(src);
        long srcLength = srcInfo.Length;

        for (int n = 0; ; n++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = n == 0 ? dest : Numbered(dest, n);

            if (File.Exists(candidate))
            {
                if (skipIdentical && TryGetLength(candidate) == srcLength)
                {
                    // 衝突してサイズまで一致した稀なケースのみハッシュで同一性を確認する
                    var srcHash = await FileHasher.ComputeFullAsync(src, ct).ConfigureAwait(false);
                    if (await HasContentAsync(candidate, srcLength, srcHash, ct).ConfigureAwait(false))
                        return new FileOpResult(candidate, FileOpOutcome.AlreadyExists, srcHash);
                }
                continue;
            }

            FileStream output;
            try
            {
                output = new FileStream(candidate, new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = BufferSize,
                    Options = FileOptions.Asynchronous,
                    PreallocationSize = srcLength,
                });
            }
            catch (IOException) when (File.Exists(candidate))
            {
                continue;
            }

            try
            {
                await using (output)
                await using (var input = FileHasher.OpenRead(src, BufferSize))
                {
                    await input.CopyToAsync(output, BufferSize, ct).ConfigureAwait(false);
                }

                CopyTimestamps(srcInfo, candidate);

                if (TryGetLength(candidate) != srcLength)
                    throw new IOException($"高速移動後のファイルサイズが一致しません: {candidate}");

                return new FileOpResult(candidate, FileOpOutcome.Done, Hash: null);
            }
            catch
            {
                TryDelete(candidate);
                throw;
            }
        }
    }

    private static long TryGetLength(string path)
    {
        try { return new FileInfo(path).Length; }
        catch { return -1; }
    }

    private static async Task<bool> HasContentAsync(string path, long size, string hash, CancellationToken ct)
    {
        try
        {
            if (new FileInfo(path).Length != size) return false;
            var other = await FileHasher.ComputeFullAsync(path, ct).ConfigureAwait(false);
            return string.Equals(other, hash, StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static void CopyTimestamps(FileInfo source, string dest)
    {
        // 作成日時を設定できない OS（Linux）では SetCreationTimeUtc が更新日時を書き換えてしまうため、
        // 作成日時は Windows と macOS でだけ、更新日時より先に設定する
        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
            try { File.SetCreationTimeUtc(dest, source.CreationTimeUtc); } catch { }
        try { File.SetLastWriteTimeUtc(dest, source.LastWriteTimeUtc); } catch { }
    }

    public static string Numbered(string path, int n)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        var inner = Path.GetExtension(name);
        // "IMG_1.CR3.xmp" や "01_Song.flac.lrc" のような二重拡張子は本体側の名前の後ろに連番を付ける
        if (SidecarExtensions.Contains(ext) && inner.Length is > 1 and <= 5)
            return Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(name)}_{n:D3}{inner}{ext}");
        return Path.Combine(dir, $"{name}_{n:D3}{ext}");
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }
}
