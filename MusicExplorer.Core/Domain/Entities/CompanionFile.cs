using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Domain.Entities;

/// <summary>
/// 楽曲またはアルバムフォルダに紐づく付属ファイル（歌詞 .lrc / ジャケット cover.jpg / .cue / .log / .pdf 等）
/// </summary>
public sealed record CompanionFile(
    string FullPath,
    CompanionKind Kind,
    bool IsTrackLevel,
    long FileSize = 0)
{
    public string FileName => Path.GetFileName(FullPath);
    public string Extension => Path.GetExtension(FullPath).ToLowerInvariant();
}
