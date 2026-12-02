using System.Collections.Concurrent;
using System.IO.Enumeration;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Infrastructure;

/// <summary>オーディオプレイヤーの 1 ストレージに対する抽象操作（ドライブ / フォルダ / MTP 共通）</summary>
public interface IDeviceStorage
{
    DeviceStorageInfo Info { get; }

    /// <summary>ストレージ内の楽曲ファイル（＋同フォルダの歌詞・ジャケット付属パス）を列挙する</summary>
    Task<IReadOnlyList<DeviceTrackFile>> ScanTracksAsync(
        IProgress<int>? foundCount = null,
        CancellationToken cancellationToken = default);

    /// <summary>プレイヤー上のファイルをローカル PC の指定パスへ安全にコピーする（上書き禁止）</summary>
    Task<FileOpResult> CopyFromDeviceAsync(
        string deviceFilePath,
        string localDestPath,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default);

    /// <summary>ローカル PC のファイルをプレイヤー上の相対パスへ安全に転送する（既存ならスキップ）</summary>
    Task<FileOpResult> CopyToDeviceAsync(
        string localSourcePath,
        string deviceRelativePath,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default);

    /// <summary>直接移動時に転送完了後の元ファイルをプレイヤー上から削除する</summary>
    Task DeleteFromDeviceAsync(
        string deviceFilePath,
        CancellationToken cancellationToken = default);
}

/// <summary>接続中のオーディオプレイヤー・ストレージを検出するプロバイダ</summary>
public interface IDeviceProvider
{
    Task<IReadOnlyList<IDeviceStorage>> DiscoverStoragesAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// ローカルフォルダ・USB マスストレージ・SD カードリーダー用のストレージ実装。
/// </summary>
public sealed class FileSystemDeviceStorage : IDeviceStorage
{
    private static readonly HashSet<string> SkippedSystemFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "System Volume Information", "$RECYCLE.BIN", ".Trashes", ".Spotlight-V100",
        "Android", "DCIM", "LOST.DIR", "Alarms", "Notifications", "Ringtones",
    };

    private readonly IFileOperator _fileOperator;

    public FileSystemDeviceStorage(DeviceStorageInfo info, IFileOperator? fileOperator = null)
    {
        Info = info;
        _fileOperator = fileOperator ?? new FileOperator();
    }

    public DeviceStorageInfo Info { get; }

    public Task<IReadOnlyList<DeviceTrackFile>> ScanTracksAsync(
        IProgress<int>? foundCount = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<DeviceTrackFile>>(() =>
        {
            if (!Directory.Exists(Info.RootPath)) return [];

            var rootNorm = PathUtil.NormalizeDirectory(Info.RootPath);
            var musicBase = ResolveMusicBase(rootNorm, Info.MusicSubFolder);
            var results = new List<DeviceTrackFile>();
            var pending = new Queue<string>();
            pending.Enqueue(rootNorm);

            var enumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint,
            };

            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dir = pending.Dequeue();

                var audioEntries = new List<(string FullPath, string Name, long Length, DateTime ModifiedAt)>();
                var lyricsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var coverPaths = new List<string>();

                try
                {
                    var enumerable = new FileSystemEnumerable<(string FullPath, string Name, bool IsDir, long Length, DateTime ModifiedAt)>(
                        dir,
                        (ref FileSystemEntry e) => (e.ToFullPath(), e.FileName.ToString(), e.IsDirectory, e.IsDirectory ? 0 : e.Length, e.LastWriteTimeUtc.LocalDateTime),
                        enumOpts);

                    foreach (var entry in enumerable)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (entry.IsDir)
                        {
                            if (!SkippedSystemFolders.Contains(entry.Name))
                                pending.Enqueue(entry.FullPath);
                            continue;
                        }

                        var ext = Path.GetExtension(entry.Name.AsSpan());
                        if (AudioFormats.IsSupportedAudioExtension(ext))
                            audioEntries.Add((entry.FullPath, entry.Name, entry.Length, entry.ModifiedAt));
                        else if (AudioFormats.IsLyricsExtension(ext))
                            lyricsByName.TryAdd(entry.Name, entry.FullPath);
                        else if (AudioFormats.ClassifyAlbumCompanion(entry.Name) is CompanionKind.Artwork or CompanionKind.CueSheet or CompanionKind.RipLog)
                            coverPaths.Add(entry.FullPath);
                    }
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }

                foreach (var a in audioEntries)
                {
                    var companions = new List<string>();
                    var stem = Path.GetFileNameWithoutExtension(a.Name);
                    foreach (var lext in new[] { ".lrc", ".krc", ".srt", ".vtt", ".txt" })
                    {
                        if (lyricsByName.TryGetValue(a.Name + lext, out var exact)) companions.Add(exact);
                        if (lyricsByName.TryGetValue(stem + lext, out var byStem)) companions.Add(byStem);
                    }
                    companions.AddRange(coverPaths);

                    var relBase = PathUtil.IsSameOrUnder(a.FullPath, musicBase) ? musicBase : rootNorm;
                    var relPath = Path.GetRelativePath(relBase, a.FullPath);
                    results.Add(new DeviceTrackFile(
                        StorageId: Info.Id,
                        StorageLabel: Info.DisplayLabel,
                        StorageKind: Info.Kind,
                        FullPath: a.FullPath,
                        RelativePath: relPath,
                        FileName: a.Name,
                        FileSize: a.Length,
                        ModifiedAt: a.ModifiedAt,
                        CompanionPaths: companions));
                }

                if (audioEntries.Count > 0)
                    foundCount?.Report(results.Count);
            }

            results.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
            return results;
        }, cancellationToken);
    }

    public Task<FileOpResult> CopyFromDeviceAsync(
        string deviceFilePath,
        string localDestPath,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default) =>
        _fileOperator.CopyAsync(deviceFilePath, localDestPath, verifyCopies, knownSourceHash: null, cancellationToken);

    public Task<FileOpResult> CopyToDeviceAsync(
        string localSourcePath,
        string deviceRelativePath,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default)
    {
        var baseDir = ResolveMusicBase(PathUtil.NormalizeDirectory(Info.RootPath), Info.MusicSubFolder);
        var cleanRel = deviceRelativePath.TrimStart('/', '\\');
        var destPath = Path.Combine(baseDir, cleanRel);
        return _fileOperator.CopyAsync(localSourcePath, destPath, verifyCopies, knownSourceHash: null, cancellationToken);
    }

    public Task DeleteFromDeviceAsync(string deviceFilePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (File.Exists(deviceFilePath))
        {
            var dir = Path.GetDirectoryName(deviceFilePath);
            File.Delete(deviceFilePath);
            var rootNorm = PathUtil.NormalizeDirectory(Info.RootPath);
            var stopAt = ResolveMusicBase(rootNorm, Info.MusicSubFolder);
            if (!Directory.Exists(stopAt)) stopAt = rootNorm;
            PathUtil.DeleteEmptyParents(dir, stopAt);
        }
        return Task.CompletedTask;
    }

    private static string ResolveMusicBase(string rootNorm, string musicSubFolder)
    {
        if (string.IsNullOrWhiteSpace(musicSubFolder)) return rootNorm;
        var candidate = Path.Combine(rootNorm, musicSubFolder);
        if (Directory.Exists(candidate)) return candidate;
        // 既存の大文字/小文字違い（MUSIC / Music）を探す
        try
        {
            var match = Directory.EnumerateDirectories(rootNorm)
                .FirstOrDefault(d => Path.GetFileName(d).Equals(musicSubFolder, StringComparison.OrdinalIgnoreCase));
            if (match != null) return match;
        }
        catch { }
        return candidate;
    }

    /// <summary>フォルダパスから手軽に FileSystemDeviceStorage を生成する</summary>
    public static FileSystemDeviceStorage FromFolder(
        string path,
        string displayLabel,
        DeviceStorageKind kind = DeviceStorageKind.CustomFolder,
        string? deviceName = null,
        string musicSubFolder = "",
        IFileOperator? fileOperator = null)
    {
        var full = PathUtil.NormalizeDirectory(path);
        long total = 0, free = 0;
        try
        {
            var drive = new DriveInfo(Path.GetPathRoot(full) ?? full);
            if (drive.IsReady)
            {
                total = drive.TotalSize;
                free = drive.AvailableFreeSpace;
            }
        }
        catch { }

        var info = new DeviceStorageInfo(
            Id: "fs:" + full,
            DeviceName: deviceName ?? "登録フォルダ",
            StorageName: displayLabel,
            DisplayLabel: displayLabel,
            RootPath: full,
            MusicSubFolder: musicSubFolder,
            Kind: kind,
            Connection: DeviceConnectionKind.FileSystem,
            TotalBytes: total,
            FreeBytes: free,
            IsConnected: Directory.Exists(full));
        return new FileSystemDeviceStorage(info, fileOperator);
    }
}

/// <summary>リムーバブルドライブ（USB-MSC DAP / SD カード）および手動登録フォルダを検出するプロバイダ</summary>
public sealed class RemovableDriveProvider : IDeviceProvider
{
    private readonly Func<IReadOnlyList<RegisteredDeviceStorage>>? _customStorages;
    private readonly IFileOperator _fileOperator;

    public RemovableDriveProvider(
        Func<IReadOnlyList<RegisteredDeviceStorage>>? customStorages = null,
        IFileOperator? fileOperator = null)
    {
        _customStorages = customStorages;
        _fileOperator = fileOperator ?? new FileOperator();
    }

    public Task<IReadOnlyList<IDeviceStorage>> DiscoverStoragesAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<IDeviceStorage>>(() =>
        {
            var list = new List<IDeviceStorage>();
            var seenIds = new HashSet<string>(PathUtil.Comparer);

            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (drive.DriveType != DriveType.Removable || !drive.IsReady) continue;

                    var root = PathUtil.NormalizeDirectory(drive.RootDirectory.FullName);
                    var label = string.IsNullOrWhiteSpace(drive.VolumeLabel) ? drive.Name.TrimEnd('\\') : drive.VolumeLabel.Trim();
                    var kind = GuessStorageKind(label);
                    var badge = MakeShortBadge(kind, label, drive.Name.TrimEnd('\\'));
                    var musicSub = DetectMusicSubFolder(root);

                    var info = new DeviceStorageInfo(
                        Id: "fs:" + root,
                        DeviceName: $"{label} ({drive.Name.TrimEnd('\\')})",
                        StorageName: kind == DeviceStorageKind.MicroSd ? "microSD" : label,
                        DisplayLabel: badge,
                        RootPath: root,
                        MusicSubFolder: musicSub,
                        Kind: kind,
                        Connection: DeviceConnectionKind.FileSystem,
                        TotalBytes: drive.TotalSize,
                        FreeBytes: drive.AvailableFreeSpace,
                        IsConnected: true);

                    if (seenIds.Add(info.Id))
                        list.Add(new FileSystemDeviceStorage(info, _fileOperator));
                }
            }
            catch { }

            if (_customStorages != null)
            {
                foreach (var reg in _customStorages())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (string.IsNullOrWhiteSpace(reg.Path) || !Directory.Exists(reg.Path)) continue;
                    var full = PathUtil.NormalizeDirectory(reg.Path);
                    if (!seenIds.Add("fs:" + full)) continue;
                    var name = string.IsNullOrWhiteSpace(reg.Name) ? Path.GetFileName(full) : reg.Name.Trim();
                    list.Add(FileSystemDeviceStorage.FromFolder(
                        full, name, reg.Kind,
                        deviceName: reg.Kind == DeviceStorageKind.Internal ? "プレイヤー（登録）" : "登録ストレージ",
                        musicSubFolder: DetectMusicSubFolder(full),
                        fileOperator: _fileOperator));
                }
            }

            return list;
        }, cancellationToken);

    internal static DeviceStorageKind GuessStorageKind(string label)
    {
        if (label.Contains("SD", StringComparison.OrdinalIgnoreCase)
            || label.Contains("CARD", StringComparison.OrdinalIgnoreCase)
            || label.Contains("TF", StringComparison.OrdinalIgnoreCase))
            return DeviceStorageKind.MicroSd;

        if (label.Contains("WALKMAN", StringComparison.OrdinalIgnoreCase)
            || label.Contains("INTERNAL", StringComparison.OrdinalIgnoreCase)
            || label.Contains("内蔵", StringComparison.OrdinalIgnoreCase)
            || label.Contains("FIIO", StringComparison.OrdinalIgnoreCase)
            || label.Contains("HIBY", StringComparison.OrdinalIgnoreCase)
            || label.Contains("SHANLING", StringComparison.OrdinalIgnoreCase)
            || label.Contains("ASTELL", StringComparison.OrdinalIgnoreCase)
            || label.Contains("DAP", StringComparison.OrdinalIgnoreCase))
            return DeviceStorageKind.Internal;

        return DeviceStorageKind.RemovableDrive;
    }

    internal static string MakeShortBadge(DeviceStorageKind kind, string label, string driveLetter) => kind switch
    {
        DeviceStorageKind.Internal => "内蔵",
        DeviceStorageKind.MicroSd  => "microSD",
        _ => string.IsNullOrWhiteSpace(label) ? driveLetter : label.Length <= 12 ? label : label[..12],
    };

    private static string DetectMusicSubFolder(string root)
    {
        foreach (var candidate in new[] { "MUSIC", "Music" })
        {
            if (Directory.Exists(Path.Combine(root, candidate)))
                return candidate;
        }
        return string.Empty;
    }
}

/// <summary>複数プロバイダ（MTP + リムーバブルドライブ + 手動登録フォルダ）を束ねるプロバイダ</summary>
public sealed class CompositeDeviceProvider : IDeviceProvider
{
    private readonly IReadOnlyList<IDeviceProvider> _providers;

    public CompositeDeviceProvider(params IDeviceProvider[] providers) => _providers = providers;

    public async Task<IReadOnlyList<IDeviceStorage>> DiscoverStoragesAsync(CancellationToken cancellationToken = default)
    {
        var all = new List<IDeviceStorage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _providers)
        {
            try
            {
                var found = await provider.DiscoverStoragesAsync(cancellationToken).ConfigureAwait(false);
                foreach (var s in found)
                {
                    if (seen.Add(s.Info.Id))
                        all.Add(s);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        // 内蔵 → microSD → USB → 手動登録の順に並べる
        all.Sort((a, b) =>
        {
            int cmp = ((int)a.Info.Kind).CompareTo((int)b.Info.Kind);
            return cmp != 0 ? cmp : string.Compare(a.Info.DisplayLabel, b.Info.DisplayLabel, StringComparison.OrdinalIgnoreCase);
        });
        return all;
    }
}
