namespace MusicExplorer.Domain.Enums;

/// <summary>楽曲ファイルの処理状態</summary>
public enum AssetStatus
{
    Scanned,
    MetadataOk,
    PartialMetadata,
    NoMetadata,
    Duplicate,
    Processed,
    Skipped,
    Filtered,
    Error,
}
