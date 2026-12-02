namespace MusicExplorer.Domain;

public sealed record TemplateVariable(string Token, string Description, string Example);

/// <summary>フォルダ名・ファイル名テンプレートで使える変数の一覧</summary>
public static class TemplateVariables
{
    public static readonly IReadOnlyList<TemplateVariable> All =
    [
        new("{albumartist}", "アルバムアーティスト（未設定時はアーティスト名。コンピレーション時は Various Artists）", "Miles_Davis"),
        new("{artist}",      "トラックアーティスト（マッピング適用後）",                                              "Miles_Davis"),
        new("{album}",       "アルバム名",                                                                            "Kind_of_Blue"),
        new("{title}",       "曲名",                                                                                  "So_What"),
        new("{year}",        "発売年（4桁）",                                                                         "1959"),
        new("{origyear}",    "オリジナル発売年（なければ発売年）",                                                    "1959"),
        new("{decade}",      "年代",                                                                                  "1950s"),
        new("{genre}",       "ジャンル（マッピング適用後）",                                                          "Jazz"),
        new("{composer}",    "作曲家（クラシック・アニソン・ゲーソン向け）",                                          "神前暁"),
        new("{arranger}",    "編曲家（アニソン・ゲーソン向け）",                                                      "神前暁"),
        new("{lyricist}",    "作詞家（アニソン・ゲーソン向け）",                                                      "畑亜貴"),
        new("{conductor}",   "指揮者（クラシック向け）",                                                              "Herbert_von_Karajan"),
        new("{label}",       "レーベル・発売元（マッピング適用後）",                                                  "Blue_Note"),
        new("{catalog}",     "カタログ番号（盤の識別用）",                                                            "UCCU-40001"),
        new("{series}",      "作品名・シリーズ（Grouping タグ。アニソン・ゲーソン横断整理用）",                       "ペルソナ5"),
        new("{grouping}",    "グループ / 作品名（{series} の別名）",                                                  "ペルソナ5"),
        new("{disc}",        "ディスク番号（1桁〜）",                                                                 "1"),
        new("{disc0}",       "ディスク番号（2桁ゼロ埋め）",                                                           "01"),
        new("{disc_folder}", "複数枚組のときだけ Disc 1 / Disc 2（1枚組なら自動省略）",                               "Disc 1"),
        new("{track}",       "トラック番号（2桁ゼロ埋め）",                                                           "01"),
        new("{format}",      "フォーマット（FLAC / DSF / WAV / ALAC / MP3 等）",                                      "FLAC"),
        new("{quality}",     "音質ティア（DSD / HiRes / Lossless / Lossy）",                                          "HiRes"),
        new("{samplerate}",  "サンプリングレート",                                                                    "192kHz"),
        new("{bitdepth}",    "ビット深度",                                                                            "24bit"),
        new("{spec}",        "音質スペック（24bit-192kHz / DSD64 / 320kbps 等）",                                     "24bit-192kHz"),
        new("{channels}",    "チャンネル数（2ch / 5.1ch 等）",                                                        "2ch"),
        new("{rating}",      "レーティング（★の数。なければ 0）",                                                    "5"),
        new("{initial}",     "アルバムアーティストの頭文字（A〜Z / # / 日本語等）",                                   "M"),
        new("{ext}",         "拡張子（小文字）",                                                                      "flac"),
        new("{name}",        "元のファイル名（拡張子なし）",                                                          "01_So_What"),
    ];

    public static readonly IReadOnlyList<string> FolderPresets =
    [
        "{albumartist}/{year} - {album}/{disc_folder}",
        "{albumartist}/{album}/{disc_folder}",
        "{quality}/{albumartist}/{year} - {album} [{spec}]/{disc_folder}",
        "{genre}/{albumartist}/{year} - {album}/{disc_folder}",
        "{initial}/{albumartist}/{year} - {album}/{disc_folder}",
        "{format}/{albumartist}/{year} - {album}/{disc_folder}",
        "{albumartist}/{year} - {album} [{format} {spec}]/{disc_folder}",
        "{composer}/{album}/{disc_folder}",
    ];

    public static readonly IReadOnlyList<string> FileNamePresets =
    [
        "",
        "{track} - {title}",
        "{disc}-{track} - {title}",
        "{track} - {artist} - {title}",
        "{track}_{name}",
    ];
}
