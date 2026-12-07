using System.Globalization;
using System.Text.RegularExpressions;
using ATL;
using Microsoft.Data.Sqlite;
using MusicExplorer.Domain.Entities;
using Newtonsoft.Json;
using static MusicExplorer.Infrastructure.SqliteDb;

namespace MusicExplorer.Infrastructure;

public interface ITagWriter
{
    TagSnapshot ReadSnapshot(string audioPath);
    bool ApplyPatch(string audioPath, TagPatch patch, bool onlyFillEmpty = false);
    bool RestoreSnapshot(string audioPath, TagSnapshot snapshot);
}

/// <summary>
/// ATL.NET (z440.atl.core) を使った安全な実ファイルタグ書き込み。
/// FLAC (VorbisComment) / MP3 (ID3v2) / M4A / ALAC / DSF / WAV / Ogg / Opus 等に対応。
/// </summary>
public sealed partial class AtlTagWriter : ITagWriter
{
    [GeneratedRegex(@"^\[(\d{1,3}):(\d{2})(?:\.(\d{1,3}))?\](.*)$")]
    private static partial Regex LrcLineRegex();

    public TagSnapshot ReadSnapshot(string audioPath)
    {
        using var fileLock = FileAccessGate.Shared.Lock(audioPath);
        var extracted = AtlMetadataExtractor.ExtractOne(audioPath).Data;
        string? trackPeak = null;
        string? albumPeak = null;
        if (File.Exists(audioPath))
        {
            try
            {
                var tr = new Track(audioPath);
                trackPeak = FindAdditionalIgnoreCase(tr.AdditionalFields, "REPLAYGAIN_TRACK_PEAK");
                albumPeak = FindAdditionalIgnoreCase(tr.AdditionalFields, "REPLAYGAIN_ALBUM_PEAK");
            }
            catch { }
        }
        return new TagSnapshot
        {
            Title         = extracted?.Title,
            Artist        = extracted?.Artist,
            AlbumArtist   = extracted?.AlbumArtist,
            Album         = extracted?.Album,
            Year          = extracted?.Year,
            Genre         = extracted?.Genre,
            Composer      = extracted?.Composer,
            Arranger      = extracted?.Arranger,
            Lyricist      = extracted?.Lyricist,
            Conductor     = extracted?.Conductor,
            Label         = extracted?.Label,
            CatalogNumber = extracted?.CatalogNumber,
            Grouping      = extracted?.Grouping,
            ReplayGainTrackGain = extracted?.ReplayGainTrackGain,
            ReplayGainTrackPeak = trackPeak,
            ReplayGainAlbumGain = extracted?.ReplayGainAlbumGain,
            ReplayGainAlbumPeak = albumPeak,
        };
    }

    private static string? FindAdditionalIgnoreCase(IDictionary<string, string>? fields, string key)
    {
        if (fields == null) return null;
        foreach (var kv in fields)
            if (kv.Key.Equals(key, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(kv.Value))
                return kv.Value;
        return null;
    }

    public bool ApplyPatch(string audioPath, TagPatch patch, bool onlyFillEmpty = false)
    {
        // 転送・整理など他の処理が同じファイルを読み書きしている間は、そのファイルだけ順番を待つ
        using var fileLock = FileAccessGate.Shared.Lock(audioPath);
        if (!patch.HasAnyTagField || !File.Exists(audioPath)) return false;

        var track = new Track(audioPath);
        var current = AtlMetadataExtractor.ExtractOne(audioPath).Data;
        bool changed = false;

        bool ShouldSetStr(string? next, string? existing) =>
            next != null
            && (!onlyFillEmpty || string.IsNullOrWhiteSpace(existing))
            && !string.Equals(next, existing ?? string.Empty, StringComparison.Ordinal);

        if (ShouldSetStr(patch.Title, current?.Title))
        {
            track.Title = patch.Title!;
            changed = true;
        }
        if (ShouldSetStr(patch.Artist, current?.Artist))
        {
            track.Artist = patch.Artist!;
            changed = true;
        }
        if (ShouldSetStr(patch.AlbumArtist, current?.AlbumArtist))
        {
            track.AlbumArtist = patch.AlbumArtist!;
            changed = true;
        }
        if (ShouldSetStr(patch.Album, current?.Album))
        {
            track.Album = patch.Album!;
            changed = true;
        }
        if (patch.Year is > 0 && (!onlyFillEmpty || current?.Year is null or <= 0) && patch.Year != current?.Year)
        {
            track.Year = patch.Year;
            changed = true;
        }
        if (ShouldSetStr(patch.Genre, current?.Genre))
        {
            track.Genre = patch.Genre!;
            changed = true;
        }
        if (ShouldSetStr(patch.Composer, current?.Composer))
        {
            track.Composer = patch.Composer!;
            changed = true;
        }
        if (ShouldSetStr(patch.Arranger, current?.Arranger))
        {
            SetOrRemoveAdditionalField(track, "ARRANGER", patch.Arranger);
            changed = true;
        }
        if (ShouldSetStr(patch.Lyricist, current?.Lyricist))
        {
            track.Lyricist = patch.Lyricist!;
            SetOrRemoveAdditionalField(track, "LYRICIST", patch.Lyricist);
            changed = true;
        }
        if (ShouldSetStr(patch.Conductor, current?.Conductor))
        {
            track.Conductor = patch.Conductor!;
            changed = true;
        }
        if (ShouldSetStr(patch.Label, current?.Label))
        {
            track.Publisher = patch.Label!;
            changed = true;
        }
        if (ShouldSetStr(patch.CatalogNumber, current?.CatalogNumber))
        {
            track.CatalogNumber = patch.CatalogNumber!;
            SetOrRemoveAdditionalField(track, "CATALOGNUMBER", patch.CatalogNumber);
            changed = true;
        }
        if (ShouldSetStr(patch.Grouping, current?.Grouping))
        {
            track.Group = patch.Grouping!;
            SetOrRemoveAdditionalField(track, "GROUPING", patch.Grouping);
            changed = true;
        }
        if (ShouldSetStr(patch.ReplayGainTrackGain, current?.ReplayGainTrackGain))
        {
            SetOrRemoveAdditionalField(track, "REPLAYGAIN_TRACK_GAIN", patch.ReplayGainTrackGain);
            if (!string.IsNullOrWhiteSpace(patch.ReplayGainTrackPeak))
                SetAdditionalField(track, "REPLAYGAIN_TRACK_PEAK", patch.ReplayGainTrackPeak!);
            changed = true;
        }
        if (ShouldSetStr(patch.ReplayGainAlbumGain, current?.ReplayGainAlbumGain))
        {
            SetOrRemoveAdditionalField(track, "REPLAYGAIN_ALBUM_GAIN", patch.ReplayGainAlbumGain);
            if (!string.IsNullOrWhiteSpace(patch.ReplayGainAlbumPeak))
                SetAdditionalField(track, "REPLAYGAIN_ALBUM_PEAK", patch.ReplayGainAlbumPeak!);
            changed = true;
        }
        if (patch.CoverArtBytes is { Length: > 0 } && (!onlyFillEmpty || current?.HasEmbeddedArt != true))
        {
            var pic = PictureInfo.fromBinaryData(patch.CoverArtBytes, PictureInfo.PIC_TYPE.Front);
            for (int i = track.EmbeddedPictures.Count - 1; i >= 0; i--)
            {
                if (track.EmbeddedPictures[i].PicType == PictureInfo.PIC_TYPE.Front)
                    track.EmbeddedPictures.RemoveAt(i);
            }
            track.EmbeddedPictures.Add(pic);
            changed = true;
        }
        if (!string.IsNullOrWhiteSpace(patch.LyricsText) && (!onlyFillEmpty || current?.HasEmbeddedLyrics != true))
        {
            ApplyEmbeddedLyrics(track, patch.LyricsText!, patch.LyricsIsSynced);
            changed = true;
        }

        if (!changed) return false;
        return track.Save();
    }

    public bool RestoreSnapshot(string audioPath, TagSnapshot snapshot)
    {
        using var fileLock = FileAccessGate.Shared.Lock(audioPath);
        if (!File.Exists(audioPath)) return false;

        var track = new Track(audioPath);
        track.Title         = snapshot.Title ?? string.Empty;
        track.Artist        = snapshot.Artist ?? string.Empty;
        track.AlbumArtist   = snapshot.AlbumArtist ?? string.Empty;
        track.Album         = snapshot.Album ?? string.Empty;
        track.Year          = snapshot.Year ?? 0;
        track.Genre         = snapshot.Genre ?? string.Empty;
        track.Composer      = snapshot.Composer ?? string.Empty;
        track.Lyricist      = snapshot.Lyricist ?? string.Empty;
        track.Conductor     = snapshot.Conductor ?? string.Empty;
        track.Publisher     = snapshot.Label ?? string.Empty;
        track.CatalogNumber = snapshot.CatalogNumber ?? string.Empty;
        track.Group         = snapshot.Grouping ?? string.Empty;

        SetOrRemoveAdditionalField(track, "ARRANGER", snapshot.Arranger);
        SetOrRemoveAdditionalField(track, "LYRICIST", snapshot.Lyricist);
        SetOrRemoveAdditionalField(track, "CATALOGNUMBER", snapshot.CatalogNumber);
        SetOrRemoveAdditionalField(track, "GROUPING", snapshot.Grouping);
        SetOrRemoveAdditionalField(track, "REPLAYGAIN_TRACK_GAIN", snapshot.ReplayGainTrackGain);
        SetOrRemoveAdditionalField(track, "REPLAYGAIN_TRACK_PEAK", snapshot.ReplayGainTrackPeak);
        SetOrRemoveAdditionalField(track, "REPLAYGAIN_ALBUM_GAIN", snapshot.ReplayGainAlbumGain);
        SetOrRemoveAdditionalField(track, "REPLAYGAIN_ALBUM_PEAK", snapshot.ReplayGainAlbumPeak);

        return track.Save();
    }

    private static void SetAdditionalField(Track track, string key, string value)
    {
        // 大文字・小文字違いの既存キーがあれば統一して更新
        var existingKey = track.AdditionalFields.Keys.FirstOrDefault(k => k.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (existingKey != null && existingKey != key)
            track.AdditionalFields.Remove(existingKey);
        track.AdditionalFields[key] = value;
    }

    private static void SetOrRemoveAdditionalField(Track track, string key, string? value)
    {
        var keys = track.AdditionalFields.Keys.Where(k => k.Equals(key, StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var k in keys) track.AdditionalFields.Remove(k);
        if (!string.IsNullOrWhiteSpace(value))
            track.AdditionalFields[key] = value;
    }

    private static void ApplyEmbeddedLyrics(Track track, string lyricsText, bool isSynced)
    {
        var info = new LyricsInfo
        {
            LanguageCode = "jpn",
            UnsynchronizedLyrics = lyricsText,
        };
        if (isSynced)
        {
            foreach (var rawLine in lyricsText.Split('\n'))
            {
                var m = LrcLineRegex().Match(rawLine.Trim());
                if (!m.Success) continue;
                int min = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                int sec = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                int ms = 0;
                if (m.Groups[3].Success)
                {
                    var frac = m.Groups[3].Value;
                    ms = frac.Length switch
                    {
                        1 => int.Parse(frac, CultureInfo.InvariantCulture) * 100,
                        2 => int.Parse(frac, CultureInfo.InvariantCulture) * 10,
                        _ => int.Parse(frac[..3], CultureInfo.InvariantCulture),
                    };
                }
                int totalMs = (min * 60 + sec) * 1000 + ms;
                info.SynchronizedLyrics.Add(new LyricsInfo.LyricsPhrase(totalMs, m.Groups[4].Value.Trim()));
            }
        }
        track.Lyrics.Clear();
        track.Lyrics.Add(info);
    }
}

public sealed record TagEditRecord(
    long Id,
    string BatchId,
    string FilePath,
    TagSnapshot Before,
    TagSnapshot After,
    string Summary,
    DateTime At);

/// <summary>タグ編集の履歴を SQLite に保存し、直前のバッチ編集を安全に Undo できるようにする</summary>
public sealed class TagHistoryRepository : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _lock = new();

    public TagHistoryRepository(string databasePath)
    {
        _connection = Open(databasePath);
        EnsureSchema();
    }

    private void EnsureSchema() => Execute(_connection, """
        CREATE TABLE IF NOT EXISTS TagEdits (
            Id         INTEGER PRIMARY KEY AUTOINCREMENT,
            BatchId    TEXT NOT NULL,
            FilePath   TEXT NOT NULL,
            BeforeJson TEXT NOT NULL,
            AfterJson  TEXT NOT NULL,
            Summary    TEXT NOT NULL DEFAULT '',
            At         TEXT NOT NULL,
            UndoneAt   TEXT
        );
        CREATE INDEX IF NOT EXISTS IX_TagEdits_BatchId ON TagEdits(BatchId);
        """);

    public void Record(string batchId, string filePath, TagSnapshot before, TagSnapshot after, string summary)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO TagEdits (BatchId, FilePath, BeforeJson, AfterJson, Summary, At)
                VALUES (@B, @P, @Bef, @Aft, @S, @At)
                """;
            cmd.Parameters.AddWithValue("@B", batchId);
            cmd.Parameters.AddWithValue("@P", filePath);
            cmd.Parameters.AddWithValue("@Bef", JsonConvert.SerializeObject(before));
            cmd.Parameters.AddWithValue("@Aft", JsonConvert.SerializeObject(after));
            cmd.Parameters.AddWithValue("@S", summary);
            cmd.Parameters.AddWithValue("@At", Db(DateTime.Now));
            cmd.ExecuteNonQuery();
        }
    }

    public string? GetLatestUndoableBatchId()
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT BatchId FROM TagEdits WHERE UndoneAt IS NULL ORDER BY Id DESC LIMIT 1";
            return cmd.ExecuteScalar() as string;
        }
    }

    public IReadOnlyList<TagEditRecord> GetBatch(string batchId)
    {
        lock (_lock)
        {
            var list = new List<TagEditRecord>();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "SELECT Id, BatchId, FilePath, BeforeJson, AfterJson, Summary, At FROM TagEdits WHERE BatchId = @B AND UndoneAt IS NULL ORDER BY Id DESC";
            cmd.Parameters.AddWithValue("@B", batchId);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var before = JsonConvert.DeserializeObject<TagSnapshot>(r.GetString(3)) ?? new TagSnapshot();
                var after  = JsonConvert.DeserializeObject<TagSnapshot>(r.GetString(4)) ?? new TagSnapshot();
                list.Add(new TagEditRecord(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetString(2),
                    before,
                    after,
                    r.GetString(5),
                    ParseDate(r.GetString(6)) ?? DateTime.MinValue));
            }
            return list;
        }
    }

    public void MarkBatchUndone(string batchId)
    {
        lock (_lock)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE TagEdits SET UndoneAt = @U WHERE BatchId = @B";
            cmd.Parameters.AddWithValue("@U", Db(DateTime.Now));
            cmd.Parameters.AddWithValue("@B", batchId);
            cmd.ExecuteNonQuery();
        }
    }

    public void Dispose() => _connection.Dispose();
}
