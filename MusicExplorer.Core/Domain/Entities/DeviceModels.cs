using MusicExplorer.Application;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Domain.Entities;

/// <summary>接続中（または手動登録された）オーディオプレイヤーの 1 ストレージ</summary>
public sealed record DeviceStorageInfo(
    string Id,
    string DeviceName,
    string StorageName,
    string DisplayLabel,
    string RootPath,
    string MusicSubFolder,
    DeviceStorageKind Kind,
    DeviceConnectionKind Connection,
    long TotalBytes = 0,
    long FreeBytes = 0,
    bool IsConnected = true)
{
    public long UsedBytes => TotalBytes > 0 ? Math.Max(0, TotalBytes - FreeBytes) : 0;
    public double UsedRatio => TotalBytes > 0 ? Math.Clamp((double)UsedBytes / TotalBytes, 0, 1) : 0;

    public string KindDisplay => Kind switch
    {
        DeviceStorageKind.Internal       => "内蔵ストレージ",
        DeviceStorageKind.MicroSd        => "microSD",
        DeviceStorageKind.RemovableDrive => "USB ドライブ",
        DeviceStorageKind.CustomFolder   => "登録フォルダ",
        _ => "ストレージ",
    };
}

/// <summary>プレイヤーのストレージ上で見つかった 1 曲のファイル情報</summary>
public sealed record DeviceTrackFile(
    string StorageId,
    string StorageLabel,
    DeviceStorageKind StorageKind,
    string FullPath,
    string RelativePath,
    string FileName,
    long FileSize,
    DateTime? ModifiedAt,
    IReadOnlyList<string> CompanionPaths)
{
    public string Extension => Path.GetExtension(FileName).ToLowerInvariant();
}

/// <summary>ある PC 楽曲がプレイヤー上のどのストレージに転送されているかの情報</summary>
public sealed class DevicePresence
{
    public static readonly DevicePresence Empty = new([]);

    public DevicePresence(
        IReadOnlyList<DeviceTrackFile> matches,
        int? albumTransferredTracks = null,
        int? albumTotalTracks = null,
        IReadOnlyList<DeviceTrackFile>? outdatedMatches = null,
        int albumNeedsUpdateTracks = 0)
    {
        Matches = matches;
        OutdatedMatches = outdatedMatches ?? [];
        AlbumTransferredTracks = albumTransferredTracks;
        AlbumTotalTracks = albumTotalTracks;
        AlbumNeedsUpdateTracks = albumNeedsUpdateTracks;
        StorageIds = matches.Select(m => m.StorageId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        StorageLabels = matches
            .OrderBy(m => m.StorageKind == DeviceStorageKind.Internal ? 0 : 1)
            .ThenBy(m => m.StorageLabel, StringComparer.OrdinalIgnoreCase)
            .Select(m => m.StorageLabel)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<DeviceTrackFile> Matches { get; }
    public IReadOnlyList<DeviceTrackFile> OutdatedMatches { get; }
    public IReadOnlyList<string> StorageIds { get; }
    public IReadOnlyList<string> StorageLabels { get; }
    public int? AlbumTransferredTracks { get; }
    public int? AlbumTotalTracks { get; }
    public int AlbumNeedsUpdateTracks { get; }

    public bool IsTransferred => Matches.Count > 0;
    public bool NeedsUpdate => OutdatedMatches.Count > 0 || AlbumNeedsUpdateTracks > 0;
    public bool IsPartiallyTransferred => AlbumTotalTracks is > 0 && AlbumTransferredTracks is > 0 && AlbumTransferredTracks < AlbumTotalTracks;
    public bool IsDuplicatedAcrossStorages => AlbumTotalTracks.HasValue ? _hasTrackDuplicatedAcrossStorages : StorageIds.Count > 1;
    private bool _hasTrackDuplicatedAcrossStorages;
    public bool IsOnInternal => Matches.Any(m => m.StorageKind == DeviceStorageKind.Internal);
    public bool IsOnExternal => Matches.Any(m => m.StorageKind != DeviceStorageKind.Internal);

    public DeviceSyncStatus SyncStatus =>
        Matches.Count == 0 ? DeviceSyncStatus.NotTransferred
        : NeedsUpdate ? DeviceSyncStatus.NeedsUpdate
        : IsDuplicatedAcrossStorages ? DeviceSyncStatus.DuplicatedAcrossStorages
        : DeviceSyncStatus.Transferred;

    /// <summary>バッジ表示用の簡潔な文字列（例: "内蔵", "microSD", "タグ更新 · microSD", "一部 3/10 · 内蔵"）</summary>
    public string BadgeText => StorageLabels.Count == 0
        ? string.Empty
        : NeedsUpdate
            ? (AlbumTotalTracks is > 0 && AlbumNeedsUpdateTracks < AlbumTotalTracks
                ? $"タグ更新 {AlbumNeedsUpdateTracks}/{AlbumTotalTracks} · {string.Join(" + ", StorageLabels)}"
                : $"タグ更新 · {string.Join(" + ", StorageLabels)}")
            : IsPartiallyTransferred
                ? $"{AlbumTransferredTracks}/{AlbumTotalTracks} · {string.Join(" + ", StorageLabels)}"
                : string.Join(" + ", StorageLabels);

    /// <summary>詳細表示用の文字列</summary>
    public string DetailText => StorageLabels.Count == 0
        ? "未転送"
        : NeedsUpdate
            ? (AlbumTotalTracks is > 0
                ? $"タグ更新あり・要同期（{AlbumNeedsUpdateTracks:N0} 曲 · {string.Join(", ", StorageLabels)}）"
                : $"タグ更新あり・要同期（{string.Join(", ", StorageLabels)}）")
            : IsPartiallyTransferred
                ? $"一部転送済み（{AlbumTransferredTracks:N0}/{AlbumTotalTracks:N0} 曲 · {string.Join(", ", StorageLabels)}）"
                : IsDuplicatedAcrossStorages
                    ? $"複数ストレージに重複（{string.Join(", ", StorageLabels)}）"
                    : AlbumTotalTracks is > 0
                        ? $"全 {AlbumTotalTracks:N0} 曲転送済み（{string.Join(", ", StorageLabels)}）"
                        : $"転送済み（{string.Join(", ", StorageLabels)}）";

    /// <summary>アルバム内の複数曲の DevicePresence を 1 つに集約する</summary>
    public static DevicePresence Aggregate(IReadOnlyList<DevicePresence> trackPresences)
    {
        if (trackPresences.Count == 0) return Empty;
        int transferredTracks = 0;
        int needsUpdateTracks = 0;
        bool anyDuplicated = false;
        var allMatches = new List<DeviceTrackFile>();
        var allOutdated = new List<DeviceTrackFile>();
        foreach (var p in trackPresences)
        {
            if (p.IsTransferred) transferredTracks++;
            if (p.NeedsUpdate) needsUpdateTracks++;
            if (p.IsDuplicatedAcrossStorages) anyDuplicated = true;
            allMatches.AddRange(p.Matches);
            allOutdated.AddRange(p.OutdatedMatches);
        }
        if (transferredTracks == 0) return Empty;
        return new DevicePresence(allMatches, transferredTracks, trackPresences.Count, allOutdated, needsUpdateTracks)
        {
            _hasTrackDuplicatedAcrossStorages = anyDuplicated,
        };
    }
}

/// <summary>プレイヤー比較一覧の 1 行</summary>
public sealed record PlayerComparisonItem(
    DeviceSyncStatus SyncStatus,
    LibraryTrack? LibraryTrack,
    DevicePresence Presence,
    DeviceTrackFile? DeviceOnlyFile)
{
    public string Title =>
        LibraryTrack?.Title
        ?? Path.GetFileNameWithoutExtension(DeviceOnlyFile?.FileName ?? string.Empty);

    public string Artist => LibraryTrack?.AlbumArtist ?? GuessFolderPart(DeviceOnlyFile?.RelativePath, 0) ?? "-";
    public string Album  => LibraryTrack?.Album       ?? GuessFolderPart(DeviceOnlyFile?.RelativePath, 1) ?? "-";
    public string FileName => LibraryTrack?.FileName  ?? DeviceOnlyFile?.FileName ?? string.Empty;
    public long FileSize   => LibraryTrack?.Asset.FileSize ?? DeviceOnlyFile?.FileSize ?? 0;
    public string Format   => LibraryTrack?.Format ?? Domain.AudioFormats.DefaultFormatLabel(FileName);
    public string Spec     => LibraryTrack?.Spec ?? "-";

    public string LocationPath => LibraryTrack?.CurrentPath ?? DeviceOnlyFile?.FullPath ?? string.Empty;

    public string StorageBadge => SyncStatus switch
    {
        DeviceSyncStatus.NotTransferred           => "未転送",
        DeviceSyncStatus.DeviceOnly               => $"{DeviceOnlyFile?.StorageLabel ?? "プレイヤー"}のみ",
        DeviceSyncStatus.NeedsUpdate              => Presence.BadgeText,
        DeviceSyncStatus.DuplicatedAcrossStorages => Presence.BadgeText,
        DeviceSyncStatus.Transferred              => Presence.BadgeText,
        _ => "",
    };

    private static string? GuessFolderPart(string? relativePath, int index)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        var dir = Path.GetDirectoryName(relativePath);
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var parts = dir.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        // 先頭が "MUSIC" / "Music" なら 1 段ずらす
        int offset = parts.Length > 0 && parts[0].Equals("music", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        int idx = offset + index;
        return idx < parts.Length ? parts[idx] : null;
    }
}

/// <summary>複数ストレージ（内蔵＋microSD 等）をまとめたプレイヤー比較結果</summary>
public sealed class PlayerComparisonSummary
{
    public IReadOnlyList<DeviceStorageInfo> ScannedStorages { get; init; } = [];
    public IReadOnlyDictionary<string, int> TrackCountByStorage { get; init; } = new Dictionary<string, int>();
    public IReadOnlyList<DeviceTrackFile> AllDeviceFiles { get; init; } = [];
    public IReadOnlyList<PlayerComparisonItem> Items { get; init; } = [];

    /// <summary>PC ライブラリ上の現在パス → 転送状態（ライブラリタブのハイライト用）</summary>
    public IReadOnlyDictionary<string, DevicePresence> PresenceByLibraryPath { get; init; }
        = new Dictionary<string, DevicePresence>(StringComparer.OrdinalIgnoreCase);

    /// <summary>(小文字ファイル名, ファイルサイズ) → 転送状態（ファイル一覧タブのハイライト用）</summary>
    public IReadOnlyDictionary<(string FileNameLower, long FileSize), DevicePresence> PresenceByFileNameAndSize { get; init; }
        = new Dictionary<(string, long), DevicePresence>();

    public int TotalLibraryTracks { get; init; }
    public int TransferredCount { get; init; }
    public int NeedsUpdateCount { get; init; }
    public int NotTransferredCount { get; init; }
    public int DuplicatedAcrossStoragesCount { get; init; }
    public int DeviceOnlyCount { get; init; }
    public int TotalDeviceTracks { get; init; }

    /// <summary>指定パスまたはファイル名＋サイズから転送状態を取得する</summary>
    public DevicePresence FindPresence(string? filePath, long fileSize)
    {
        if (!string.IsNullOrEmpty(filePath) && PresenceByLibraryPath.TryGetValue(filePath, out var byPath))
            return byPath;
        if (!string.IsNullOrEmpty(filePath))
        {
            var key = (Path.GetFileName(filePath).ToLowerInvariant(), fileSize);
            if (PresenceByFileNameAndSize.TryGetValue(key, out var byKey))
                return byKey;
        }
        return DevicePresence.Empty;
    }
}

/// <summary>preferences.json に保存する手動登録ストレージ</summary>
public sealed class RegisteredDeviceStorage
{
    public string Name { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public DeviceStorageKind Kind { get; set; } = DeviceStorageKind.CustomFolder;
}
