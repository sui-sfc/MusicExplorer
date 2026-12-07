namespace MusicExplorer.Domain.Enums;

/// <summary>オーディオプレイヤー（DAP）のストレージ種別</summary>
public enum DeviceStorageKind
{
    /// <summary>内蔵ストレージ（内部共有ストレージ）</summary>
    Internal,
    /// <summary>microSD / SD カード</summary>
    MicroSd,
    /// <summary>USB マスストレージ / リムーバブルドライブ</summary>
    RemovableDrive,
    /// <summary>手動登録したフォルダ</summary>
    CustomFolder,
}

/// <summary>オーディオプレイヤーの接続方式</summary>
public enum DeviceConnectionKind
{
    /// <summary>ドライブレター・ローカルフォルダ・USB マスストレージ</summary>
    FileSystem,
    /// <summary>MTP / WPD（Walkman / Astell&amp;Kern / FiiO / Android DAP 等）</summary>
    Mtp,
}

/// <summary>PC ライブラリとオーディオプレイヤー間の転送状態</summary>
public enum DeviceSyncStatus
{
    /// <summary>プレイヤーのどのストレージにも存在しない</summary>
    NotTransferred,
    /// <summary>内蔵または microSD のいずれかに転送済み</summary>
    Transferred,
    /// <summary>転送済みだが PC 側でタグ等が更新されている（プレイヤーへ再同期が必要）</summary>
    NeedsUpdate,
    /// <summary>内蔵と microSD など複数ストレージに重複して存在</summary>
    DuplicatedAcrossStorages,
    /// <summary>プレイヤーにのみ存在（PC ライブラリ未登録・取り込み候補）</summary>
    DeviceOnly,
}
