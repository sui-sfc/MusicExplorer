using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.ValueObjects;

namespace MusicExplorer.Domain.Entities;

/// <summary>管理対象の楽曲ファイルを表すエンティティ</summary>
public sealed class TrackAsset : IDuplicateCandidate
{
    public long? Id { get; set; }

    /// <summary>元のファイルパス（絶対パス）</summary>
    public string SourcePath { get; set; } = string.Empty;

    public long FileSize { get; set; }
    public DateTime FileCreatedAt { get; set; }
    public DateTime FileModifiedAt { get; set; }

    /// <summary>先頭64KBのSHA-256（高速重複チェック用）</summary>
    public string? PartialHash { get; set; }

    /// <summary>ファイル全体のSHA-256</summary>
    public string? FullHash { get; set; }

    public AudioMetadata? Metadata { get; set; }

    /// <summary>メタデータ読み取りを試みたか</summary>
    public bool MetadataExtracted { get; set; }

    public string? NormalizedArtist      { get; set; }
    public string? NormalizedAlbumArtist { get; set; }
    public string? NormalizedGenre       { get; set; }
    public string? NormalizedLabel       { get; set; }

    /// <summary>計算された（または実際の）出力先パス</summary>
    public string? OutputPath { get; set; }

    public AssetStatus Status { get; set; } = AssetStatus.Scanned;
    public string? ErrorMessage { get; set; }
    public DateTime? ProcessedAt { get; set; }

    /// <summary>重複グループID（同一内容のファイルを識別）</summary>
    public string? DuplicateGroupId { get; set; }

    /// <summary>重複グループの中で残すファイルか</summary>
    public bool IsKeptInDuplicateGroup { get; set; } = true;

    /// <summary>このトラックに紐づく歌詞などのトラック単位サイドカー（.lrc / 同名 .txt 等）</summary>
    public List<CompanionFile> TrackSidecars { get; set; } = [];

    /// <summary>元のアルバムフォルダに同梱されていたアルバム付属ファイル（cover.jpg / .cue / .log / .pdf 等）</summary>
    public List<CompanionFile> AlbumCompanions { get; set; } = [];

    public string Extension => Path.GetExtension(SourcePath).ToLowerInvariant();
    public string FileName => Path.GetFileName(SourcePath);

    public AudioQualityTier QualityTier =>
        Metadata?.QualityTier(Extension) ?? AudioFormats.ClassifyQuality(Extension, null, null, null);

    public string FormatLabel =>
        Metadata?.FormatOrDefault(Extension) ?? AudioFormats.DefaultFormatLabel(Extension);

    public string SpecDisplay =>
        AudioFormats.FormatSpec(QualityTier, Metadata?.BitDepth, Metadata?.SampleRate, Metadata?.Bitrate);

    public bool HasCoreTags => Metadata?.HasCoreTags == true;
    public bool HasAlbumTags => Metadata?.HasAlbumTags == true;

    public bool HasExternalLyrics => TrackSidecars.Any(c => c.Kind == CompanionKind.Lyrics);
    public bool HasAnyLyrics => HasExternalLyrics || Metadata?.HasEmbeddedLyrics == true;
    public bool HasExternalArtwork => AlbumCompanions.Any(c => c.Kind == CompanionKind.Artwork);
    public bool HasAnyArtwork => HasExternalArtwork || Metadata?.HasEmbeddedArt == true;
    public bool HasCueSheet => AlbumCompanions.Any(c => c.Kind == CompanionKind.CueSheet) || Metadata?.HasEmbeddedCueSheet == true;
    public bool HasRipLog => AlbumCompanions.Any(c => c.Kind == CompanionKind.RipLog);

    public int EffectiveYear => Metadata?.EffectiveYear ?? FallbackFileDate.Year;

    public DateTime FallbackFileDate
    {
        get
        {
            if (FileModifiedAt == default) return FileCreatedAt;
            if (FileCreatedAt == default) return FileModifiedAt;
            return FileCreatedAt < FileModifiedAt ? FileCreatedAt : FileModifiedAt;
        }
    }
}
