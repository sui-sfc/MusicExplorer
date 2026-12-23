namespace Explorer.Common;

/// <summary>ファイルの処理状態</summary>
public enum AssetStatus
{
    /// <summary>ファイルを検出した初期状態</summary>
    Scanned,
    /// <summary>整理に必要なメタデータを取得済み</summary>
    MetadataOk,
    /// <summary>メタデータはあるが、整理に必要な項目が足りない</summary>
    PartialMetadata,
    /// <summary>メタデータ取得不可</summary>
    NoMetadata,
    /// <summary>重複ファイルとして検出</summary>
    Duplicate,
    /// <summary>処理完了（コピー/移動済み）</summary>
    Processed,
    /// <summary>出力先に同一内容のファイルが既にあるためスキップ</summary>
    Skipped,
    /// <summary>フィルタで対象外</summary>
    Filtered,
    /// <summary>エラー発生</summary>
    Error,
}
