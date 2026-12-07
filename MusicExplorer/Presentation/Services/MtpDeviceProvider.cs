using System.Collections.Concurrent;
using MediaDevices;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Presentation.Services;

/// <summary>
/// Windows Portable Devices (WPD / MTP) 経由で接続されたオーディオプレイヤー
/// （Walkman / Astell&amp;Kern / FiiO / HiBy / Shanling / Android DAP 等）と、
/// その内部の複数ストレージ（内蔵ストレージ＋microSD 等）を自動検出するプロバイダ。
/// </summary>
public sealed class MtpDeviceProvider : IDeviceProvider
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DeviceLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly IFileOperator _fileOperator;

    public MtpDeviceProvider(IFileOperator? fileOperator = null)
        => _fileOperator = fileOperator ?? new FileOperator();

    public Task<IReadOnlyList<IDeviceStorage>> DiscoverStoragesAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<IDeviceStorage>>(() =>
        {
            var storages = new List<IDeviceStorage>();
            try
            {
                var mountedDriveLetters = GetMountedDriveLetters();
                var devices = MediaDeviceManager.Instance.GetDevices() ?? [];
                foreach (var device in devices)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (IsWindowsMassStorageDeviceId(device.DeviceId))
                        continue;

                    try
                    {
                        var deviceLock = DeviceLocks.GetOrAdd(device.DeviceId, _ => new SemaphoreSlim(1, 1));
                        deviceLock.Wait(cancellationToken);
                        try
                        {
                            device.Connect();
                            if (IsMassStorageWrappedDevice(device))
                                continue;

                            var friendly = CleanName(device.FriendlyName) ?? CleanName(device.Model) ?? CleanName(device.Description) ?? "オーディオプレイヤー";
                            var drives = device.GetDrives()?.ToArray() ?? [];
                            if (drives.Length == 0) continue;

                            int internalIndex = 0;
                            int sdIndex = 0;
                            for (int i = 0; i < drives.Length; i++)
                            {
                                var drive = drives[i];
                                if (drive == null) continue;

                                var rawName = CleanName(drive.Name) ?? CleanName(drive.VolumeLabel) ?? $"ストレージ {i + 1}";
                                var rootDir = drive.RootDirectory?.FullName ?? ("\\" + rawName);

                                // Windows のドライブレター（E:\ 等）として既にマウントされているボリュームは
                                // RemovableDriveProvider 側で直接・高速に扱うため MTP 側では重複登録しない
                                if (IsAlreadyMountedDriveLetter(rootDir, mountedDriveLetters)
                                    || IsAlreadyMountedDriveLetter(rawName, mountedDriveLetters))
                                    continue;

                                var kind = ClassifyMtpDrive(rawName, i, drives.Length);

                                string badge;
                                if (kind == DeviceStorageKind.Internal)
                                {
                                    internalIndex++;
                                    badge = internalIndex == 1 ? "内蔵" : $"内蔵{internalIndex}";
                                }
                                else if (kind == DeviceStorageKind.MicroSd)
                                {
                                    sdIndex++;
                                    badge = sdIndex == 1 ? "microSD" : $"microSD{sdIndex}";
                                }
                                else
                                {
                                    badge = rawName.Length <= 12 ? rawName : rawName[..12];
                                }

                                var musicSub = DetectMtpMusicFolder(device, rootDir);
                                var info = new DeviceStorageInfo(
                                    Id: $"mtp:{device.DeviceId}|{rootDir}",
                                    DeviceName: friendly,
                                    StorageName: rawName,
                                    DisplayLabel: badge,
                                    RootPath: rootDir,
                                    MusicSubFolder: musicSub,
                                    Kind: kind,
                                    Connection: DeviceConnectionKind.Mtp,
                                    TotalBytes: (long)drive.TotalSize,
                                    FreeBytes: (long)drive.AvailableFreeSpace,
                                    IsConnected: true);

                                storages.Add(new MtpDeviceStorage(device.DeviceId, info, deviceLock, _fileOperator));
                            }
                        }
                        finally
                        {
                            try { device.Disconnect(); } catch { }
                            deviceLock.Release();
                        }
                    }
                    catch (OperationCanceledException) { throw; }
                    catch
                    {
                        // ロック中・認証待ちのデバイスは安全にスキップ
                    }
                }
            }
            catch (OperationCanceledException) { throw; }
            catch
            {
                // WPD サービス利用不可環境でもアプリを落とさない
            }
            return storages;
        }, cancellationToken);

    private static HashSet<char> GetMountedDriveLetters()
    {
        var set = new HashSet<char>();
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.IsReady && d.Name.Length >= 2 && d.Name[1] == ':' && char.IsLetter(d.Name[0]))
                    set.Add(char.ToUpperInvariant(d.Name[0]));
            }
        }
        catch { }
        return set;
    }

    /// <summary>
    /// Windows が USB マスストレージ（リムーバブルドライブ）を WPD 経由で二重公開している場合の DeviceId を判定する。
    /// 例: \\?\wpdbusenumroot#umb#..., \\?\storage#volume#..., \\?\usbstor#...
    /// </summary>
    internal static bool IsWindowsMassStorageDeviceId(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return false;
        return deviceId.Contains("wpdbusenumroot", StringComparison.OrdinalIgnoreCase)
            || deviceId.Contains("storage#volume", StringComparison.OrdinalIgnoreCase)
            || deviceId.Contains("usbstor#", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsMassStorageWrappedDevice(MediaDevice device)
    {
        try
        {
            if (IsWindowsMassStorageDeviceId(device.PnPDeviceID))
                return true;
            var protocol = CleanName(device.Protocol);
            if (!string.IsNullOrEmpty(protocol)
                && (protocol.StartsWith("MSC", StringComparison.OrdinalIgnoreCase)
                    || protocol.Contains("Mass Storage", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        catch { }
        return false;
    }

    private static bool IsAlreadyMountedDriveLetter(string? pathOrName, HashSet<char> mountedDriveLetters)
    {
        if (string.IsNullOrWhiteSpace(pathOrName) || mountedDriveLetters.Count == 0) return false;
        var s = pathOrName.Trim().TrimStart('\\');
        if (s.Length >= 2 && char.IsLetter(s[0]) && s[1] == ':' && (s.Length == 2 || s[2] is '\\' or '/'))
            return mountedDriveLetters.Contains(char.ToUpperInvariant(s[0]));
        return false;
    }

    private static DeviceStorageKind ClassifyMtpDrive(string name, int index, int totalDrives)
    {
        if (name.Contains("SD", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Card", StringComparison.OrdinalIgnoreCase)
            || name.Contains("カード", StringComparison.OrdinalIgnoreCase)
            || name.Contains("External", StringComparison.OrdinalIgnoreCase)
            || name.Contains("外部", StringComparison.OrdinalIgnoreCase)
            || name.Contains("TF", StringComparison.OrdinalIgnoreCase))
            return DeviceStorageKind.MicroSd;

        if (name.Contains("Internal", StringComparison.OrdinalIgnoreCase)
            || name.Contains("内部", StringComparison.OrdinalIgnoreCase)
            || name.Contains("内蔵", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Phone", StringComparison.OrdinalIgnoreCase)
            || name.Contains("本体", StringComparison.OrdinalIgnoreCase)
            || index == 0)
            return DeviceStorageKind.Internal;

        return totalDrives > 1 ? DeviceStorageKind.MicroSd : DeviceStorageKind.Internal;
    }

    private static string DetectMtpMusicFolder(MediaDevice device, string rootDir)
    {
        try
        {
            var dirInfo = device.GetDirectoryInfo(rootDir);
            foreach (var sub in dirInfo.EnumerateDirectories())
            {
                if (sub.Name.Equals("MUSIC", StringComparison.OrdinalIgnoreCase))
                    return sub.Name;
            }
        }
        catch { }
        return "MUSIC";
    }

    private static string? CleanName(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        var t = s.Trim('\0', ' ');
        return t.Length == 0 ? null : t;
    }
}

/// <summary>MTP / WPD デバイス上の 1 ストレージに対するスキャン・取り込み・転送実装</summary>
internal sealed class MtpDeviceStorage : IDeviceStorage
{
    private static readonly HashSet<string> SkippedMtpFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Android", "DCIM", "Pictures", "Movies", "Documents", "Alarms",
        "Notifications", "Ringtones", "Podcasts", "Audiobooks", "LOST.DIR",
        ".thumbnails", ".trash", "System Volume Information",
    };

    private readonly string _deviceId;
    private readonly SemaphoreSlim _deviceLock;
    private readonly IFileOperator _fileOperator;

    public MtpDeviceStorage(string deviceId, DeviceStorageInfo info, SemaphoreSlim deviceLock, IFileOperator fileOperator)
    {
        _deviceId = deviceId;
        Info = info;
        _deviceLock = deviceLock;
        _fileOperator = fileOperator;
    }

    public DeviceStorageInfo Info { get; }

    public async Task<IReadOnlyList<DeviceTrackFile>> ScanTracksAsync(
        IProgress<int>? foundCount = null,
        CancellationToken cancellationToken = default)
    {
        await _deviceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run<IReadOnlyList<DeviceTrackFile>>(() =>
            {
                var device = FindDevice();
                if (device == null) return [];

                device.Connect();
                try
                {
                    var results = new List<DeviceTrackFile>();
                    var rootInfo = device.GetDirectoryInfo(Info.RootPath);
                    var queue = new Queue<MediaDirectoryInfo>();
                    queue.Enqueue(rootInfo);

                    var rootPrefix = Info.RootPath.TrimEnd('\\');
                    var musicPrefix = string.IsNullOrWhiteSpace(Info.MusicSubFolder)
                        ? rootPrefix
                        : rootPrefix + "\\" + Info.MusicSubFolder;

                    while (queue.Count > 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var dir = queue.Dequeue();

                        try
                        {
                            foreach (var sub in dir.EnumerateDirectories())
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if (!SkippedMtpFolders.Contains(sub.Name))
                                    queue.Enqueue(sub);
                            }

                            var audioEntries = new List<MediaFileInfo>();
                            var lyricsByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                            var coverPaths = new List<string>();

                            foreach (var f in dir.EnumerateFiles())
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                var ext = Path.GetExtension(f.Name.AsSpan());
                                if (AudioFormats.IsSupportedAudioExtension(ext))
                                    audioEntries.Add(f);
                                else if (AudioFormats.IsLyricsExtension(ext))
                                    lyricsByName.TryAdd(f.Name, f.FullName);
                                else if (AudioFormats.ClassifyAlbumCompanion(f.Name) is CompanionKind.Artwork or CompanionKind.CueSheet or CompanionKind.RipLog)
                                    coverPaths.Add(f.FullName);
                            }

                            foreach (var f in audioEntries)
                            {
                                var companions = new List<string>();
                                var stem = Path.GetFileNameWithoutExtension(f.Name);
                                foreach (var lext in new[] { ".lrc", ".krc", ".srt", ".vtt", ".txt" })
                                {
                                    if (lyricsByName.TryGetValue(f.Name + lext, out var exact)) companions.Add(exact);
                                    if (lyricsByName.TryGetValue(stem + lext, out var byStem)) companions.Add(byStem);
                                }
                                companions.AddRange(coverPaths);

                                var rel = StripPrefix(f.FullName, musicPrefix, rootPrefix);
                                results.Add(new DeviceTrackFile(
                                    StorageId: Info.Id,
                                    StorageLabel: Info.DisplayLabel,
                                    StorageKind: Info.Kind,
                                    FullPath: f.FullName,
                                    RelativePath: rel,
                                    FileName: f.Name,
                                    FileSize: (long)f.Length,
                                    ModifiedAt: f.LastWriteTime,
                                    CompanionPaths: companions));
                            }

                            if (audioEntries.Count > 0)
                                foundCount?.Report(results.Count);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { }
                    }

                    results.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
                    return results;
                }
                finally
                {
                    try { device.Disconnect(); } catch { }
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _deviceLock.Release();
        }
    }

    public async Task<FileOpResult> CopyFromDeviceAsync(
        string deviceFilePath,
        string localDestPath,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default)
    {
        var destDir = Path.GetDirectoryName(localDestPath);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        // 先に一時ファイルへダウンロードしてから、上書きしない FileOperator 経由で安全に配置する
        var tmpFile = Path.Combine(Path.GetTempPath(), $"me_mtp_{Guid.NewGuid():N}{Path.GetExtension(localDestPath)}");
        try
        {
            await _deviceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var device = FindDevice() ?? throw new IOException($"プレイヤーが切断されました: {Info.DeviceName}");
                device.Connect();
                try
                {
                    await device.DownloadFileAsync(deviceFilePath, tmpFile, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    try { device.Disconnect(); } catch { }
                }
            }
            finally
            {
                _deviceLock.Release();
            }

            return await _fileOperator.MoveAsync(tmpFile, localDestPath, verifyCopies, knownSourceHash: null, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            if (File.Exists(tmpFile))
                try { File.Delete(tmpFile); } catch { }
        }
    }

    public async Task<FileOpResult> CopyToDeviceAsync(
        string localSourcePath,
        string deviceRelativePath,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default)
    {
        var basePath = string.IsNullOrWhiteSpace(Info.MusicSubFolder)
            ? Info.RootPath.TrimEnd('\\')
            : Info.RootPath.TrimEnd('\\') + "\\" + Info.MusicSubFolder;
        var cleanRel = deviceRelativePath.Replace('/', '\\').TrimStart('\\');
        var remotePath = basePath + "\\" + cleanRel;
        var remoteDir = Path.GetDirectoryName(remotePath);
        // 転送中は PC 側の元ファイルをロックする（タグ書き込みと重なったら、そのファイルだけ順番を待つ）
        using var sourceLock = await FileAccessGate.Shared.LockAsync(localSourcePath, cancellationToken).ConfigureAwait(false);

        await _deviceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var device = FindDevice() ?? throw new IOException($"プレイヤーが切断されました: {Info.DeviceName}");
            device.Connect();
            try
            {
                if (await device.FileExistsAsync(remotePath, cancellationToken).ConfigureAwait(false))
                {
                    var remoteInfo = await device.GetFileInfoAsync(remotePath, cancellationToken).ConfigureAwait(false);
                    var localLen = new FileInfo(localSourcePath).Length;
                    if ((long)remoteInfo.Length == localLen)
                        return new FileOpResult(remotePath, FileOpOutcome.AlreadyExists, null);

                    // サイズが異なる場合は上書きせず連番を付ける
                    for (int n = 1; ; n++)
                    {
                        var candidate = FileOperator.Numbered(remotePath, n);
                        if (!await device.FileExistsAsync(candidate, cancellationToken).ConfigureAwait(false))
                        {
                            remotePath = candidate;
                            break;
                        }
                    }
                }

                if (!string.IsNullOrEmpty(remoteDir))
                    await EnsureRemoteDirectoryAsync(device, Info.RootPath.TrimEnd('\\'), remoteDir, cancellationToken).ConfigureAwait(false);

                await device.UploadFileAsync(localSourcePath, remotePath, cancellationToken).ConfigureAwait(false);
                if (verifyCopies)
                {
                    var expectedLen = new FileInfo(localSourcePath).Length;
                    var uploadedInfo = await device.GetFileInfoAsync(remotePath, cancellationToken).ConfigureAwait(false);
                    if ((long)uploadedInfo.Length != expectedLen)
                        throw new IOException($"MTP 転送後のサイズが一致しません（期待: {expectedLen}, 実際: {uploadedInfo.Length}）: {remotePath}");
                }
                return new FileOpResult(remotePath, FileOpOutcome.Done, null);
            }
            finally
            {
                try { device.Disconnect(); } catch { }
            }
        }
        finally
        {
            _deviceLock.Release();
        }
    }

    public async Task DeleteFromDeviceAsync(string deviceFilePath, CancellationToken cancellationToken = default)
    {
        await _deviceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var device = FindDevice() ?? throw new IOException($"プレイヤーが切断されました: {Info.DeviceName}");
            device.Connect();
            try
            {
                if (await device.FileExistsAsync(deviceFilePath, cancellationToken).ConfigureAwait(false))
                    await device.DeleteFileAsync(deviceFilePath, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                try { device.Disconnect(); } catch { }
            }
        }
        finally
        {
            _deviceLock.Release();
        }
    }

    public async Task<FileOpResult> ReplaceOnDeviceAsync(
        string localSourcePath,
        string existingDeviceFilePath,
        string runId,
        bool verifyCopies = true,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(localSourcePath))
            throw new FileNotFoundException($"同期元のファイルが見つかりません: {localSourcePath}", localSourcePath);

        var expectedLen = new FileInfo(localSourcePath).Length;
        var remoteDir = Path.GetDirectoryName(existingDeviceFilePath);
        var fileName = Path.GetFileName(existingDeviceFilePath);
        // プレイヤーが曲として読み込まない拡張子の一時ファイル名で先に書き込む
        var tempName = $"{fileName}.{runId[..Math.Min(8, runId.Length)]}.me-new";
        var tempPath = string.IsNullOrEmpty(remoteDir) ? tempName : Path.Combine(remoteDir, tempName);
        using var sourceLock = await FileAccessGate.Shared.LockAsync(localSourcePath, cancellationToken).ConfigureAwait(false);

        await _deviceLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var device = FindDevice() ?? throw new IOException($"プレイヤーが切断されました: {Info.DeviceName}");
            device.Connect();
            try
            {
                if (!string.IsNullOrEmpty(remoteDir))
                    await EnsureRemoteDirectoryAsync(device, Info.RootPath.TrimEnd('\\'), remoteDir, cancellationToken).ConfigureAwait(false);

                if (await device.FileExistsAsync(tempPath, cancellationToken).ConfigureAwait(false))
                    await device.DeleteFileAsync(tempPath, cancellationToken).ConfigureAwait(false);

                // 1) 新しいファイルを一時名で書き込み、サイズを必ず検証する（この時点では既存ファイルに触れない）
                await device.UploadFileAsync(localSourcePath, tempPath, cancellationToken).ConfigureAwait(false);
                var uploadedInfo = await device.GetFileInfoAsync(tempPath, cancellationToken).ConfigureAwait(false);
                if ((long)uploadedInfo.Length != expectedLen)
                {
                    try { await device.DeleteFileAsync(tempPath, CancellationToken.None).ConfigureAwait(false); } catch { }
                    throw new IOException($"MTP 同期後のサイズが一致しません（期待: {expectedLen}, 実際: {uploadedInfo.Length}）: {existingDeviceFilePath}");
                }

                // 2) 検証できてから既存ファイルを削除し、一時ファイルを元の名前に変える。
                //    名前の変更に失敗しても新しい内容は一時ファイルとして残る。
                if (await device.FileExistsAsync(existingDeviceFilePath, CancellationToken.None).ConfigureAwait(false))
                    await device.DeleteFileAsync(existingDeviceFilePath, CancellationToken.None).ConfigureAwait(false);
                await device.RenameAsync(tempPath, fileName, CancellationToken.None).ConfigureAwait(false);

                return new FileOpResult(existingDeviceFilePath, FileOpOutcome.Done, null);
            }
            finally
            {
                try { device.Disconnect(); } catch { }
            }
        }
        finally
        {
            _deviceLock.Release();
        }
    }

    private static async Task EnsureRemoteDirectoryAsync(MediaDevice device, string rootPath, string targetDir, CancellationToken ct)
    {
        if (await device.DirectoryExistsAsync(targetDir, ct).ConfigureAwait(false)) return;

        var rel = targetDir.StartsWith(rootPath, StringComparison.OrdinalIgnoreCase)
            ? targetDir[rootPath.Length..].TrimStart('\\')
            : targetDir.TrimStart('\\');

        var current = rootPath;
        foreach (var part in rel.Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            current = current + "\\" + part;
            if (!await device.DirectoryExistsAsync(current, ct).ConfigureAwait(false))
                await device.CreateDirectoryAsync(current, ct).ConfigureAwait(false);
        }
    }

    private MediaDevice? FindDevice() =>
        MediaDeviceManager.Instance.GetDevices()?.FirstOrDefault(d => string.Equals(d.DeviceId, _deviceId, StringComparison.OrdinalIgnoreCase));

    private static string StripPrefix(string fullPath, string musicPrefix, string rootPrefix)
    {
        if (fullPath.StartsWith(musicPrefix + "\\", StringComparison.OrdinalIgnoreCase))
            return fullPath[(musicPrefix.Length + 1)..];
        if (fullPath.StartsWith(rootPrefix + "\\", StringComparison.OrdinalIgnoreCase))
            return fullPath[(rootPrefix.Length + 1)..];
        return fullPath.TrimStart('\\');
    }
}
