using System.Windows.Media;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

/// <summary>プレイヤー上のアルバムと PC ライブラリとの差分の種類（ハイライトの色分けに使う）</summary>
public enum PlayerAlbumDiff
{
    /// <summary>差分なし（PC と同じ）</summary>
    None,
    /// <summary>PC 側でタグ・歌詞などを更新した曲がある（プレイヤーへ同期が必要）</summary>
    NeedsUpdate,
    /// <summary>PC にはあるがプレイヤーへまだ送っていない曲がある</summary>
    MissingTracks,
    /// <summary>プレイヤーにだけある（PC のライブラリにない）</summary>
    DeviceOnly,
}

/// <summary>
/// 「プレイヤー」タブのアルバム表示の 1 枚（プレイヤーに入っている曲をライブラリと同じアルバム単位で表示）。
/// 日常の流れは PC → プレイヤーなので、PC 側が新しい・PC にあってプレイヤーにない、を主な差分として強調する。
/// </summary>
public sealed class PlayerAlbumItemViewModel : ViewModelBase
{
    private const int DecodeWidth = 200;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;
    private bool _isSelected;

    public PlayerAlbumItemViewModel(string key, IReadOnlyList<PlayerComparisonRowViewModel> tracks)
    {
        Key = key;
        Tracks = tracks;
        var first = tracks[0];
        Title = string.IsNullOrWhiteSpace(first.Album) || first.Album == "-" ? "（アルバム名なし）" : first.Album;
        Artist = string.IsNullOrWhiteSpace(first.Artist) ? "-" : first.Artist;

        OnDeviceCount  = tracks.Count(t => t.SyncStatus != DeviceSyncStatus.NotTransferred);
        NeedsUpdateCount = tracks.Count(t => t.SyncStatus == DeviceSyncStatus.NeedsUpdate);
        MissingCount   = tracks.Count(t => t.SyncStatus == DeviceSyncStatus.NotTransferred);
        DeviceOnlyCount = tracks.Count(t => t.SyncStatus == DeviceSyncStatus.DeviceOnly);
        DuplicatedCount = tracks.Count(t => t.SyncStatus == DeviceSyncStatus.DuplicatedAcrossStorages);

        Diff = NeedsUpdateCount > 0 ? PlayerAlbumDiff.NeedsUpdate
            : MissingCount > 0 ? PlayerAlbumDiff.MissingTracks
            : DeviceOnlyCount > 0 && DeviceOnlyCount == OnDeviceCount ? PlayerAlbumDiff.DeviceOnly
            : PlayerAlbumDiff.None;

        StorageText = string.Join(" / ", tracks
            .SelectMany(t => t.Item.Presence.StorageLabels.Count > 0
                ? t.Item.Presence.StorageLabels
                : t.Item.DeviceOnlyFile != null ? [t.Item.DeviceOnlyFile.StorageLabel] : [])
            .Distinct(StringComparer.OrdinalIgnoreCase));

        // アルバムの曲が一番多く入っているストレージ（足りない曲はそこへ送ってアルバムをそろえる）
        HomeStorageId = tracks
            .SelectMany(t => t.Item.Presence.Matches.Select(m => m.StorageId)
                .Concat(t.Item.DeviceOnlyFile != null ? [t.Item.DeviceOnlyFile.StorageId] : []))
            .GroupBy(id => id, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault();

        _coverSource = tracks.Select(t => t.Item.LibraryTrack).FirstOrDefault(t => t is { Exists: true });
        _deviceAudioPath = tracks.Select(t => t.Item.DeviceOnlyFile?.FullPath).FirstOrDefault(p => !string.IsNullOrEmpty(p));
    }

    private readonly LibraryTrack? _coverSource;
    private readonly string? _deviceAudioPath;

    public string Key { get; }
    public IReadOnlyList<PlayerComparisonRowViewModel> Tracks { get; }
    public string Title { get; }
    public string Artist { get; }
    public int OnDeviceCount { get; }
    public int NeedsUpdateCount { get; }
    public int MissingCount { get; }
    public int DeviceOnlyCount { get; }
    public int DuplicatedCount { get; }
    public PlayerAlbumDiff Diff { get; }
    public bool HasDiff => Diff != PlayerAlbumDiff.None;
    public string StorageText { get; }
    public string? HomeStorageId { get; }

    /// <summary>カードの 2 行目（アーティスト · 曲数）</summary>
    public string Caption => MissingCount > 0
        ? $"{Artist} · {OnDeviceCount}/{OnDeviceCount + MissingCount} 曲"
        : $"{Artist} · {OnDeviceCount} 曲";

    /// <summary>差分があるときだけ出すバッジの文言</summary>
    public string DiffBadgeText => Diff switch
    {
        PlayerAlbumDiff.NeedsUpdate   => $"PC で更新 {NeedsUpdateCount} 曲",
        PlayerAlbumDiff.MissingTracks => $"未転送 {MissingCount} 曲",
        PlayerAlbumDiff.DeviceOnly    => "PC にない",
        _ => "",
    };

    /// <summary>差分の説明（ツールチップ・右側の見出し用）</summary>
    public string DiffDetailText
    {
        get
        {
            var parts = new List<string>();
            if (NeedsUpdateCount > 0) parts.Add($"PC 側でタグや歌詞を更新した曲が {NeedsUpdateCount} 曲あります（「タグ更新を同期」でプレイヤーへ反映できます）");
            if (MissingCount > 0) parts.Add($"PC にあってプレイヤーにない曲が {MissingCount} 曲あります");
            if (DeviceOnlyCount > 0) parts.Add($"プレイヤーにだけある曲が {DeviceOnlyCount} 曲あります（PC のライブラリにありません）");
            if (DuplicatedCount > 0) parts.Add($"{DuplicatedCount} 曲は複数のストレージに入っています");
            return parts.Count == 0 ? "PC のライブラリと同じです" : string.Join("\n", parts);
        }
    }

    public string Tooltip => $"{Title}\n{Artist}\n入っている場所: {(StorageText.Length > 0 ? StorageText : "-")}\n{DiffDetailText}";

    public bool IsSelected
    {
        get => _isSelected;
        set => SetField(ref _isSelected, value);
    }

    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested)
            {
                _thumbnailRequested = true;
                _ = LoadThumbnailAsync();
            }
            return _thumbnail;
        }
        private set => SetField(ref _thumbnail, value);
    }

    private async Task LoadThumbnailAsync()
    {
        ImageSource? img = null;
        if (_coverSource != null)
            img = await ArtworkLoader.LoadAsync(_coverSource.CurrentPath, _coverSource.CoverImagePath, DecodeWidth);
        // PC にない曲は、USB・フォルダ接続ならプレイヤー上のファイルから読む（MTP は読み込みに時間がかかるため読まない）
        else if (_deviceAudioPath != null && Path.IsPathFullyQualified(_deviceAudioPath) && File.Exists(_deviceAudioPath))
            img = await ArtworkLoader.LoadAsync(_deviceAudioPath, null, DecodeWidth);
        if (img != null) Thumbnail = img;
    }

    /// <summary>アルバムのまとめ方（PC のアルバムアーティスト + アルバム名。PC にない曲はフォルダ名から推定）</summary>
    public static string KeyOf(PlayerComparisonRowViewModel row) =>
        (row.Artist ?? "").Trim().ToLowerInvariant() + "\u001f" + (row.Album ?? "").Trim().ToLowerInvariant();

    /// <summary>
    /// 比較結果の行からアルバム一覧を作る。プレイヤーに 1 曲でも入っているアルバムだけを対象にし、
    /// 同じアルバムの未転送曲は「足りない曲」として数える。差分のあるアルバムを先に並べる。
    /// </summary>
    public static List<PlayerAlbumItemViewModel> Build(IEnumerable<PlayerComparisonRowViewModel> rows)
    {
        var groups = new Dictionary<string, List<PlayerComparisonRowViewModel>>(StringComparer.Ordinal);
        foreach (var r in rows)
        {
            var key = KeyOf(r);
            if (!groups.TryGetValue(key, out var list)) groups[key] = list = [];
            list.Add(r);
        }

        return groups
            .Where(g => g.Value.Any(r => r.SyncStatus != DeviceSyncStatus.NotTransferred))
            .Select(g => new PlayerAlbumItemViewModel(g.Key,
                g.Value.OrderBy(r => r.Item.LibraryTrack?.Asset.Metadata?.DiscNumber ?? 0)
                       .ThenBy(r => r.Item.LibraryTrack?.Asset.Metadata?.TrackNumber ?? 0)
                       .ThenBy(r => r.Item.FileName, StringComparer.OrdinalIgnoreCase)
                       .ToList()))
            .OrderBy(a => a.Diff switch
            {
                PlayerAlbumDiff.NeedsUpdate => 0,
                PlayerAlbumDiff.MissingTracks => 1,
                PlayerAlbumDiff.DeviceOnly => 2,
                _ => 3,
            })
            .ThenBy(a => a.Artist, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(a => a.Title, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
