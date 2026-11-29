using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;

namespace MusicExplorer.Application;

public enum RunPhase
{
    Preparing,
    Scanning,
    ReadingMetadata,
    Analyzing,
    Hashing,
    Transferring,
    Saving,
    Completed,
}

public sealed record OrganizeProgress(
    RunPhase Phase,
    int Total,
    int Done,
    string CurrentFile,
    string Message,
    long ProcessedBytes = 0)
{
    public double Percentage => Total > 0 ? Math.Clamp(100.0 * Done / Total, 0, 100) : 0;
}

/// <summary>中身が同一のファイル群（先頭が「残す」候補）</summary>
public sealed record DuplicateGroup(string GroupId, IReadOnlyList<TrackAsset> Files)
{
    public long FileSize => Files.Count > 0 ? Files[0].FileSize : 0;
    public long WastedBytes => FileSize * Math.Max(0, Files.Count - 1);
}

public sealed class OrganizeResult
{
    public string RunId { get; init; } = string.Empty;
    public OperationMode Mode { get; init; }
    public bool Cancelled { get; init; }
    public TimeSpan Elapsed { get; init; }

    public int TotalScanned { get; init; }
    public int TotalProcessed { get; init; }
    public int TotalSkipped { get; init; }
    public int TotalDuplicates { get; init; }
    public int TotalFiltered { get; init; }
    public int TotalErrors { get; init; }

    // オーディオマニア向け付属ファイル実績
    public int TransferredLyricsCount { get; init; }
    public int ExportedLyricsCount { get; init; }
    public int TransferredAlbumCompanionsCount { get; init; }
    public int ExportedCoverArtCount { get; init; }

    public IReadOnlyList<TrackAsset> Assets { get; init; } = [];
    public IReadOnlyList<LogEntry> Log { get; init; } = [];
    public ScanStatistics Statistics { get; init; } = new();
    public IReadOnlyList<DuplicateGroup> DuplicateGroups { get; init; } = [];
}

public interface IOrganizeUseCase
{
    Task<OrganizeResult> ExecuteAsync(
        AppSettings settings,
        IProgress<OrganizeProgress>? progress = null,
        IProgress<LogEntry>? log = null,
        CancellationToken cancellationToken = default);
}
