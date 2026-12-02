using System.Globalization;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Domain;

/// <summary>対応するオーディオ形式と付属ファイル（歌詞・ジャケット・CUE・ログ等）の定義</summary>
public static class AudioFormats
{
    /// <summary>拡張子 → 既定フォーマット名（.m4a はコーデック判定で ALAC / AAC に分ける）</summary>
    private static readonly Dictionary<string, string> FormatMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // DSD (Hi-Res 1-bit)
        [".dsf"]  = "DSF",
        [".dff"]  = "DFF",

        // Lossless PCM
        [".flac"] = "FLAC",
        [".wav"]  = "WAV",
        [".aif"]  = "AIFF",
        [".aiff"] = "AIFF",
        [".wv"]   = "WavPack",
        [".ape"]  = "APE",
        [".tak"]  = "TAK",
        [".tta"]  = "TTA",
        [".alac"] = "ALAC",

        // Container (ALAC or AAC — メタデータから判別)
        [".m4a"]  = "M4A",

        // Lossy
        [".mp3"]  = "MP3",
        [".aac"]  = "AAC",
        [".ogg"]  = "OGG",
        [".oga"]  = "OGG",
        [".opus"] = "Opus",
        [".wma"]  = "WMA",
    };

    private static readonly HashSet<string> DsdExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".dsf", ".dff",
    };

    private static readonly HashSet<string> AlwaysLosslessExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".flac", ".wav", ".aif", ".aiff", ".wv", ".ape", ".tak", ".tta", ".alac",
    };

    private static readonly HashSet<string> AlwaysLossyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".aac", ".ogg", ".oga", ".opus", ".wma",
    };

    /// <summary>トラック単位の歌詞サイドカー拡張子</summary>
    private static readonly HashSet<string> LyricsExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".lrc", ".txt", ".srt", ".vtt", ".krc",
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".tif", ".tiff",
    };

    private static readonly HashSet<string> RipLogExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".log", ".accurip", ".md5", ".sfv", ".ffp",
    };

    private static readonly HashSet<string> PlaylistExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".m3u", ".m3u8",
    };

    private static readonly string[] FrontCoverStems =
    [
        "cover", "folder", "front", "album", "albumart", "albumartsmall", "artwork", "thumb",
    ];

    private static readonly string[] AlbumArtworkPrefixes =
    [
        "cover", "folder", "front", "back", "rear", "booklet", "disc", "disk", "cd",
        "inlay", "inside", "obi", "tray", "jacket", "sleeve", "artwork", "albumart", "scan", "insert",
    ];

    private static readonly HashSet<string> BookletTextNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "info.txt", "readme.txt", "credits.txt", "tracklist.txt", "liner.txt", "linernotes.txt", "notes.txt", "album.txt",
    };

    public static bool IsSupportedAudioExtension(ReadOnlySpan<char> ext)
    {
        if (ext.Length < 3 || ext.Length > 5 || ext[0] != '.') return false;
        // 頻出拡張子の高速パス
        if (ext.Equals(".flac", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".mp3", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".m4a", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".wav", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".dsf", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".dff", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".aiff", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".aif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".opus", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ogg", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".wv", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".ape", StringComparison.OrdinalIgnoreCase))
            return true;

        return FormatMap.ContainsKey(ext.ToString());
    }

    public static bool IsSupportedAudio(string path) =>
        FormatMap.ContainsKey(Path.GetExtension(path));

    public static bool IsDsdExtension(string pathOrExt)
    {
        var ext = pathOrExt.StartsWith('.') ? pathOrExt : Path.GetExtension(pathOrExt);
        return DsdExtensions.Contains(ext);
    }

    public static bool IsAlwaysLosslessExtension(string pathOrExt)
    {
        var ext = pathOrExt.StartsWith('.') ? pathOrExt : Path.GetExtension(pathOrExt);
        return AlwaysLosslessExtensions.Contains(ext);
    }

    public static bool IsAlwaysLossyExtension(string pathOrExt)
    {
        var ext = pathOrExt.StartsWith('.') ? pathOrExt : Path.GetExtension(pathOrExt);
        return AlwaysLossyExtensions.Contains(ext);
    }

    public static string DefaultFormatLabel(string pathOrExt)
    {
        var ext = pathOrExt.StartsWith('.') ? pathOrExt : Path.GetExtension(pathOrExt);
        return FormatMap.TryGetValue(ext, out var label) ? label : ext.TrimStart('.').ToUpperInvariant();
    }

    public static bool IsLyricsExtension(ReadOnlySpan<char> ext) =>
        ext.Length is >= 4 and <= 4 && LyricsExtensions.Contains(ext.ToString());

    public static bool IsImageExtension(ReadOnlySpan<char> ext) =>
        ext.Length is >= 4 and <= 5 && ImageExtensions.Contains(ext.ToString());

    public static bool IsImageFile(string path) => ImageExtensions.Contains(Path.GetExtension(path));

    /// <summary>フロントジャケット画像らしいファイル名か（cover.jpg / folder.jpg / front.png 等）</summary>
    public static bool IsFrontCoverFileName(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        if (!ImageExtensions.Contains(ext)) return false;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return FrontCoverStems.Any(s => stem.Equals(s, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>アルバム付属ファイルとして認識できる種別を返す（該当しなければ null）</summary>
    public static CompanionKind? ClassifyAlbumCompanion(string fileName, bool includeAllImages = false)
    {
        var ext = Path.GetExtension(fileName);
        if (ext.Equals(".cue", StringComparison.OrdinalIgnoreCase)) return CompanionKind.CueSheet;
        if (RipLogExtensions.Contains(ext)) return CompanionKind.RipLog;
        if (PlaylistExtensions.Contains(ext)) return CompanionKind.Playlist;
        if (ext.Equals(".pdf", StringComparison.OrdinalIgnoreCase) || ext.Equals(".nfo", StringComparison.OrdinalIgnoreCase))
            return CompanionKind.Booklet;
        if (BookletTextNames.Contains(fileName))
            return CompanionKind.Booklet;
        if (ImageExtensions.Contains(ext))
        {
            if (includeAllImages) return CompanionKind.Artwork;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            if (AlbumArtworkPrefixes.Any(p => stem.StartsWith(p, StringComparison.OrdinalIgnoreCase)))
                return CompanionKind.Artwork;
        }
        return null;
    }

    /// <summary>音質ティアを判定する（DSD / HiRes / Lossless / Lossy）</summary>
    public static AudioQualityTier ClassifyQuality(string extension, bool? isLossless, int? sampleRate, int? bitDepth, string? codecName = null)
    {
        if (IsDsdExtension(extension) || (codecName?.Contains("DSD", StringComparison.OrdinalIgnoreCase) == true))
            return AudioQualityTier.Dsd;

        bool lossless = isLossless
            ?? (AlwaysLosslessExtensions.Contains(extension)
                || (codecName?.Contains("ALAC", StringComparison.OrdinalIgnoreCase) == true)
                || (codecName?.Contains("FLAC", StringComparison.OrdinalIgnoreCase) == true)
                || (codecName?.Contains("PCM", StringComparison.OrdinalIgnoreCase) == true)
                || (codecName?.Contains("Lossless", StringComparison.OrdinalIgnoreCase) == true));

        if (!lossless)
            return AudioQualityTier.Lossy;

        // 日本オーディオ協会 (JAS) 等のハイレゾ基準: 24bit 以上 または 88.2kHz 以上（96kHz/192kHz/384kHz 等）
        if ((bitDepth ?? 0) >= 24 || (sampleRate ?? 0) >= 88200)
            return AudioQualityTier.HiRes;

        return AudioQualityTier.Lossless;
    }

    public static string QualityLabel(AudioQualityTier tier) => tier switch
    {
        AudioQualityTier.Dsd      => "DSD",
        AudioQualityTier.HiRes    => "HiRes",
        AudioQualityTier.Lossless => "Lossless",
        AudioQualityTier.Lossy    => "Lossy",
        _ => "Other",
    };

    public static string QualityDisplayName(AudioQualityTier tier) => tier switch
    {
        AudioQualityTier.Dsd      => "DSD",
        AudioQualityTier.HiRes    => "ハイレゾ",
        AudioQualityTier.Lossless => "ロスレス",
        AudioQualityTier.Lossy    => "ロッシー",
        _ => "その他",
    };

    /// <summary>DSD レート表記（DSD64 / DSD128 / DSD256 / DSD512）</summary>
    public static string FormatDsdRate(int? sampleRate)
    {
        if (sampleRate is not > 0) return "DSD";
        // DSD64 = 2,822,400 Hz (44100 * 64)
        double mult = sampleRate.Value / 44100.0;
        return mult switch
        {
            >= 900 => "DSD1024",
            >= 450 => "DSD512",
            >= 220 => "DSD256",
            >= 110 => "DSD128",
            >= 50  => "DSD64",
            _ => "DSD",
        };
    }

    public static string FormatSampleRate(int? sampleRate)
    {
        if (sampleRate is not > 0) return "Unknown";
        if (sampleRate.Value >= 1_000_000)
            return $"{sampleRate.Value / 1_000_000.0:0.##}MHz";
        double khz = sampleRate.Value / 1000.0;
        return Math.Abs(khz - Math.Round(khz)) < 0.01
            ? $"{Math.Round(khz):0}kHz"
            : $"{khz.ToString("0.#", CultureInfo.InvariantCulture)}kHz";
    }

    public static string FormatBitDepth(int? bitDepth, AudioQualityTier tier)
    {
        if (tier == AudioQualityTier.Dsd) return "1bit";
        if (bitDepth is > 0) return $"{bitDepth}bit";
        return "Unknown";
    }

    /// <summary>パス・表示用の簡潔な音質仕様（例: 24bit-96kHz / DSD64 / 16bit-44.1kHz / 320kbps）</summary>
    public static string FormatSpec(AudioQualityTier tier, int? bitDepth, int? sampleRate, int? bitrate)
    {
        if (tier == AudioQualityTier.Dsd)
            return FormatDsdRate(sampleRate);

        if (tier is AudioQualityTier.HiRes or AudioQualityTier.Lossless)
        {
            var sr = sampleRate is > 0 ? FormatSampleRate(sampleRate) : null;
            var bd = bitDepth is > 0 ? $"{bitDepth}bit" : null;
            if (bd != null && sr != null) return $"{bd}-{sr}";
            if (sr != null) return sr;
            if (bd != null) return bd;
        }

        if (bitrate is > 0) return $"{bitrate}kbps";
        if (sampleRate is > 0) return FormatSampleRate(sampleRate);
        return "Unknown";
    }

    public static string FormatChannels(int? channels) => channels switch
    {
        1 => "1ch",
        2 => "2ch",
        6 => "5.1ch",
        8 => "7.1ch",
        > 0 => $"{channels}ch",
        _ => "Unknown",
    };

    public static string FormatDuration(double seconds)
    {
        if (seconds <= 0) return "0:00";
        var ts = TimeSpan.FromSeconds(seconds);
        return ts.TotalHours >= 1
            ? $"{(int)ts.TotalHours}:{ts.Minutes:D2}:{ts.Seconds:D2}"
            : $"{ts.Minutes}:{ts.Seconds:D2}";
    }

    public static string FormatTotalDuration(double totalSeconds)
    {
        if (totalSeconds <= 0) return "0分";
        var ts = TimeSpan.FromSeconds(totalSeconds);
        if (ts.TotalDays >= 1) return $"{(int)ts.TotalDays}日{ts.Hours}時間";
        if (ts.TotalHours >= 1) return $"{(int)ts.TotalHours}時間{ts.Minutes}分";
        return $"{Math.Max(1, (int)Math.Round(ts.TotalMinutes))}分";
    }

    /// <summary>画像バイト列のマジックバイトから拡張子を判定する</summary>
    public static string DetectImageExtension(ReadOnlySpan<byte> data, string? mimeType = null)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return ".png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return ".jpg";
        if (data.Length >= 12 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46
            && data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
            return ".webp";
        if (data.Length >= 2 && data[0] == 0x42 && data[1] == 0x4D)
            return ".bmp";

        if (mimeType != null)
        {
            if (mimeType.Contains("png", StringComparison.OrdinalIgnoreCase)) return ".png";
            if (mimeType.Contains("webp", StringComparison.OrdinalIgnoreCase)) return ".webp";
            if (mimeType.Contains("bmp", StringComparison.OrdinalIgnoreCase)) return ".bmp";
        }
        return ".jpg";
    }

    private static readonly string[] OffVocalKeywords =
    [
        "off vocal", "off-vocal", "offvocal", "オフボーカル", "オフヴォーカル",
        "instrumental", "(inst)", "(inst.)", "[inst]", "[inst.]", "（inst）", "（inst.）", " - inst", "_inst",
        "カラオケ", "karaoke", "less vocal", "without vocal", "no vocal", "back track", "backing track",
        "マイナスワン", "minus one", "vocal off",
    ];

    private static readonly string[] TvSizeKeywords =
    [
        "tv size", "tv-size", "tvsize", "tvサイズ", "tv edit", "tv ver",
        "game size", "game-size", "game ver", "short ver", "short size", "anime size", "anime edit",
        "op size", "ed size",
    ];

    /// <summary>曲名またはファイル名から Off Vocal / Instrumental / カラオケ曲かどうかを判定する</summary>
    public static bool IsOffVocalOrInstrumental(string? title, string? fileName = null) =>
        ContainsAnyKeyword(title, OffVocalKeywords) || ContainsAnyKeyword(fileName, OffVocalKeywords);

    /// <summary>曲名またはファイル名から TV Size / Short Ver. かどうかを判定する</summary>
    public static bool IsTvOrShortSize(string? title, string? fileName = null) =>
        ContainsAnyKeyword(title, TvSizeKeywords) || ContainsAnyKeyword(fileName, TvSizeKeywords);

    private static bool ContainsAnyKeyword(string? text, string[] keywords)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        foreach (var kw in keywords)
        {
            if (text.Contains(kw, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>
    /// 画像バイナリ（JPEG / PNG / WebP / BMP）のヘッダのみから解像度とプログレッシブ JPEG かどうかを超高速に読み取る。
    /// 外部ライブラリ不要・クロスプラットフォーム動作。
    /// </summary>
    public static (int Width, int Height, bool IsProgressive)? ReadImageDimensions(ReadOnlySpan<byte> data)
    {
        // PNG: 8-byte signature + IHDR chunk (width at 16..19, height at 20..23, big-endian)
        if (data.Length >= 24 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
        {
            int w = (data[16] << 24) | (data[17] << 16) | (data[18] << 8) | data[19];
            int h = (data[20] << 24) | (data[21] << 16) | (data[22] << 8) | data[23];
            return w > 0 && h > 0 ? (w, h, false) : null;
        }

        // JPEG: SOI (FF D8) → SOF0 (FF C0, baseline) / SOF2 (FF C2, progressive)
        if (data.Length >= 4 && data[0] == 0xFF && data[1] == 0xD8)
        {
            int i = 2;
            while (i + 3 < data.Length)
            {
                if (data[i] != 0xFF) { i++; continue; }
                while (i < data.Length && data[i] == 0xFF) i++;
                if (i >= data.Length) break;
                byte marker = data[i++];
                if (marker is 0xD8 or 0xD9 or 0x01 or (>= 0xD0 and <= 0xD7)) continue;
                if (i + 1 >= data.Length) break;
                int segLen = (data[i] << 8) | data[i + 1];
                if (segLen < 2 || i + segLen > data.Length) break;

                if (marker is 0xC0 or 0xC1 or 0xC2 or 0xC3 or 0xC5 or 0xC6 or 0xC7 or 0xC9 or 0xCA or 0xCB)
                {
                    if (segLen >= 7)
                    {
                        int h = (data[i + 3] << 8) | data[i + 4];
                        int w = (data[i + 5] << 8) | data[i + 6];
                        bool progressive = marker is 0xC2 or 0xC6 or 0xCA;
                        return w > 0 && h > 0 ? (w, h, progressive) : null;
                    }
                    break;
                }
                i += segLen;
            }
            return null;
        }

        // BMP: "BM", width at 18..21, height at 22..25 (little-endian)
        if (data.Length >= 26 && data[0] == 0x42 && data[1] == 0x4D)
        {
            int w = data[18] | (data[19] << 8) | (data[20] << 16) | (data[21] << 24);
            int h = Math.Abs(data[22] | (data[23] << 8) | (data[24] << 16) | (data[25] << 24));
            return w > 0 && h > 0 ? (w, h, false) : null;
        }

        // WebP: RIFF....WEBP + VP8X / VP8 / VP8L
        if (data.Length >= 30 && data[0] == 0x52 && data[1] == 0x49 && data[2] == 0x46 && data[3] == 0x46
            && data[8] == 0x57 && data[9] == 0x45 && data[10] == 0x42 && data[11] == 0x50)
        {
            if (data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == 'X')
            {
                int w = 1 + (data[24] | (data[25] << 8) | (data[26] << 16));
                int h = 1 + (data[27] | (data[28] << 8) | (data[29] << 16));
                return (w, h, false);
            }
            if (data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == ' ')
            {
                int w = (data[26] | (data[27] << 8)) & 0x3FFF;
                int h = (data[28] | (data[29] << 8)) & 0x3FFF;
                return w > 0 && h > 0 ? (w, h, false) : null;
            }
            if (data[12] == 'V' && data[13] == 'P' && data[14] == '8' && data[15] == 'L' && data.Length >= 25)
            {
                uint bits = (uint)(data[21] | (data[22] << 8) | (data[23] << 16) | (data[24] << 24));
                int w = (int)(bits & 0x3FFF) + 1;
                int h = (int)((bits >> 14) & 0x3FFF) + 1;
                return (w, h, false);
            }
        }

        return null;
    }
}
