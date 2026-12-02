using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Domain.ValueObjects;

/// <summary>楽曲ファイルから読み取ったタグ情報・オーディオ技術仕様</summary>
public sealed class AudioMetadata
{
    // ---- タグ情報 ----
    public string? Title        { get; init; }
    public string? Artist       { get; init; }
    public string? AlbumArtist  { get; init; }
    public string? Album        { get; init; }
    public int? TrackNumber     { get; init; }
    public int? TrackTotal      { get; init; }
    public int? DiscNumber      { get; init; }
    public int? DiscTotal       { get; init; }
    public int? Year            { get; init; }
    public int? OriginalYear    { get; init; }
    public string? Genre        { get; init; }
    public string? Composer     { get; init; }
    public string? Arranger     { get; init; }
    public string? Lyricist     { get; init; }
    public string? Conductor    { get; init; }
    public string? Label        { get; init; }
    public string? CatalogNumber { get; init; }
    public string? Grouping     { get; init; }
    public string? Isrc         { get; init; }
    public string? Comment      { get; init; }
    public int? Rating          { get; init; } // 0〜5
    public int? Bpm             { get; init; }
    public bool IsCompilation   { get; init; }

    // ---- オーディオ技術仕様 ----
    public string? FormatLabel  { get; init; } // FLAC / DSF / WAV / ALAC / MP3 / AAC 等
    public string? CodecName    { get; init; }
    public int? SampleRate      { get; init; } // Hz (例: 44100, 96000, 192000, 2822400)
    public int? BitDepth        { get; init; } // bit (例: 1, 16, 24, 32)
    public int? Bitrate         { get; init; } // kbps
    public int? Channels        { get; init; } // 1, 2, 6 等
    public double DurationSeconds { get; init; }
    public bool? IsLossless     { get; init; }
    public bool IsVbr           { get; init; }

    // ---- オーディオマニア向け拡張タグ ----
    public string? ReplayGainTrackGain { get; init; } // 例: "-6.42 dB"
    public string? ReplayGainAlbumGain { get; init; }
    public string? DynamicRange        { get; init; } // 例: "DR12" または "12"
    public bool HasEmbeddedArt         { get; init; }
    public int EmbeddedArtCount        { get; init; }
    public string? EmbeddedArtMime     { get; init; }
    public bool HasEmbeddedLyrics      { get; init; }
    public bool HasSyncedLyrics        { get; init; }
    public bool HasEmbeddedCueSheet    { get; init; }

    /// <summary>アルバム整理に使うアーティスト名（AlbumArtist → コンピレーションなら Various Artists → Artist）</summary>
    public string? EffectiveAlbumArtist =>
        !string.IsNullOrWhiteSpace(AlbumArtist) ? AlbumArtist
        : IsCompilation ? "Various Artists"
        : !string.IsNullOrWhiteSpace(Artist) ? Artist
        : null;

    /// <summary>年（Year がなければ OriginalYear）</summary>
    public int? EffectiveYear => Year is > 0 ? Year : (OriginalYear is > 0 ? OriginalYear : null);

    /// <summary>最小限のタグ（アーティストまたはアルバムまたは曲名）が存在するか</summary>
    public bool HasCoreTags =>
        !string.IsNullOrWhiteSpace(Artist)
        || !string.IsNullOrWhiteSpace(AlbumArtist)
        || !string.IsNullOrWhiteSpace(Album)
        || !string.IsNullOrWhiteSpace(Title);

    /// <summary>アルバムフォルダ分けに必要なタグ（アーティスト系とアルバム名）が揃っているか</summary>
    public bool HasAlbumTags =>
        !string.IsNullOrWhiteSpace(EffectiveAlbumArtist)
        && !string.IsNullOrWhiteSpace(Album);

    /// <summary>複数枚組アルバムか</summary>
    public bool IsMultiDisc => (DiscTotal ?? 0) > 1 || (DiscNumber ?? 0) > 1;

    public bool IsEmpty => !HasCoreTags && SampleRate == null && Bitrate == null && DurationSeconds <= 0;

    public AudioQualityTier QualityTier(string extension) =>
        AudioFormats.ClassifyQuality(extension, IsLossless, SampleRate, BitDepth, CodecName);

    public string FormatOrDefault(string extension) =>
        !string.IsNullOrWhiteSpace(FormatLabel) ? FormatLabel! : AudioFormats.DefaultFormatLabel(extension);
}
