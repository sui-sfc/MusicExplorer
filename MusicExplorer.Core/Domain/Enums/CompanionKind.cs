namespace MusicExplorer.Domain.Enums;

/// <summary>楽曲と一緒に扱う付属ファイル（サイドカー・アルバム付属）の種別</summary>
public enum CompanionKind
{
    /// <summary>歌詞ファイル（.lrc / 同名 .txt / .srt / .vtt / .krc）</summary>
    Lyrics,
    /// <summary>アルバムジャケット・スキャン画像（cover.jpg / folder.jpg / front.png / back.jpg / booklet 等）</summary>
    Artwork,
    /// <summary>CUE シート（.cue）</summary>
    CueSheet,
    /// <summary>リッピングログ・チェックサム（.log / .accurip / .md5 / .sfv / .ffp）</summary>
    RipLog,
    /// <summary>ブックレット・ライナーノーツ（.pdf / .nfo / info.txt / credits.txt 等）</summary>
    Booklet,
    /// <summary>プレイリスト（.m3u / .m3u8）</summary>
    Playlist,
}
