namespace MusicExplorer.Domain.Enums;

/// <summary>実行モード</summary>
public enum OperationMode
{
    /// <summary>確認のみ（ファイルを変更しない）</summary>
    DryRun,
    /// <summary>出力先へコピー（元ファイルは残す）</summary>
    Copy,
    /// <summary>出力先へ移動（元ファイルは削除される）</summary>
    Move,
}
