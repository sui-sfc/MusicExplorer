namespace MusicExplorer.Domain.Enums;

/// <summary>音質ティア（オーディオマニア向け分類）</summary>
public enum AudioQualityTier
{
    /// <summary>DSD (DSF / DFF: DSD64, DSD128, DSD256, DSD512)</summary>
    Dsd,
    /// <summary>ハイレゾ PCM ロスレス（24bit 以上 または 88.2kHz 以上）</summary>
    HiRes,
    /// <summary>CD 音質相当ロスレス（FLAC / WAV / ALAC / AIFF / WavPack / APE 等）</summary>
    Lossless,
    /// <summary>非可逆圧縮（MP3 / AAC / Ogg Vorbis / Opus / WMA 等）</summary>
    Lossy,
}

/// <summary>整理対象の音質絞り込み</summary>
public enum AudioQualityFilter
{
    All,
    LosslessAndAbove,
    HiResAndAbove,
    DsdOnly,
    LossyOnly,
}
