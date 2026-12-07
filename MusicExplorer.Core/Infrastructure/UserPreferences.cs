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

    /// <summary>歌詞自動ダウンロードで同期歌詞 (.lrc) を優先する</summary>
    public bool LyricsPreferSyncedLrc { get; set; } = true;
    /// <summary>ダウンロードした歌詞を音声ファイルにも埋め込む</summary>
    public bool LyricsEmbedInAudioFile { get; set; }

    // 確認・警告ダイアログの個別設定（設定タブから変更可能）
    /// <summary>プレイヤーへの通常転送・自動振り分け転送の前に確認ダイアログを表示する</summary>
    public bool ConfirmBeforePlayerTransfer { get; set; } = true;
    /// <summary>タグ更新済みファイルのプレイヤー同期（上書き置換）前に確認ダイアログを表示する</summary>
    public bool ConfirmBeforePlayerTagSync { get; set; } = true;
    /// <summary>プレイヤーからの取り込み・ストレージ間コピー前に確認ダイアログを表示する</summary>
    public bool ConfirmBeforePlayerPull { get; set; } = true;
    /// <summary>プレイヤー転送・同期・取り込みの完了時にダイアログで通知する</summary>
    public bool NotifyOnPlayerTransferComplete { get; set; } = true;
    /// <summary>タグの書き込み・一括編集・クリーニング・ジャケット埋め込み前に確認ダイアログを表示する</summary>
    public bool ConfirmBeforeTagWrite { get; set; } = true;
    /// <summary>歌詞の一括ダウンロード前に確認ダイアログを表示する</summary>
    public bool ConfirmBeforeLyricsDownload { get; set; } = true;
    /// <summary>ReplayGain 書き込み・無音修正などの健康診断アクション前に確認ダイアログを表示する</summary>
    public bool ConfirmBeforeHealthWrite { get; set; } = true;
    /// <summary>MOVE（元ファイル移動）・ごみ箱削除・履歴削除など元に戻しにくい操作の前に警告を表示する</summary>
    public bool ConfirmBeforeDestructiveOperation { get; set; } = true;
    /// <summary>未保存のタグ編集がある状態で別の曲へ切り替えたり終了する前に確認する</summary>
    public bool ConfirmOnUnsavedTagDiscard { get; set; } = true;
    /// <summary>整理や転送の実行中にアプリを閉じようとしたときに確認する</summary>
    public bool ConfirmOnExitWhileRunning { get; set; } = true;
    /// <summary>オーディオプレイヤーの接続検出時に画面上部の通知バナーを表示する</summary>
    public bool ShowPlayerConnectedBanner { get; set; } = true;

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
