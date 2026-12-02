using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.Converters;

namespace MusicExplorer.Presentation.ViewModels;

/// <summary>「ファイル一覧」タブの 1 行</summary>
public sealed class TrackAssetViewModel : ViewModelBase
{
    private DevicePresence _devicePresence = DevicePresence.Empty;

    public TrackAsset Asset { get; }

    public TrackAssetViewModel(TrackAsset asset, DevicePresence? devicePresence = null)
    {
        Asset = asset;
        if (devicePresence != null) _devicePresence = devicePresence;
    }

    public AssetStatus Status => Asset.Status;
    public string StatusDisplay => StatusText(Asset.Status);
    public string FileName => Asset.FileName;
    public string Artist => Asset.NormalizedAlbumArtist ?? Asset.NormalizedArtist ?? Asset.Metadata?.Artist ?? "-";
    public string Album => Asset.Metadata?.Album ?? "-";
    public string Title => Asset.Metadata?.Title ?? Path.GetFileNameWithoutExtension(Asset.SourcePath);
    public string QualitySpec => $"{Asset.FormatLabel} {Asset.SpecDisplay}";
    public AudioQualityTier QualityTier => Asset.QualityTier;
    public long FileSize => Asset.FileSize;
    public string FileSizeText => FileSizeConverter.Format(Asset.FileSize);
    public string DurationText => AudioFormats.FormatDuration(Asset.Metadata?.DurationSeconds ?? 0);
    public string OutputPath => Asset.OutputPath ?? string.Empty;
    public string SourcePath => Asset.SourcePath;
    public string Message => Asset.ErrorMessage ?? string.Empty;

    public DevicePresence DevicePresence => _devicePresence;
    public DeviceSyncStatus DeviceSyncStatus => _devicePresence.SyncStatus;
    public bool IsTransferredOnDevice => _devicePresence.IsTransferred;
    public string DeviceBadgeText => _devicePresence.IsTransferred ? "✓ " + _devicePresence.BadgeText : "";

    public void ApplyDevicePresence(DevicePresence presence)
    {
        if (ReferenceEquals(_devicePresence, presence)) return;
        _devicePresence = presence;
        OnPropertiesChanged(nameof(DevicePresence), nameof(DeviceSyncStatus), nameof(IsTransferredOnDevice), nameof(DeviceBadgeText));
    }

    public void NotifyStatusChanged() => OnPropertiesChanged(nameof(Status), nameof(StatusDisplay));

    public string CompanionsText
    {
        get
        {
            var tags = new List<string>();
            if (Asset.HasAnyArtwork) tags.Add(Asset.HasExternalArtwork ? "ジャケ(外)" : "ジャケ");
            if (Asset.HasAnyLyrics) tags.Add(Asset.HasExternalLyrics ? "歌詞(外)" : "歌詞");
            if (Asset.HasCueSheet) tags.Add("CUE");
            if (Asset.HasRipLog) tags.Add("LOG");
            return string.Join(" ", tags);
        }
    }

    public bool Matches(string filter, string search)
    {
        if (filter == "プレイヤー転送済み")
        {
            if (!IsTransferredOnDevice) return false;
        }
        else if (filter == "プレイヤー未転送")
        {
            if (IsTransferredOnDevice) return false;
        }
        else if (filter != "すべて" && !StatusDisplay.StartsWith(filter, StringComparison.Ordinal))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(search)) return true;
        var q = search.Trim();
        return FileName.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Artist.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Album.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Title.Contains(q, StringComparison.OrdinalIgnoreCase)
            || QualitySpec.Contains(q, StringComparison.OrdinalIgnoreCase)
            || DeviceBadgeText.Contains(q, StringComparison.OrdinalIgnoreCase)
            || SourcePath.Contains(q, StringComparison.OrdinalIgnoreCase)
            || OutputPath.Contains(q, StringComparison.OrdinalIgnoreCase)
            || Message.Contains(q, StringComparison.OrdinalIgnoreCase);
    }

    public static string StatusText(AssetStatus status) => status switch
    {
        AssetStatus.MetadataOk      => "整理予定",
        AssetStatus.PartialMetadata => "整理予定（一部タグ欠損）",
        AssetStatus.NoMetadata      => "整理予定（タグなし）",
        AssetStatus.Duplicate       => "重複",
        AssetStatus.Processed       => "処理済み",
        AssetStatus.Skipped         => "スキップ",
        AssetStatus.Filtered        => "対象外",
        AssetStatus.Error           => "エラー",
        _ => "スキャン済み",
    };
}
