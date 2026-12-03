using System.Collections.ObjectModel;
using System.Windows.Media;
using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.Converters;
using MusicExplorer.Presentation.Services;

namespace MusicExplorer.Presentation.ViewModels;

/// <summary>重複グループ内の 1 ファイル</summary>
public sealed class DuplicateFileViewModel : ViewModelBase
{
    public DuplicateGroupViewModel Group { get; }
    public TrackAsset Asset { get; }

    private bool _isKept;
    private bool _isRemoved;
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;

    public DuplicateFileViewModel(DuplicateGroupViewModel group, TrackAsset asset)
    {
        Group = group;
        Asset = asset;
        _isKept = asset.IsKeptInDuplicateGroup;
    }

    public string Path => Asset.SourcePath;
    public string FileName => Asset.FileName;
    public string Folder => System.IO.Path.GetDirectoryName(Asset.SourcePath) ?? string.Empty;

    public string Details
    {
        get
        {
            var parts = new List<string> { $"{Asset.FormatLabel} {Asset.SpecDisplay}", FileSizeConverter.Format(Asset.FileSize) };
            if (Asset.HasExternalLyrics) parts.Add("歌詞あり");
            if (Asset.HasExternalArtwork) parts.Add("ジャケあり");
            if (Asset.HasCueSheet) parts.Add("CUE");
            return string.Join("  /  ", parts);
        }
    }

    public bool IsKept
    {
        get => _isKept;
        set
        {
            if (SetField(ref _isKept, value))
                OnPropertiesChanged(nameof(Badge), nameof(CanSetKept), nameof(CanRecycle));
        }
    }

    public bool IsRemoved
    {
        get => _isRemoved;
        set
        {
            if (SetField(ref _isRemoved, value))
                OnPropertiesChanged(nameof(Badge), nameof(CanSetKept), nameof(CanRecycle));
        }
    }

    public string Badge => IsRemoved ? "ごみ箱へ移動済み" : IsKept ? "残す" : "余分（重複）";
    /// <summary>
    /// 「これを残す」はグループのファイルがまだ元の場所にあるとき（コピー・移動・退避の前）だけ使える。
    /// 移動や退避の後に切り替えると、整理済みの曲の方をごみ箱へ送れてしまうため。
    /// </summary>
    public bool CanSetKept => !IsKept && !IsRemoved && Group.CanChangeKept && Group.Files.All(f => !f.IsRemoved);
    public bool CanRecycle => !IsKept && !IsRemoved;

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
        var extCover = Asset.AlbumCompanions.FirstOrDefault(c => c.Kind == CompanionKind.Artwork)?.FullPath;
        var img = await ArtworkLoader.LoadAsync(Asset.SourcePath, extCover, decodeWidth: 240);
        if (img != null) Thumbnail = img;
    }
}

/// <summary>重複グループ（同じ中身のファイル群）</summary>
public sealed class DuplicateGroupViewModel : ViewModelBase
{
    public string GroupId { get; }
    public bool CanChangeKept { get; }
    public ObservableCollection<DuplicateFileViewModel> Files { get; }

    public DuplicateGroupViewModel(DuplicateGroup group, bool allowChangeKept = true)
    {
        GroupId = group.GroupId;
        CanChangeKept = allowChangeKept && group.Files.All(f =>
            f.Status != AssetStatus.Processed
            && !(f.Status == AssetStatus.Duplicate && !string.IsNullOrEmpty(f.OutputPath) && !Infrastructure.PathUtil.PathEquals(f.SourcePath, f.OutputPath)));
        Files = new ObservableCollection<DuplicateFileViewModel>(
            group.Files.Select(f => new DuplicateFileViewModel(this, f)));
    }

    public string Summary
    {
        get
        {
            int active = Files.Count(f => !f.IsRemoved);
            long size = Files.Count > 0 ? Files[0].Asset.FileSize : 0;
            long wasted = size * Math.Max(0, active - 1);
            var title = Files.FirstOrDefault()?.Asset.Metadata?.Title ?? Files.FirstOrDefault()?.FileName ?? "";
            return $"{title}  —  {active} ファイル（各 {FileSizeConverter.Format(size)} / 無駄 {FileSizeConverter.Format(wasted)}）";
        }
    }

    public void SetKept(DuplicateFileViewModel target)
    {
        if (!target.CanSetKept) return;
        foreach (var f in Files)
        {
            f.IsKept = ReferenceEquals(f, target);
            f.Asset.IsKeptInDuplicateGroup = f.IsKept;
            if (f.IsKept && f.Asset.Status == AssetStatus.Duplicate)
                f.Asset.Status = f.Asset.HasAlbumTags ? AssetStatus.MetadataOk
                    : f.Asset.HasCoreTags ? AssetStatus.PartialMetadata
                    : AssetStatus.NoMetadata;
            else if (!f.IsKept && !f.IsRemoved)
                f.Asset.Status = AssetStatus.Duplicate;
        }
        OnPropertyChanged(nameof(Summary));
    }

    public void NotifyChanged() => OnPropertyChanged(nameof(Summary));
}
