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

    /// <summary>
    /// タグ更新同期のため、プレイヤー上の既存ファイルをローカルの新しいファイルで置き換える。
    /// 新しいファイルを書き込んで検証し終えるまで既存ファイルには触れない。
    /// ファイルシステム接続では置き換え前のファイルを退避し、その場所を FileOpResult.BackupPath に返す。
    /// MTP 接続では退避できない（BackupPath = null）。
    /// </summary>
    Task<FileOpResult> ReplaceOnDeviceAsync(
        string localSourcePath,
        string existingDeviceFilePath,
        string runId,
        bool verifyCopies = true,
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

    internal FileSystemDeviceStorage WithInfo(DeviceStorageInfo info) => new(info, _fileOperator);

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

    /// <summary>置き換え前のファイルを退避するフォルダ名（ストレージ直下。拡張子 .old を付けるのでプレイヤーは曲として読み込まない）</summary>
    public const string BackupFolderName = ".MusicExplorer_backup";

    public Task<FileOpResult> ReplaceOnDeviceAsync(
        string localSourcePath,
        string existingDeviceFilePath,
        string runId,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default)
    {
        var rootNorm = PathUtil.NormalizeDirectory(Info.RootPath);
        if (!PathUtil.IsSameOrUnder(existingDeviceFilePath, rootNorm))
            throw new IOException($"プレイヤーのストレージ外のファイルは置き換えません: {existingDeviceFilePath}");
        var rel = Path.GetRelativePath(rootNorm, existingDeviceFilePath);
        var backupPath = Path.Combine(rootNorm, BackupFolderName, runId, rel + ".old");
        return _fileOperator.ReplaceAsync(localSourcePath, existingDeviceFilePath, backupPath, verifyCopies, cancellationToken);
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
            var drive = new DriveInfo(PathUtil.VolumeRoot(full));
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
                foreach (var drive in RemovableDrives())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var root = PathUtil.NormalizeDirectory(drive.RootDirectory.FullName);
                    // macOS では DriveInfo の Name も VolumeLabel もマウント先のパス（/Volumes/WALKMAN）なので、最後の名前を使う
                    var shortName = OperatingSystem.IsWindows() ? drive.Name.TrimEnd('\\') : Path.GetFileName(root);
                    var label = !OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(drive.VolumeLabel) ? shortName : drive.VolumeLabel.Trim();
                    var kind = GuessStorageKind(label);
                    var badge = MakeShortBadge(kind, label, shortName);
                    var musicSub = DetectMusicSubFolder(root);

                    var info = new DeviceStorageInfo(
                        Id: "fs:" + root,
                        DeviceName: label == shortName ? label : $"{label} ({shortName})",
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

    private static IEnumerable<DriveInfo> RemovableDrives() => OperatingSystem.IsMacOS()
        ? MacVolumes.Removable()
        : DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Removable && d.IsReady);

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
            || label.Contains("QP1R", StringComparison.OrdinalIgnoreCase)
            || label.Contains("QP2R", StringComparison.OrdinalIgnoreCase)
            || label.Contains("QUESTYLE", StringComparison.OrdinalIgnoreCase)
            || label.Contains("CAYIN", StringComparison.OrdinalIgnoreCase)
            || label.Contains("IBASSO", StringComparison.OrdinalIgnoreCase)
            || label.Contains("COWON", StringComparison.OrdinalIgnoreCase)
            || label.Contains("SONY", StringComparison.OrdinalIgnoreCase)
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
        var raw = new List<IDeviceStorage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in _providers)
        {
            try
            {
                var found = await provider.DiscoverStoragesAsync(cancellationToken).ConfigureAwait(false);
                foreach (var s in found)
                {
                    if (seen.Add(s.Info.Id))
                        raw.Add(s);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }

        var all = DeduplicateAcrossProviders(raw);

        // 内蔵 → microSD → USB → 手動登録の順に並べる
        all.Sort((a, b) =>
        {
            int cmp = ((int)a.Info.Kind).CompareTo((int)b.Info.Kind);
            return cmp != 0 ? cmp : string.Compare(a.Info.DisplayLabel, b.Info.DisplayLabel, StringComparison.OrdinalIgnoreCase);
        });
        return all;
    }

    /// <summary>
    /// QP1R などの DAP や WPD ラップ済み USB-MSC 機器が「MTP」と「リムーバブルドライブ」の両方で検出されたとき、
    /// 同一物理ボリュームを 1 対 1 で名寄せし、高速・安定な FileSystem 側を優先して重複を排除する。
    /// </summary>
    internal static List<IDeviceStorage> DeduplicateAcrossProviders(IReadOnlyList<IDeviceStorage> storages)
    {
        var fsList = storages.Where(s => s.Info.Connection == DeviceConnectionKind.FileSystem).ToList();
        var mtpList = storages.Where(s => s.Info.Connection == DeviceConnectionKind.Mtp).ToList();
        if (fsList.Count == 0 || mtpList.Count == 0)
            return [.. storages];

        var matchedFsIndices = new HashSet<int>();
        var result = new List<IDeviceStorage>(storages.Count);

        // FileSystem 側をベースに追加しつつ、一致する MTP エントリを 1 対 1 で除外する
        var enrichedFs = fsList.ToArray();
        var remainingMtp = new List<IDeviceStorage>();

        foreach (var mtp in mtpList)
        {
            int matchIdx = FindMatchingFileSystemStorage(mtp.Info, enrichedFs, matchedFsIndices);
            if (matchIdx >= 0)
            {
                matchedFsIndices.Add(matchIdx);
                // FileSystem 側が単なるドライブレター名だった場合、MTP 側の機器名・種別を引き継いで見やすくする
                enrichedFs[matchIdx] = EnrichFileSystemWithMtpMetadata(enrichedFs[matchIdx], mtp.Info);
            }
            else
            {
                remainingMtp.Add(mtp);
            }
        }

        result.AddRange(enrichedFs);
        result.AddRange(remainingMtp);
        return result;
    }

    private static int FindMatchingFileSystemStorage(
        DeviceStorageInfo mtp,
        IDeviceStorage[] fsList,
        HashSet<int> alreadyMatched)
    {
        var mtpDrive = TryExtractDriveLetter(mtp.RootPath)
                    ?? TryExtractDriveLetter(mtp.StorageName)
                    ?? TryExtractDriveLetter(mtp.DeviceName);

        // 1. ドライブレター一致（最も確実）
        if (mtpDrive.HasValue)
        {
            for (int i = 0; i < fsList.Length; i++)
            {
                if (alreadyMatched.Contains(i) || fsList[i].Info.Kind == DeviceStorageKind.CustomFolder) continue;
                var fsDrive = TryExtractDriveLetter(fsList[i].Info.RootPath);
                if (fsDrive.HasValue && fsDrive.Value == mtpDrive.Value)
                    return i;
            }
        }

        // 2. 総容量・空き容量の物理ボリューム一致（1 対 1 でペアリングするため同一容量の空 SD カード 2 枚でも潰れない）
        if (mtp.TotalBytes > 0)
        {
            int bestIdx = -1;
            long bestDiff = long.MaxValue;
            for (int i = 0; i < fsList.Length; i++)
            {
                if (alreadyMatched.Contains(i)) continue;
                var fs = fsList[i].Info;
                if (fs.Kind == DeviceStorageKind.CustomFolder || fs.TotalBytes <= 0) continue;

                long totalTolerance = Math.Max(4L * 1024 * 1024, fs.TotalBytes / 200); // 4MB または 0.5%
                long totalDiff = Math.Abs(mtp.TotalBytes - fs.TotalBytes);
                if (totalDiff > totalTolerance) continue;

                long freeDiff = Math.Abs(mtp.FreeBytes - fs.FreeBytes);
                if (freeDiff > 16L * 1024 * 1024) continue; // 16MB 以内

                long score = totalDiff + freeDiff;
                if (score < bestDiff)
                {
                    bestDiff = score;
                    bestIdx = i;
                }
            }
            if (bestIdx >= 0) return bestIdx;
        }

        return -1;
    }

    private static IDeviceStorage EnrichFileSystemWithMtpMetadata(IDeviceStorage fsStorage, DeviceStorageInfo mtp)
    {
        if (fsStorage is not FileSystemDeviceStorage fsImpl) return fsStorage;

        var fs = fsStorage.Info;
        var fsDrive = TryExtractDriveLetter(fs.RootPath);
        bool fsNameIsGeneric = fsDrive.HasValue
            && (fs.DeviceName.StartsWith($"{fsDrive.Value}:", StringComparison.OrdinalIgnoreCase)
                || fs.DeviceName.Contains("リムーバブル", StringComparison.OrdinalIgnoreCase));

        var newDeviceName = fsNameIsGeneric && !string.IsNullOrWhiteSpace(mtp.DeviceName)
            ? (fsDrive.HasValue ? $"{mtp.DeviceName} ({fsDrive.Value}:)" : mtp.DeviceName)
            : fs.DeviceName;

        var newKind = fs.Kind == DeviceStorageKind.RemovableDrive && mtp.Kind is DeviceStorageKind.Internal or DeviceStorageKind.MicroSd
            ? mtp.Kind
            : fs.Kind;

        var newBadge = newKind != fs.Kind
            ? (newKind == DeviceStorageKind.Internal ? "内蔵" : "microSD")
            : fs.DisplayLabel;

        if (newDeviceName == fs.DeviceName && newKind == fs.Kind && newBadge == fs.DisplayLabel)
            return fsStorage;

        var updated = fs with
        {
            DeviceName = newDeviceName,
            Kind = newKind,
            DisplayLabel = newBadge,
        };
        return fsImpl.WithInfo(updated);
    }

    internal static char? TryExtractDriveLetter(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().TrimStart('\\');
        if (s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':' && (s.Length == 2 || s[2] is '\\' or '/'))
            return char.ToUpperInvariant(s[0]);

        // "(E:)" のような表記も検出
        for (int i = 0; i + 3 < s.Length; i++)
        {
            if (s[i] == '(' && char.IsLetter(s[i + 1]) && s[i + 2] == ':' && s[i + 3] == ')')
                return char.ToUpperInvariant(s[i + 1]);
        }
        return null;
    }
}
