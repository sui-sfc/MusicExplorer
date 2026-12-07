using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Application;

/// <summary>
/// 転送・タグ同期・取り込みで変わったプレイヤー側の曲ファイルの記録。
/// 処理後にプレイヤー全体を再スキャンせず、前回スキャンした一覧へこの差分だけを反映して照合し直すために使う
/// （キャンセルや途中のエラーでも、それまでに終わった分は記録に残る）。
/// </summary>
public sealed class DeviceFileChanges
{
    private readonly object _gate = new();
    private readonly Dictionary<(string StorageId, string FullPath), DeviceTrackFile> _added = new(KeyComparer.Instance);
    private readonly HashSet<(string StorageId, string FullPath)> _removed = new(KeyComparer.Instance);

    public bool IsEmpty { get { lock (_gate) return _added.Count == 0 && _removed.Count == 0; } }

    /// <summary>プレイヤーに曲ファイルが加わった（または置き換わった）ことを記録する</summary>
    public void Added(DeviceTrackFile file)
    {
        lock (_gate)
        {
            var key = (file.StorageId, file.FullPath);
            _removed.Remove(key);
            _added[key] = file;
        }
    }

    /// <summary>プレイヤーから曲ファイルがなくなった（移動した）ことを記録する</summary>
    public void Removed(string storageId, string fullPath)
    {
        lock (_gate)
        {
            var key = (storageId, fullPath);
            _added.Remove(key);
            _removed.Add(key);
        }
    }

    /// <summary>ストレージに転送した曲ファイルの情報を作る（相対パスはストレージの音楽フォルダからの位置）</summary>
    public static DeviceTrackFile Describe(
        DeviceStorageInfo storage, string fullPath, string relativeDirectory, long fileSize, IReadOnlyList<string>? companions = null)
    {
        var fileName = Path.GetFileName(fullPath);
        var rel = string.IsNullOrEmpty(relativeDirectory) ? fileName : Path.Combine(relativeDirectory, fileName);
        return WithActualStats(new DeviceTrackFile(storage.Id, storage.DisplayLabel, storage.Kind, fullPath, rel, fileName, fileSize,
            DateTime.Now, companions ?? []), storage.Connection);
    }

    /// <summary>
    /// ファイルシステム接続ではスキャンと同じく実際のサイズ・更新日時を読む（コピーは元の更新日時を引き継ぐため、
    /// 推測した値だと「タグ更新あり」の判定が再スキャンとずれる）。MTP では渡された値のまま。
    /// </summary>
    public static DeviceTrackFile WithActualStats(DeviceTrackFile file, DeviceConnectionKind connection)
    {
        if (connection != DeviceConnectionKind.FileSystem) return file;
        try
        {
            var fi = new FileInfo(file.FullPath);
            if (fi.Exists) return file with { FileSize = fi.Length, ModifiedAt = fi.LastWriteTime };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
        return file;
    }

    /// <summary>前回スキャンした一覧にこの記録を反映した一覧を返す</summary>
    public IReadOnlyList<DeviceTrackFile> ApplyTo(IReadOnlyList<DeviceTrackFile> files)
    {
        lock (_gate)
        {
            var result = new List<DeviceTrackFile>(files.Count + _added.Count);
            var replaced = new HashSet<(string, string)>(KeyComparer.Instance);
            foreach (var f in files)
            {
                var key = (f.StorageId, f.FullPath);
                if (_removed.Contains(key)) continue;
                if (_added.TryGetValue(key, out var updated))
                {
                    result.Add(updated);
                    replaced.Add(key);
                }
                else
                {
                    result.Add(f);
                }
            }
            foreach (var (key, f) in _added)
                if (!replaced.Contains(key)) result.Add(f);
            return result;
        }
    }

    private sealed class KeyComparer : IEqualityComparer<(string StorageId, string FullPath)>
    {
        public static readonly KeyComparer Instance = new();
        public bool Equals((string StorageId, string FullPath) x, (string StorageId, string FullPath) y) =>
            string.Equals(x.StorageId, y.StorageId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.FullPath, y.FullPath, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string StorageId, string FullPath) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.StorageId ?? ""),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.FullPath ?? ""));
    }
}
