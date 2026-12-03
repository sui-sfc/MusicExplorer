using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Domain.Entities;

/// <summary>1回の整理処理に使う設定</summary>
public sealed class AppSettings
{
    public string InputDirectory { get; set; } = string.Empty;
    public string OutputDirectory { get; set; } = string.Empty;

    /// <summary>フォルダ構成テンプレート（例: {albumartist}/{year} - {album}/{disc_folder}）</summary>
    public string FolderTemplate { get; set; } = "{albumartist}/{year} - {album}/{disc_folder}";

    /// <summary>ファイル名テンプレート（空なら元のファイル名のまま。拡張子は自動で付く）</summary>
    public string FileNameTemplate { get; set; } = string.Empty;

    public OperationMode Mode { get; set; } = OperationMode.DryRun;

    /// <summary>重複ファイルの退避先（空なら重複はその場に残す）</summary>
    public string TrashDirectory { get; set; } = string.Empty;

    public int MaxDegreeOfParallelism { get; set; } = 4;

    // ---- 絞り込み ----
    public int? FilterStartYear { get; set; }
    public int? FilterEndYear { get; set; }
    public AudioQualityFilter QualityFilter { get; set; } = AudioQualityFilter.All;

    /// <summary>対象にする最低レーティング（0 ならすべて対象、1〜5 ならその★以上のみ）</summary>
    public int MinRating { get; set; }

    // ---- オーディオマニア向け付属ファイル・歌詞・ジャケット設定 ----

    /// <summary>歌詞サイドカー（.lrc / 同名 .txt / .srt 等）を曲と一緒にコピー/移動し、リネーム時は追従させる</summary>
    public bool IncludeLyricsSidecars { get; set; } = true;

    /// <summary>外部の歌詞ファイルがない場合、タグ埋め込み歌詞を曲と同じフォルダへ .lrc / .txt として書き出す</summary>
    public bool ExportEmbeddedLyrics { get; set; }

    /// <summary>アルバムフォルダ付属ファイル（cover.jpg / folder.jpg / .cue / .log / .pdf / .m3u8 等）を同じ整理先フォルダへ配置する</summary>
    public bool IncludeAlbumCompanions { get; set; } = true;

    /// <summary>アルバムフォルダ内の定番名以外の画像ファイル（スキャン画像等）もすべて一緒に配置する</summary>
    public bool IncludeAllFolderImages { get; set; }

    /// <summary>整理先アルバムフォルダに外部ジャケット写真がない場合、埋め込みジャケットを cover.jpg 等として同じフォルダへ書き出す</summary>
    public bool ExportEmbeddedCoverArt { get; set; } = true;

    /// <summary>外部ジャケット写真がある場合も、指定した標準名（cover.jpg / folder.jpg 等）で同じフォルダに配置する</summary>
    public bool StandardizeCoverFileName { get; set; }

    /// <summary>書き出し・標準化時のジャケット写真ファイル名（拡張子なし。既定: cover）</summary>
    public string CoverArtBaseName { get; set; } = "cover";

    // ---- 安全性・動作設定 ----

    /// <summary>コピー後にハッシュで内容を検証する</summary>
    public bool VerifyCopies { get; set; } = true;

    /// <summary>重複検出を行う</summary>
    public bool DetectDuplicates { get; set; } = true;

    /// <summary>前回読み取ったタグ・ハッシュを再利用する（ファイルが変わっていない場合のみ）</summary>
    public bool UseMetadataCache { get; set; } = true;

    /// <summary>MOVE 実行後に空になった入力側のサブフォルダを自動で削除する</summary>
    public bool CleanEmptySourceFolders { get; set; }

    /// <summary>入力と保存先に同じフォルダを指定した「その場直接移動（In-place MOVE）」を許可する（自己責任・同一ドライブなら File.Move で爆速）</summary>
    public bool AllowInPlaceMove { get; set; }

    /// <summary>高速直接移動（自己責任）: 別ドライブ間の MOVE でも SHA-256 再読込検証とディスク同期を省略して高速化する</summary>
    public bool FastDirectMove { get; set; }

    /// <summary>タグ情報（アーティスト・アルバム）がないファイルの置き場所（空なら Unknown 等でテンプレートに従う）</summary>
    public string NoMetadataFolderName { get; set; } = string.Empty;

    /// <summary>診断用の詳細ログを出す</summary>
    public bool VerboseLog { get; set; }

    /// <summary>重複タブでユーザーが「これを残す」に指定したファイルパス群（次回実行時に優先保持する）</summary>
    public IReadOnlyCollection<string>? PreferredDuplicateKeepPaths { get; set; }

    public AppSettings Clone() => (AppSettings)MemberwiseClone();
}
