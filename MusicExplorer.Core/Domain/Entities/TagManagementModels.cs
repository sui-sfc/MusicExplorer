namespace MusicExplorer.Domain.Entities;

/// <summary>タグ更新パッチ（null の項目は変更しない）</summary>
public sealed class TagPatch
{
    public string? Title         { get; init; }
    public string? Artist        { get; init; }
    public string? AlbumArtist   { get; init; }
    public string? Album         { get; init; }
    public int? Year             { get; init; }
    public string? Genre         { get; init; }
    public string? Composer      { get; init; }
    public string? Arranger      { get; init; }
    public string? Lyricist      { get; init; }
    public string? Conductor     { get; init; }
    public string? Label         { get; init; }
    public string? CatalogNumber { get; init; }
    public string? Grouping      { get; init; }
    public string? ReplayGainTrackGain { get; init; }
    public string? ReplayGainTrackPeak { get; init; }
    public string? ReplayGainAlbumGain { get; init; }
    public string? ReplayGainAlbumPeak { get; init; }
    public byte[]? CoverArtBytes { get; init; }
    public string? LyricsText    { get; init; }
    public bool LyricsIsSynced   { get; init; }

    public bool HasAnyTagField =>
        Title != null || Artist != null || AlbumArtist != null || Album != null || Year != null
        || Genre != null || Composer != null || Arranger != null || Lyricist != null
        || Conductor != null || Label != null || CatalogNumber != null || Grouping != null
        || ReplayGainTrackGain != null || ReplayGainAlbumGain != null
        || CoverArtBytes is { Length: > 0 } || LyricsText != null;
}

/// <summary>Undo 用に保存する書き込み前・後の主要タグスナップショット</summary>
public sealed class TagSnapshot
{
    public string? Title         { get; set; }
    public string? Artist        { get; set; }
    public string? AlbumArtist   { get; set; }
    public string? Album         { get; set; }
    public int? Year             { get; set; }
    public string? Genre         { get; set; }
    public string? Composer      { get; set; }
    public string? Arranger      { get; set; }
    public string? Lyricist      { get; set; }
    public string? Conductor     { get; set; }
    public string? Label         { get; set; }
    public string? CatalogNumber { get; set; }
    public string? Grouping      { get; set; }
    public string? ReplayGainTrackGain { get; set; }
    public string? ReplayGainTrackPeak { get; set; }
    public string? ReplayGainAlbumGain { get; set; }
    public string? ReplayGainAlbumPeak { get; set; }
}

/// <summary>1 回のバッチタグ変更の実行結果</summary>
public sealed record TagApplyResult(
    string BatchId,
    int UpdatedTracks,
    int SkippedTracks,
    int FailedTracks,
    IReadOnlyList<string> Messages);

/// <summary>タグ Undo の実行結果</summary>
public sealed record TagUndoResult(
    string? BatchId,
    int RestoredTracks,
    int FailedTracks,
    IReadOnlyList<string> Messages);

/// <summary>オンライン取得・テキスト解析のクレジットソース</summary>
public enum CreditLookupSource
{
    MusicBrainz,
    VocaDb,
    PastedText,
}

/// <summary>取得した 1 トラック分のクレジット情報</summary>
public sealed class OnlineTrackCredit
{
    public int DiscNumber       { get; init; } = 1;
    public int TrackNumber      { get; init; }
    public string? Title        { get; init; }
    public string? Artist       { get; init; }
    public string? Composer     { get; init; }
    public string? Arranger     { get; init; }
    public string? Lyricist     { get; init; }
    public string? Conductor    { get; init; }
    public double? DurationSeconds { get; init; }
}

/// <summary>MusicBrainz / VocaDB / テキスト貼り付けから得たリリース候補</summary>
public sealed class OnlineReleaseCandidate
{
    public CreditLookupSource Source { get; init; }
    public string ExternalId         { get; init; } = string.Empty;
    public string Title              { get; init; } = string.Empty;
    public string? AlbumArtist       { get; init; }
    public int? Year                 { get; init; }
    public string? Label             { get; init; }
    public string? CatalogNumber     { get; init; }
    public string? Country           { get; init; }
    public int TrackCount            { get; init; }
    public double MatchScore         { get; init; }
    public string? CoverArtUrl       { get; init; }
    public IReadOnlyList<OnlineTrackCredit> Tracks { get; init; } = [];

    public string DisplaySummary
    {
        get
        {
            var parts = new List<string> { $"[{Source}] {Title}" };
            if (!string.IsNullOrWhiteSpace(AlbumArtist)) parts.Add(AlbumArtist!);
            if (Year is > 0) parts.Add(Year.Value.ToString());
            if (!string.IsNullOrWhiteSpace(CatalogNumber)) parts.Add(CatalogNumber!);
            if (TrackCount > 0) parts.Add($"{TrackCount}曲");
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>表記揺れの統一対象フィールド</summary>
public enum TagFieldKind
{
    Artist,
    AlbumArtist,
    Composer,
    Arranger,
    Lyricist,
}

/// <summary>表記揺れの自動統一方針（アニソン・ゲーソン向けプリセット）</summary>
public enum SpellingUnifyStrategy
{
    /// <summary>ライブラリ内で最も多く使われている表記に統一</summary>
    MostFrequent,
    /// <summary>日本語姓名のスペースを除去して統一（例: 神前 暁 → 神前暁）</summary>
    RemoveJapaneseSpaces,
    /// <summary>キャラ名 (CV.声優名) を声優名へ統一（例: 雪ノ下雪乃 (CV.早見沙織) → 早見沙織）</summary>
    PreferVoiceActor,
    /// <summary>キャラ名 (CV.声優名) をキャラ名へ統一（例: 雪ノ下雪乃 (CV.早見沙織) → 雪ノ下雪乃）</summary>
    PreferCharacterName,
    /// <summary>「キャラ名 (CV.声優名)」の統一書式に整形</summary>
    StandardizeCvFormat,
}

/// <summary>表記揺れグループ内の 1 つの表記バリエーション</summary>
public sealed record SpellingVariantItem(
    string RawValue,
    int TrackCount,
    IReadOnlyList<string> FilePaths);

/// <summary>同一人物・同一キャラと判定された表記揺れグループ</summary>
public sealed class SpellingVariantGroup
{
    public TagFieldKind Field                 { get; init; }
    public string GroupKey                    { get; init; } = string.Empty;
    public string Reason                      { get; init; } = string.Empty; // 例: "スペース有無" / "キャラ名・CV表記"
    public string SuggestedTarget             { get; init; } = string.Empty;
    public IReadOnlyList<SpellingVariantItem> Variants { get; init; } = [];
    public int TotalTrackCount => Variants.Sum(v => v.TrackCount);
}

/// <summary>AlbumArtist の問題種別</summary>
public enum AlbumArtistIssueKind
{
    /// <summary>同一アルバム内で AlbumArtist が複数に分かれている（分裂表示の原因）</summary>
    SplitAcrossTracks,
    /// <summary>Various Artists / VA / オムニバス等になっている</summary>
    VariousArtists,
    /// <summary>AlbumArtist が未設定</summary>
    Missing,
    /// <summary>問題なし（一貫している）</summary>
    Ok,
}

/// <summary>アルバム単位の AlbumArtist 診断結果と修正候補</summary>
public sealed class AlbumArtistIssue
{
    public string AlbumDirectory              { get; init; } = string.Empty;
    public string AlbumName                   { get; init; } = string.Empty;
    public int TrackCount                     { get; init; }
    public AlbumArtistIssueKind IssueKind     { get; init; }
    public string CurrentSummary              { get; init; } = string.Empty;
    public string SuggestedAlbumArtist        { get; init; } = string.Empty;
    public IReadOnlyList<string> Candidates   { get; init; } = [];
    public IReadOnlyList<string> TrackPaths   { get; init; } = [];
}

/// <summary>歌詞ダウンロードの 1 曲の結果</summary>
public sealed record LyricsDownloadItemResult(
    string AudioPath,
    string DisplayTitle,
    bool Success,
    bool Skipped,
    bool IsSynced,
    string? SavedPath,
    string Message);

/// <summary>歌詞ダウンロードのバッチ結果</summary>
public sealed record LyricsDownloadBatchResult(
    string RunId,
    int DownloadedSynced,
    int DownloadedPlain,
    int Skipped,
    int NotFound,
    int Failed,
    IReadOnlyList<LyricsDownloadItemResult> Items);
