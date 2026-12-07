using System.Buffers;
using System.Security.Cryptography;

namespace MusicExplorer.Infrastructure;

/// <summary>SHA-256 によるファイルハッシュ計算</summary>
public static class FileHasher
{
    /// <summary>先頭部分ハッシュに使うバイト数（64 KB）</summary>
    public const int PartialHashBytes = 64 * 1024;
    private const int FullBufferSize = 1 << 20; // 1 MB

    public static FileStream OpenRead(string path, int bufferSize = FullBufferSize) =>
        new(path, new FileStreamOptions
        {
            Mode = FileMode.Open,
            Access = FileAccess.Read,
            Share = FileShare.Read,
            BufferSize = bufferSize,
            Options = FileOptions.Asynchronous | FileOptions.SequentialScan,
        });

    public static async Task<string> ComputePartialAsync(string path, CancellationToken ct = default)
    {
        using var fileLock = await FileAccessGate.Shared.LockAsync(path, ct).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(PartialHashBytes);
        try
        {
            await using var stream = OpenRead(path, PartialHashBytes);
            int total = 0;
            while (total < PartialHashBytes)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(total, PartialHashBytes - total), ct).ConfigureAwait(false);
                if (n == 0) break;
                total += n;
            }
            return Convert.ToHexString(SHA256.HashData(buffer.AsSpan(0, total)));
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static async Task<string> ComputeFullAsync(string path, CancellationToken ct = default)
    {
        using var fileLock = await FileAccessGate.Shared.LockAsync(path, ct).ConfigureAwait(false);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(FullBufferSize);
        try
        {
            await using var stream = OpenRead(path, FullBufferSize);
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(0, FullBufferSize), ct).ConfigureAwait(false)) > 0)
                hash.AppendData(buffer, 0, read);
            return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    public static string ComputeBytes(ReadOnlySpan<byte> data) =>
        Convert.ToHexString(SHA256.HashData(data));
}
