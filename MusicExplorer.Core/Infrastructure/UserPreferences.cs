using System.Diagnostics;
using Newtonsoft.Json;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Infrastructure;

/// <summary>再起動をまたいで保持する設定（preferences.json）</summary>
public sealed class UserPreferences
{
    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "preferences.json");

    public string InputDirectory   { get; set; } = string.Empty;
    public string OutputDirectory  { get; set; } = string.Empty;
    public string TrashDirectory   { get; set; } = string.Empty;
    public string FolderTemplate   { get; set; } = "{albumartist}/{year} - {album}/{disc_folder}";
    public string FileNameTemplate { get; set; } = string.Empty;
    public OperationMode Mode      { get; set; } = OperationMode.DryRun;
    public int MaxParallelism      { get; set; } = Math.Clamp(Environment.ProcessorCount / 2, 2, 8);

    public int? FilterStartYear           { get; set; }
    public int? FilterEndYear             { get; set; }
    public AudioQualityFilter QualityFilter { get; set; } = AudioQualityFilter.All;
    public int MinRating                  { get; set; }

    public bool IncludeLyricsSidecars     { get; set; } = true;
    public bool ExportEmbeddedLyrics      { get; set; }
    public bool IncludeAlbumCompanions    { get; set; } = true;
    public bool IncludeAllFolderImages    { get; set; }
    public bool ExportEmbeddedCoverArt    { get; set; } = true;
    public bool StandardizeCoverFileName  { get; set; }
    public string CoverArtBaseName        { get; set; } = "cover";

    public bool VerifyCopies              { get; set; } = true;
    public bool DetectDuplicates          { get; set; } = true;
    public bool UseMetadataCache          { get; set; } = true;
    public bool CleanEmptySourceFolders   { get; set; }
    public bool AllowInPlaceMove          { get; set; }
    public bool FastDirectMove            { get; set; }
    public bool UseNoMetadataFolder       { get; set; }
    public string NoMetadataFolderName    { get; set; } = "_Untagged";
    public bool VerboseLog                { get; set; }

    public double WindowLeft   { get; set; } = double.NaN;
    public double WindowTop    { get; set; } = double.NaN;
    public double WindowWidth  { get; set; } = 1220;
    public double WindowHeight { get; set; } = 920;
    public bool WindowMaximized { get; set; }
    public int SelectedTab     { get; set; }
    public double LibraryPreviewWidth { get; set; } = 360;
    /// <summary>ライブラリをアルバムごとに表示する（数千曲でも見やすいように既定でオン）</summary>
    public bool LibraryAlbumView { get; set; } = true;

    /// <summary>ダークテーマを使用する</summary>
    public bool DarkTheme { get; set; }

    /// <summary>手動登録したオーディオプレイヤーのストレージ（内蔵・microSD 等）</summary>
    public List<Domain.Entities.RegisteredDeviceStorage> CustomDeviceStorages { get; set; } = [];
    /// <summary>プレイヤーから PC へ取り込むときの既定保存先フォルダ</summary>
    public string PlayerPullDirectory { get; set; } = string.Empty;
    public bool PlayerCopyCompanions { get; set; } = true;
    public bool PlayerExcludeOffVocal { get; set; }
    public bool PlayerExcludeTvSize { get; set; }
    public bool PlayerOptimizeArtwork { get; set; } = true;
    public int PlayerMaxArtworkSizePx { get; set; } = 800;

    public static UserPreferences Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (File.Exists(path))
                return JsonConvert.DeserializeObject<UserPreferences>(File.ReadAllText(path)) ?? new UserPreferences();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"preferences.json を読み込めません: {ex.Message}");
            try { File.Copy(path, path + ".bak", overwrite: true); } catch { }
        }
        return new UserPreferences();
    }

    public bool Save(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(this, Formatting.Indented));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"preferences.json を保存できません: {ex.Message}");
            return false;
        }
    }
}
