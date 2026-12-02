using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Domain.ValueObjects;
using static MusicExplorer.Infrastructure.SqliteDb;

namespace MusicExplorer.Infrastructure;

public interface IAssetRepository
{
    Task SaveAllAsync(IEnumerable<TrackAsset> assets, CancellationToken cancellationToken = default);
    Task<Dictionary<string, TrackAsset>> LoadByPathsAsync(IEnumerable<string> sourcePaths, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TrackAsset>> LoadAllAsync(CancellationToken cancellationToken = default);
}

/// <summary>楽曲ファイルのメタデータ・ハッシュ・整理結果を SQLite（music_explorer.db）に保存する</summary>
public sealed partial class SqliteAssetRepository : IAssetRepository, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _lock = new();

    /// <summary>Windows / macOS はパスの大文字小文字を区別しないので、キャッシュの検索もそれに合わせる</summary>
    private static readonly bool CaseInsensitivePaths = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS();
    private const int LookupBatchSize = 500;

    public SqliteAssetRepository(string databasePath)
    {
        _connection = Open(databasePath);
        EnsureSchema();
    }

    private void EnsureSchema()
    {
        Execute(_connection, """
            CREATE TABLE IF NOT EXISTS Tracks (
                Id                   INTEGER PRIMARY KEY AUTOINCREMENT,
                SourcePath           TEXT NOT NULL UNIQUE,
                FileSize             INTEGER NOT NULL DEFAULT 0,
                FileCreatedAt        TEXT,
                FileModifiedAt       TEXT,
                PartialHash          TEXT,
                FullHash             TEXT,
                MetadataExtracted    INTEGER NOT NULL DEFAULT 0,
                Title                TEXT,
                Artist               TEXT,
                AlbumArtist          TEXT,
                Album                TEXT,
                TrackNumber          INTEGER,
                TrackTotal           INTEGER,
                DiscNumber           INTEGER,
                DiscTotal            INTEGER,
                Year                 INTEGER,
                OriginalYear         INTEGER,
                Genre                TEXT,
                Composer             TEXT,
                Arranger             TEXT,
                Lyricist             TEXT,
                Conductor            TEXT,
                Label                TEXT,
                CatalogNumber        TEXT,
                Grouping             TEXT,
                Isrc                 TEXT,
                Comment              TEXT,
                Rating               INTEGER,
                Bpm                  INTEGER,
                IsCompilation        INTEGER NOT NULL DEFAULT 0,
                FormatLabel          TEXT,
                CodecName            TEXT,
                SampleRate           INTEGER,
                BitDepth             INTEGER,
                Bitrate              INTEGER,
                Channels             INTEGER,
                DurationSeconds      REAL NOT NULL DEFAULT 0,
                IsLossless           INTEGER,
                IsVbr                INTEGER NOT NULL DEFAULT 0,
                ReplayGainTrackGain  TEXT,
                ReplayGainAlbumGain  TEXT,
                DynamicRange         TEXT,
                HasEmbeddedArt       INTEGER NOT NULL DEFAULT 0,
                EmbeddedArtCount     INTEGER NOT NULL DEFAULT 0,
                EmbeddedArtMime      TEXT,
                HasEmbeddedLyrics    INTEGER NOT NULL DEFAULT 0,
                HasSyncedLyrics      INTEGER NOT NULL DEFAULT 0,
                HasEmbeddedCueSheet  INTEGER NOT NULL DEFAULT 0,
                NormalizedArtist     TEXT,
                NormalizedAlbumArtist TEXT,
                NormalizedGenre      TEXT,
                NormalizedLabel      TEXT,
                OutputPath           TEXT,
                Status               TEXT NOT NULL DEFAULT 'Scanned',
                ErrorMessage         TEXT,
                ProcessedAt          TEXT,
                DuplicateGroupId     TEXT,
                IsKeptInDuplicateGroup INTEGER NOT NULL DEFAULT 1
            );
            CREATE INDEX IF NOT EXISTS IX_Tracks_OutputPath ON Tracks(OutputPath);
            CREATE INDEX IF NOT EXISTS IX_Tracks_FullHash ON Tracks(FullHash);
            """);
        // 既存 DB からの安全なマイグレーション（Arranger / Lyricist / Grouping 列を追加）
        EnsureColumn("Tracks", "Arranger", "TEXT");
        EnsureColumn("Tracks", "Lyricist", "TEXT");
        EnsureColumn("Tracks", "Grouping", "TEXT");
        if (CaseInsensitivePaths)
            Execute(_connection, "CREATE INDEX IF NOT EXISTS IX_Tracks_SourcePath_NoCase ON Tracks(SourcePath COLLATE NOCASE)");
    }

    private void EnsureColumn(string table, string column, string sqlType)
    {
        using var check = _connection.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table})";
        using var r = check.ExecuteReader();
        while (r.Read())
        {
            if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        }
        Execute(_connection, $"ALTER TABLE {table} ADD COLUMN {column} {sqlType};");
    }

    public Task SaveAllAsync(IEnumerable<TrackAsset> assets, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var list = assets.ToList();
            if (list.Count == 0) return;

            lock (_lock)
            {
                using var tx = _connection.BeginTransaction();
                using var cmd = _connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO Tracks (
                        SourcePath, FileSize, FileCreatedAt, FileModifiedAt, PartialHash, FullHash, MetadataExtracted,
                        Title, Artist, AlbumArtist, Album, TrackNumber, TrackTotal, DiscNumber, DiscTotal,
                        Year, OriginalYear, Genre, Composer, Arranger, Lyricist, Conductor, Label, CatalogNumber, Grouping, Isrc, Comment,
                        Rating, Bpm, IsCompilation, FormatLabel, CodecName, SampleRate, BitDepth, Bitrate,
                        Channels, DurationSeconds, IsLossless, IsVbr, ReplayGainTrackGain, ReplayGainAlbumGain,
                        DynamicRange, HasEmbeddedArt, EmbeddedArtCount, EmbeddedArtMime, HasEmbeddedLyrics,
                        HasSyncedLyrics, HasEmbeddedCueSheet, NormalizedArtist, NormalizedAlbumArtist,
                        NormalizedGenre, NormalizedLabel, OutputPath, Status, ErrorMessage, ProcessedAt,
                        DuplicateGroupId, IsKeptInDuplicateGroup
                    ) VALUES (
                        @SourcePath, @FileSize, @FileCreatedAt, @FileModifiedAt, @PartialHash, @FullHash, @MetadataExtracted,
                        @Title, @Artist, @AlbumArtist, @Album, @TrackNumber, @TrackTotal, @DiscNumber, @DiscTotal,
                        @Year, @OriginalYear, @Genre, @Composer, @Arranger, @Lyricist, @Conductor, @Label, @CatalogNumber, @Grouping, @Isrc, @Comment,
                        @Rating, @Bpm, @IsCompilation, @FormatLabel, @CodecName, @SampleRate, @BitDepth, @Bitrate,
                        @Channels, @DurationSeconds, @IsLossless, @IsVbr, @ReplayGainTrackGain, @ReplayGainAlbumGain,
                        @DynamicRange, @HasEmbeddedArt, @EmbeddedArtCount, @EmbeddedArtMime, @HasEmbeddedLyrics,
                        @HasSyncedLyrics, @HasEmbeddedCueSheet, @NormalizedArtist, @NormalizedAlbumArtist,
                        @NormalizedGenre, @NormalizedLabel, @OutputPath, @Status, @ErrorMessage, @ProcessedAt,
                        @DuplicateGroupId, @IsKeptInDuplicateGroup
                    )
                    ON CONFLICT(SourcePath) DO UPDATE SET
                        FileSize = excluded.FileSize,
                        FileCreatedAt = excluded.FileCreatedAt,
                        FileModifiedAt = excluded.FileModifiedAt,
                        PartialHash = CASE WHEN Tracks.FileSize = excluded.FileSize AND Tracks.FileModifiedAt IS excluded.FileModifiedAt
                            THEN COALESCE(excluded.PartialHash, Tracks.PartialHash)
                            ELSE excluded.PartialHash END,
                        FullHash = CASE WHEN Tracks.FileSize = excluded.FileSize AND Tracks.FileModifiedAt IS excluded.FileModifiedAt
                            THEN COALESCE(excluded.FullHash, Tracks.FullHash)
                            ELSE excluded.FullHash END,
                        MetadataExtracted = excluded.MetadataExtracted,
                        Title = excluded.Title,
                        Artist = excluded.Artist,
                        AlbumArtist = excluded.AlbumArtist,
                        Album = excluded.Album,
                        TrackNumber = excluded.TrackNumber,
                        TrackTotal = excluded.TrackTotal,
                        DiscNumber = excluded.DiscNumber,
                        DiscTotal = excluded.DiscTotal,
                        Year = excluded.Year,
                        OriginalYear = excluded.OriginalYear,
                        Genre = excluded.Genre,
                        Composer = excluded.Composer,
                        Arranger = excluded.Arranger,
                        Lyricist = excluded.Lyricist,
                        Conductor = excluded.Conductor,
                        Label = excluded.Label,
                        CatalogNumber = excluded.CatalogNumber,
                        Grouping = excluded.Grouping,
                        Isrc = excluded.Isrc,
                        Comment = excluded.Comment,
                        Rating = excluded.Rating,
                        Bpm = excluded.Bpm,
                        IsCompilation = excluded.IsCompilation,
                        FormatLabel = excluded.FormatLabel,
                        CodecName = excluded.CodecName,
                        SampleRate = excluded.SampleRate,
                        BitDepth = excluded.BitDepth,
                        Bitrate = excluded.Bitrate,
                        Channels = excluded.Channels,
                        DurationSeconds = excluded.DurationSeconds,
                        IsLossless = excluded.IsLossless,
                        IsVbr = excluded.IsVbr,
                        ReplayGainTrackGain = excluded.ReplayGainTrackGain,
                        ReplayGainAlbumGain = excluded.ReplayGainAlbumGain,
                        DynamicRange = excluded.DynamicRange,
                        HasEmbeddedArt = excluded.HasEmbeddedArt,
                        EmbeddedArtCount = excluded.EmbeddedArtCount,
                        EmbeddedArtMime = excluded.EmbeddedArtMime,
                        HasEmbeddedLyrics = excluded.HasEmbeddedLyrics,
                        HasSyncedLyrics = excluded.HasSyncedLyrics,
                        HasEmbeddedCueSheet = excluded.HasEmbeddedCueSheet,
                        NormalizedArtist = excluded.NormalizedArtist,
                        NormalizedAlbumArtist = excluded.NormalizedAlbumArtist,
                        NormalizedGenre = excluded.NormalizedGenre,
                        NormalizedLabel = excluded.NormalizedLabel,
                        OutputPath = excluded.OutputPath,
                        Status = excluded.Status,
                        ErrorMessage = excluded.ErrorMessage,
                        ProcessedAt = excluded.ProcessedAt,
                        DuplicateGroupId = excluded.DuplicateGroupId,
                        IsKeptInDuplicateGroup = excluded.IsKeptInDuplicateGroup;
                    """;

                // パラメータは一度だけ作ってステートメントを準備し、行ごとに値だけ差し替える。
                // 型は値から推論させる（INTEGER/REAL/TEXT/NULL が行ごとに混在するため）
                foreach (Match pm in ParameterNameRegex().Matches(cmd.CommandText))
                    if (!cmd.Parameters.Contains(pm.Value))
                        cmd.Parameters.Add(new SqliteParameter { ParameterName = pm.Value });
                cmd.Prepare();

                foreach (var a in list)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    BindAsset(cmd, a);
                    cmd.ExecuteNonQuery();
                }

                tx.Commit();
            }
        }, cancellationToken);

    public Task<Dictionary<string, TrackAsset>> LoadByPathsAsync(IEnumerable<string> sourcePaths, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var paths = sourcePaths.Distinct(PathUtil.Comparer).ToList();
            var map = new Dictionary<string, TrackAsset>(PathUtil.Comparer);
            if (paths.Count == 0) return map;

            lock (_lock)
            {
                var collate = CaseInsensitivePaths ? " COLLATE NOCASE" : "";
                for (int offset = 0; offset < paths.Count; offset += LookupBatchSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var chunk = paths.GetRange(offset, Math.Min(LookupBatchSize, paths.Count - offset));
                    using var cmd = _connection.CreateCommand();
                    var placeholders = new string[chunk.Count];
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        var p = $"@p{i}";
                        placeholders[i] = p;
                        cmd.Parameters.AddWithValue(p, chunk[i]);
                    }
                    cmd.CommandText = $"SELECT * FROM Tracks WHERE SourcePath{collate} IN ({string.Join(",", placeholders)})";
                    using var r = cmd.ExecuteReader();
                    var ord = new Ordinals(r);
                    while (r.Read())
                    {
                        var asset = ReadAsset(r, ord);
                        map[asset.SourcePath] = asset;
                    }
                }
            }
            return map;
        }, cancellationToken);

    public Task<IReadOnlyList<TrackAsset>> LoadAllAsync(CancellationToken cancellationToken = default) =>
        Task.Run<IReadOnlyList<TrackAsset>>(() =>
        {
            var list = new List<TrackAsset>();
            lock (_lock)
            {
                using var cmd = _connection.CreateCommand();
                cmd.CommandText = "SELECT * FROM Tracks ORDER BY Id DESC";
                using var r = cmd.ExecuteReader();
                var ord = new Ordinals(r);
                while (r.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    list.Add(ReadAsset(r, ord));
                }
            }
            return list;
        }, cancellationToken);

    private static void Set(SqliteCommand cmd, string name, object value) => cmd.Parameters[name].Value = value;

    private static void BindAsset(SqliteCommand cmd, TrackAsset a)
    {
        var m = a.Metadata;
        Set(cmd, "@SourcePath", a.SourcePath);
        Set(cmd, "@FileSize", a.FileSize);
        Set(cmd, "@FileCreatedAt", Db(a.FileCreatedAt));
        Set(cmd, "@FileModifiedAt", Db(a.FileModifiedAt));
        Set(cmd, "@PartialHash", Db(a.PartialHash));
        Set(cmd, "@FullHash", Db(a.FullHash));
        Set(cmd, "@MetadataExtracted", a.MetadataExtracted ? 1 : 0);

        Set(cmd, "@Title", Db(m?.Title));
        Set(cmd, "@Artist", Db(m?.Artist));
        Set(cmd, "@AlbumArtist", Db(m?.AlbumArtist));
        Set(cmd, "@Album", Db(m?.Album));
        Set(cmd, "@TrackNumber", Db(m?.TrackNumber));
        Set(cmd, "@TrackTotal", Db(m?.TrackTotal));
        Set(cmd, "@DiscNumber", Db(m?.DiscNumber));
        Set(cmd, "@DiscTotal", Db(m?.DiscTotal));
        Set(cmd, "@Year", Db(m?.Year));
        Set(cmd, "@OriginalYear", Db(m?.OriginalYear));
        Set(cmd, "@Genre", Db(m?.Genre));
        Set(cmd, "@Composer", Db(m?.Composer));
        Set(cmd, "@Arranger", Db(m?.Arranger));
        Set(cmd, "@Lyricist", Db(m?.Lyricist));
        Set(cmd, "@Conductor", Db(m?.Conductor));
        Set(cmd, "@Label", Db(m?.Label));
        Set(cmd, "@CatalogNumber", Db(m?.CatalogNumber));
        Set(cmd, "@Grouping", Db(m?.Grouping));
        Set(cmd, "@Isrc", Db(m?.Isrc));
        Set(cmd, "@Comment", Db(m?.Comment));
        Set(cmd, "@Rating", Db(m?.Rating));
        Set(cmd, "@Bpm", Db(m?.Bpm));
        Set(cmd, "@IsCompilation", m?.IsCompilation == true ? 1 : 0);
        Set(cmd, "@FormatLabel", Db(m?.FormatLabel));
        Set(cmd, "@CodecName", Db(m?.CodecName));
        Set(cmd, "@SampleRate", Db(m?.SampleRate));
        Set(cmd, "@BitDepth", Db(m?.BitDepth));
        Set(cmd, "@Bitrate", Db(m?.Bitrate));
        Set(cmd, "@Channels", Db(m?.Channels));
        Set(cmd, "@DurationSeconds", m?.DurationSeconds ?? 0);
        Set(cmd, "@IsLossless", m?.IsLossless.HasValue == true ? (m.IsLossless.Value ? 1 : 0) : DBNull.Value);
        Set(cmd, "@IsVbr", m?.IsVbr == true ? 1 : 0);
        Set(cmd, "@ReplayGainTrackGain", Db(m?.ReplayGainTrackGain));
        Set(cmd, "@ReplayGainAlbumGain", Db(m?.ReplayGainAlbumGain));
        Set(cmd, "@DynamicRange", Db(m?.DynamicRange));
        Set(cmd, "@HasEmbeddedArt", m?.HasEmbeddedArt == true ? 1 : 0);
        Set(cmd, "@EmbeddedArtCount", m?.EmbeddedArtCount ?? 0);
        Set(cmd, "@EmbeddedArtMime", Db(m?.EmbeddedArtMime));
        Set(cmd, "@HasEmbeddedLyrics", m?.HasEmbeddedLyrics == true ? 1 : 0);
        Set(cmd, "@HasSyncedLyrics", m?.HasSyncedLyrics == true ? 1 : 0);
        Set(cmd, "@HasEmbeddedCueSheet", m?.HasEmbeddedCueSheet == true ? 1 : 0);

        Set(cmd, "@NormalizedArtist", Db(a.NormalizedArtist));
        Set(cmd, "@NormalizedAlbumArtist", Db(a.NormalizedAlbumArtist));
        Set(cmd, "@NormalizedGenre", Db(a.NormalizedGenre));
        Set(cmd, "@NormalizedLabel", Db(a.NormalizedLabel));
        Set(cmd, "@OutputPath", Db(a.OutputPath));
        Set(cmd, "@Status", a.Status.ToString());
        Set(cmd, "@ErrorMessage", Db(a.ErrorMessage));
        Set(cmd, "@ProcessedAt", Db(a.ProcessedAt));
        Set(cmd, "@DuplicateGroupId", Db(a.DuplicateGroupId));
        Set(cmd, "@IsKeptInDuplicateGroup", a.IsKeptInDuplicateGroup ? 1 : 0);
    }

    private static TrackAsset ReadAsset(SqliteDataReader r, Ordinals o)
    {
        var isLosslessInt = Int(r, o["IsLossless"]);
        var meta = new AudioMetadata
        {
            Title               = Str(r, o["Title"]),
            Artist              = Str(r, o["Artist"]),
            AlbumArtist         = Str(r, o["AlbumArtist"]),
            Album               = Str(r, o["Album"]),
            TrackNumber         = Int(r, o["TrackNumber"]),
            TrackTotal          = Int(r, o["TrackTotal"]),
            DiscNumber          = Int(r, o["DiscNumber"]),
            DiscTotal           = Int(r, o["DiscTotal"]),
            Year                = Int(r, o["Year"]),
            OriginalYear        = Int(r, o["OriginalYear"]),
            Genre               = Str(r, o["Genre"]),
            Composer            = Str(r, o["Composer"]),
            Arranger            = Str(r, o["Arranger"]),
            Lyricist            = Str(r, o["Lyricist"]),
            Conductor           = Str(r, o["Conductor"]),
            Label               = Str(r, o["Label"]),
            CatalogNumber       = Str(r, o["CatalogNumber"]),
            Grouping            = Str(r, o["Grouping"]),
            Isrc                = Str(r, o["Isrc"]),
            Comment             = Str(r, o["Comment"]),
            Rating              = Int(r, o["Rating"]),
            Bpm                 = Int(r, o["Bpm"]),
            IsCompilation       = Int(r, o["IsCompilation"]) == 1,
            FormatLabel         = Str(r, o["FormatLabel"]),
            CodecName           = Str(r, o["CodecName"]),
            SampleRate          = Int(r, o["SampleRate"]),
            BitDepth            = Int(r, o["BitDepth"]),
            Bitrate             = Int(r, o["Bitrate"]),
            Channels            = Int(r, o["Channels"]),
            DurationSeconds     = Real(r, o["DurationSeconds"]) ?? 0,
            IsLossless          = isLosslessInt.HasValue ? isLosslessInt.Value == 1 : null,
            IsVbr               = Int(r, o["IsVbr"]) == 1,
            ReplayGainTrackGain = Str(r, o["ReplayGainTrackGain"]),
            ReplayGainAlbumGain = Str(r, o["ReplayGainAlbumGain"]),
            DynamicRange        = Str(r, o["DynamicRange"]),
            HasEmbeddedArt      = Int(r, o["HasEmbeddedArt"]) == 1,
            EmbeddedArtCount    = Int(r, o["EmbeddedArtCount"]) ?? 0,
            EmbeddedArtMime     = Str(r, o["EmbeddedArtMime"]),
            HasEmbeddedLyrics   = Int(r, o["HasEmbeddedLyrics"]) == 1,
            HasSyncedLyrics     = Int(r, o["HasSyncedLyrics"]) == 1,
            HasEmbeddedCueSheet = Int(r, o["HasEmbeddedCueSheet"]) == 1,
        };

        return new TrackAsset
        {
            Id                     = r.GetInt64(o["Id"]),
            SourcePath             = Str(r, o["SourcePath"]) ?? string.Empty,
            FileSize               = r.GetInt64(o["FileSize"]),
            FileCreatedAt          = Date(r, o["FileCreatedAt"]) ?? default,
            FileModifiedAt         = Date(r, o["FileModifiedAt"]) ?? default,
            PartialHash            = Str(r, o["PartialHash"]),
            FullHash               = Str(r, o["FullHash"]),
            MetadataExtracted      = Int(r, o["MetadataExtracted"]) == 1,
            Metadata               = meta.IsEmpty ? null : meta,
            NormalizedArtist       = Str(r, o["NormalizedArtist"]),
            NormalizedAlbumArtist  = Str(r, o["NormalizedAlbumArtist"]),
            NormalizedGenre        = Str(r, o["NormalizedGenre"]),
            NormalizedLabel        = Str(r, o["NormalizedLabel"]),
            OutputPath             = Str(r, o["OutputPath"]),
            Status                 = Enum.TryParse<AssetStatus>(Str(r, o["Status"]), out var st) ? st : AssetStatus.Scanned,
            ErrorMessage           = Str(r, o["ErrorMessage"]),
            ProcessedAt            = Date(r, o["ProcessedAt"]),
            DuplicateGroupId       = Str(r, o["DuplicateGroupId"]),
            IsKeptInDuplicateGroup = Int(r, o["IsKeptInDuplicateGroup"]) != 0,
        };
    }

    /// <summary>列名 → 列位置。リーダーごとに一度だけ引いて、行ごとの GetOrdinal を省く</summary>
    private sealed class Ordinals
    {
        private readonly Dictionary<string, int> _map = new(StringComparer.OrdinalIgnoreCase);

        public Ordinals(SqliteDataReader r)
        {
            for (int i = 0; i < r.FieldCount; i++) _map[r.GetName(i)] = i;
        }

        public int this[string column] => _map[column];
    }

    [GeneratedRegex(@"@\w+")]
    private static partial Regex ParameterNameRegex();

    public void Dispose() => _connection.Dispose();
}
