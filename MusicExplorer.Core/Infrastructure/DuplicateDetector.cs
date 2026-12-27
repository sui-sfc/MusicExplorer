using MusicExplorer.Domain.Entities;

namespace MusicExplorer.Infrastructure;

/// <summary>楽曲（歌詞サイドカー付き・アルバム付属ファイル付き・タグ充実を優先して残す）の重複検出</summary>
public sealed class DuplicateDetector : DuplicateDetectorBase<TrackAsset>
{
    protected override int MediaPenalty(TrackAsset asset)
    {
        int p = 0;
        if (!asset.HasExternalLyrics) p += 2; // 歌詞サイドカー付きを優先
        if (!asset.HasExternalArtwork && !asset.HasCueSheet && !asset.HasRipLog) p += 1; // アルバム付属ありフォルダを優先
        if (!asset.HasAlbumTags) p += 1;
        return p;
    }
}
