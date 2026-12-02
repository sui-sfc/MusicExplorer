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
public sealed class SqliteAssetRepository : IAssetRepository, IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly object _lock = new();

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

        // 既存 DB からの安全なマイグレーション（Arranger / Lyricist 列を追加）
        EnsureColumn("Tracks", "Arranger", "TEXT");
        EnsureColumn("Tracks", "Lyricist", "TEXT");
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
                        Year, OriginalYear, Genre, Composer, Arranger, Lyricist, Conductor, Label, CatalogNumber, Isrc, Comment,
                        Rating, Bpm, IsCompilation, FormatLabel, CodecName, SampleRate, BitDepth, Bitrate,
                        Channels, DurationSeconds, IsLossless, IsVbr, ReplayGainTrackGain, ReplayGainAlbumGain,
                        DynamicRange, HasEmbeddedArt, EmbeddedArtCount, EmbeddedArtMime, HasEmbeddedLyrics,
                        HasSyncedLyrics, HasEmbeddedCueSheet, NormalizedArtist, NormalizedAlbumArtist,
                        NormalizedGenre, NormalizedLabel, OutputPath, Status, ErrorMessage, ProcessedAt,
                        DuplicateGroupId, IsKeptInDuplicateGroup
                    ) VALUES (
                        @SourcePath, @FileSize, @FileCreatedAt, @FileModifiedAt, @PartialHash, @FullHash, @MetadataExtracted,
                        @Title, @Artist, @AlbumArtist, @Album, @TrackNumber, @TrackTotal, @DiscNumber, @DiscTotal,
                        @Year, @OriginalYear, @Genre, @Composer, @Arranger, @Lyricist, @Conductor, @Label, @CatalogNumber, @Isrc, @Comment,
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
                        PartialHash = COALESCE(excluded.PartialHash, Tracks.PartialHash),
                        FullHash = COALESCE(excluded.FullHash, Tracks.FullHash),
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

                foreach (var a in list)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    cmd.Parameters.Clear();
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
                const int chunkSize = 500;
                for (int offset = 0; offset < paths.Count; offset += chunkSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var chunk = paths.GetRange(offset, Math.Min(chunkSize, paths.Count - offset));
                    using var cmd = _connection.CreateCommand();
                    var placeholders = new string[chunk.Count];
                    for (int i = 0; i < chunk.Count; i++)
                    {
                        var p = $"@p{i}";
                        placeholders[i] = p;
                        cmd.Parameters.AddWithValue(p, chunk[i]);
                    }
                    cmd.CommandText = $"SELECT * FROM Tracks WHERE SourcePath IN ({string.Join(",", placeholders)})";
                    using var r = cmd.ExecuteReader();
                    while (r.Read())
                    {
                        var asset = ReadAsset(r);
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
                while (r.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    list.Add(ReadAsset(r));
                }
            }
            return list;
        }, cancellationToken);

    private static void BindAsset(SqliteCommand cmd, TrackAsset a)
    {
        var m = a.Metadata;
        cmd.Parameters.AddWithValue("@SourcePath", a.SourcePath);
        cmd.Parameters.AddWithValue("@FileSize", a.FileSize);
        cmd.Parameters.AddWithValue("@FileCreatedAt", Db(a.FileCreatedAt));
        cmd.Parameters.AddWithValue("@FileModifiedAt", Db(a.FileModifiedAt));
        cmd.Parameters.AddWithValue("@PartialHash", Db(a.PartialHash));
        cmd.Parameters.AddWithValue("@FullHash", Db(a.FullHash));
        cmd.Parameters.AddWithValue("@MetadataExtracted", a.MetadataExtracted ? 1 : 0);

        cmd.Parameters.AddWithValue("@Title", Db(m?.Title));
        cmd.Parameters.AddWithValue("@Artist", Db(m?.Artist));
        cmd.Parameters.AddWithValue("@AlbumArtist", Db(m?.AlbumArtist));
        cmd.Parameters.AddWithValue("@Album", Db(m?.Album));
        cmd.Parameters.AddWithValue("@TrackNumber", Db(m?.TrackNumber));
        cmd.Parameters.AddWithValue("@TrackTotal", Db(m?.TrackTotal));
        cmd.Parameters.AddWithValue("@DiscNumber", Db(m?.DiscNumber));
        cmd.Parameters.AddWithValue("@DiscTotal", Db(m?.DiscTotal));
        cmd.Parameters.AddWithValue("@Year", Db(m?.Year));
        cmd.Parameters.AddWithValue("@OriginalYear", Db(m?.OriginalYear));
        cmd.Parameters.AddWithValue("@Genre", Db(m?.Genre));
        cmd.Parameters.AddWithValue("@Composer", Db(m?.Composer));
        cmd.Parameters.AddWithValue("@Arranger", Db(m?.Arranger));
        cmd.Parameters.AddWithValue("@Lyricist", Db(m?.Lyricist));
        cmd.Parameters.AddWithValue("@Conductor", Db(m?.Conductor));
        cmd.Parameters.AddWithValue("@Label", Db(m?.Label));
        cmd.Parameters.AddWithValue("@CatalogNumber", Db(m?.CatalogNumber));
        cmd.Parameters.AddWithValue("@Isrc", Db(m?.Isrc));
        cmd.Parameters.AddWithValue("@Comment", Db(m?.Comment));
        cmd.Parameters.AddWithValue("@Rating", Db(m?.Rating));
        cmd.Parameters.AddWithValue("@Bpm", Db(m?.Bpm));
        cmd.Parameters.AddWithValue("@IsCompilation", m?.IsCompilation == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@FormatLabel", Db(m?.FormatLabel));
        cmd.Parameters.AddWithValue("@CodecName", Db(m?.CodecName));
        cmd.Parameters.AddWithValue("@SampleRate", Db(m?.SampleRate));
        cmd.Parameters.AddWithValue("@BitDepth", Db(m?.BitDepth));
        cmd.Parameters.AddWithValue("@Bitrate", Db(m?.Bitrate));
        cmd.Parameters.AddWithValue("@Channels", Db(m?.Channels));
        cmd.Parameters.AddWithValue("@DurationSeconds", m?.DurationSeconds ?? 0);
        cmd.Parameters.AddWithValue("@IsLossless", m?.IsLossless.HasValue == true ? (m.IsLossless.Value ? 1 : 0) : DBNull.Value);
        cmd.Parameters.AddWithValue("@IsVbr", m?.IsVbr == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@ReplayGainTrackGain", Db(m?.ReplayGainTrackGain));
        cmd.Parameters.AddWithValue("@ReplayGainAlbumGain", Db(m?.ReplayGainAlbumGain));
        cmd.Parameters.AddWithValue("@DynamicRange", Db(m?.DynamicRange));
        cmd.Parameters.AddWithValue("@HasEmbeddedArt", m?.HasEmbeddedArt == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@EmbeddedArtCount", m?.EmbeddedArtCount ?? 0);
        cmd.Parameters.AddWithValue("@EmbeddedArtMime", Db(m?.EmbeddedArtMime));
        cmd.Parameters.AddWithValue("@HasEmbeddedLyrics", m?.HasEmbeddedLyrics == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@HasSyncedLyrics", m?.HasSyncedLyrics == true ? 1 : 0);
        cmd.Parameters.AddWithValue("@HasEmbeddedCueSheet", m?.HasEmbeddedCueSheet == true ? 1 : 0);

        cmd.Parameters.AddWithValue("@NormalizedArtist", Db(a.NormalizedArtist));
        cmd.Parameters.AddWithValue("@NormalizedAlbumArtist", Db(a.NormalizedAlbumArtist));
        cmd.Parameters.AddWithValue("@NormalizedGenre", Db(a.NormalizedGenre));
        cmd.Parameters.AddWithValue("@NormalizedLabel", Db(a.NormalizedLabel));
        cmd.Parameters.AddWithValue("@OutputPath", Db(a.OutputPath));
        cmd.Parameters.AddWithValue("@Status", a.Status.ToString());
        cmd.Parameters.AddWithValue("@ErrorMessage", Db(a.ErrorMessage));
        cmd.Parameters.AddWithValue("@ProcessedAt", Db(a.ProcessedAt));
        cmd.Parameters.AddWithValue("@DuplicateGroupId", Db(a.DuplicateGroupId));
        cmd.Parameters.AddWithValue("@IsKeptInDuplicateGroup", a.IsKeptInDuplicateGroup ? 1 : 0);
    }

    private static TrackAsset ReadAsset(SqliteDataReader r)
    {
        var isLosslessInt = Int(r, "IsLossless");
        var meta = new AudioMetadata
        {
            Title               = Str(r, "Title"),
            Artist              = Str(r, "Artist"),
            AlbumArtist         = Str(r, "AlbumArtist"),
            Album               = Str(r, "Album"),
            TrackNumber         = Int(r, "TrackNumber"),
            TrackTotal          = Int(r, "TrackTotal"),
            DiscNumber          = Int(r, "DiscNumber"),
            DiscTotal           = Int(r, "DiscTotal"),
            Year                = Int(r, "Year"),
            OriginalYear        = Int(r, "OriginalYear"),
            Genre               = Str(r, "Genre"),
            Composer            = Str(r, "Composer"),
            Arranger            = Str(r, "Arranger"),
            Lyricist            = Str(r, "Lyricist"),
            Conductor           = Str(r, "Conductor"),
            Label               = Str(r, "Label"),
            CatalogNumber       = Str(r, "CatalogNumber"),
            Isrc                = Str(r, "Isrc"),
            Comment             = Str(r, "Comment"),
            Rating              = Int(r, "Rating"),
            Bpm                 = Int(r, "Bpm"),
            IsCompilation       = Int(r, "IsCompilation") == 1,
            FormatLabel         = Str(r, "FormatLabel"),
            CodecName           = Str(r, "CodecName"),
            SampleRate          = Int(r, "SampleRate"),
            BitDepth            = Int(r, "BitDepth"),
            Bitrate             = Int(r, "Bitrate"),
            Channels            = Int(r, "Channels"),
            DurationSeconds     = Real(r, "DurationSeconds") ?? 0,
            IsLossless          = isLosslessInt.HasValue ? isLosslessInt.Value == 1 : null,
            IsVbr               = Int(r, "IsVbr") == 1,
            ReplayGainTrackGain = Str(r, "ReplayGainTrackGain"),
            ReplayGainAlbumGain = Str(r, "ReplayGainAlbumGain"),
            DynamicRange        = Str(r, "DynamicRange"),
            HasEmbeddedArt      = Int(r, "HasEmbeddedArt") == 1,
            EmbeddedArtCount    = Int(r, "EmbeddedArtCount") ?? 0,
            EmbeddedArtMime     = Str(r, "EmbeddedArtMime"),
            HasEmbeddedLyrics   = Int(r, "HasEmbeddedLyrics") == 1,
            HasSyncedLyrics     = Int(r, "HasSyncedLyrics") == 1,
            HasEmbeddedCueSheet = Int(r, "HasEmbeddedCueSheet") == 1,
        };

        return new TrackAsset
        {
            Id                     = r.GetInt64(r.GetOrdinal("Id")),
            SourcePath             = Str(r, "SourcePath") ?? string.Empty,
            FileSize               = r.GetInt64(r.GetOrdinal("FileSize")),
            FileCreatedAt          = Date(r, "FileCreatedAt") ?? default,
            FileModifiedAt         = Date(r, "FileModifiedAt") ?? default,
            PartialHash            = Str(r, "PartialHash"),
            FullHash               = Str(r, "FullHash"),
            MetadataExtracted      = Int(r, "MetadataExtracted") == 1,
            Metadata               = meta.IsEmpty ? null : meta,
            NormalizedArtist       = Str(r, "NormalizedArtist"),
            NormalizedAlbumArtist  = Str(r, "NormalizedAlbumArtist"),
            NormalizedGenre        = Str(r, "NormalizedGenre"),
            NormalizedLabel        = Str(r, "NormalizedLabel"),
            OutputPath             = Str(r, "OutputPath"),
            Status                 = Enum.TryParse<AssetStatus>(Str(r, "Status"), out var st) ? st : AssetStatus.Scanned,
            ErrorMessage           = Str(r, "ErrorMessage"),
            ProcessedAt            = Date(r, "ProcessedAt"),
            DuplicateGroupId       = Str(r, "DuplicateGroupId"),
            IsKeptInDuplicateGroup = Int(r, "IsKeptInDuplicateGroup") != 0,
        };
    }

    public void Dispose() => _connection.Dispose();
}
