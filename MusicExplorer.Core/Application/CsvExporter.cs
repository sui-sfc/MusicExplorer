using System.Globalization;
using System.Text;
using MusicExplorer.Domain;
using MusicExplorer.Domain.Entities;

namespace MusicExplorer.Application;

/// <summary>楽曲一覧を UTF-8 (BOM 付き) CSV で保存する</summary>
public static class CsvExporter
{
    public static void Export(string filePath, IEnumerable<TrackAsset> assets)
    {
        using var writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.WriteLine(string.Join(",",
            "状態", "ファイル名", "アルバムアーティスト", "アーティスト", "アルバム", "曲名",
            "ディスク", "トラック", "発売年", "ジャンル", "レーベル", "カタログ番号",
            "フォーマット", "音質ティア", "スペック", "サンプルレート", "ビット深度", "ビットレート",
            "チャンネル", "再生時間", "ReplayGain", "DR", "★",
            "ジャケット", "歌詞", "CUE/LOG", "サイズ(Bytes)", "元のパス", "出力先パス", "メッセージ"));

        foreach (var a in assets)
        {
            var m = a.Metadata;
            writer.WriteLine(string.Join(",",
                Esc(a.Status.ToString()),
                Esc(a.FileName),
                Esc(a.NormalizedAlbumArtist ?? m?.EffectiveAlbumArtist ?? ""),
                Esc(a.NormalizedArtist ?? m?.Artist ?? ""),
                Esc(m?.Album ?? ""),
                Esc(m?.Title ?? ""),
                Esc(m?.DiscNumber?.ToString(CultureInfo.InvariantCulture) ?? ""),
                Esc(m?.TrackNumber?.ToString(CultureInfo.InvariantCulture) ?? ""),
                Esc(m?.EffectiveYear?.ToString(CultureInfo.InvariantCulture) ?? ""),
                Esc(a.NormalizedGenre ?? m?.Genre ?? ""),
                Esc(a.NormalizedLabel ?? m?.Label ?? ""),
                Esc(m?.CatalogNumber ?? ""),
                Esc(a.FormatLabel),
                Esc(AudioFormats.QualityLabel(a.QualityTier)),
                Esc(a.SpecDisplay),
                Esc(m?.SampleRate?.ToString(CultureInfo.InvariantCulture) ?? ""),
                Esc(m?.BitDepth?.ToString(CultureInfo.InvariantCulture) ?? ""),
                Esc(m?.Bitrate?.ToString(CultureInfo.InvariantCulture) ?? ""),
                Esc(AudioFormats.FormatChannels(m?.Channels)),
                Esc(AudioFormats.FormatDuration(m?.DurationSeconds ?? 0)),
                Esc(m?.ReplayGainAlbumGain ?? m?.ReplayGainTrackGain ?? ""),
                Esc(m?.DynamicRange ?? ""),
                Esc((m?.Rating ?? 0).ToString(CultureInfo.InvariantCulture)),
                Esc(a.HasAnyArtwork ? (a.HasExternalArtwork ? "外部+埋込" : "埋込") : ""),
                Esc(a.HasAnyLyrics ? (a.HasExternalLyrics ? "外部" : "埋込") : ""),
                Esc((a.HasCueSheet ? "CUE " : "") + (a.HasRipLog ? "LOG" : "")),
                a.FileSize.ToString(CultureInfo.InvariantCulture),
                Esc(a.SourcePath),
                Esc(a.OutputPath ?? ""),
                Esc(a.ErrorMessage ?? "")));
        }
    }

    private static string Esc(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}
