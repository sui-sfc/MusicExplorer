using System.Text;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class FileOperationTests
{
    [Fact]
    public async Task FileOperator_NeverOverwrites_AndSkipsIdenticalContent()
    {
        using var tmp = new TempDir();
        var src1 = tmp.Combine("src1.flac");
        var src2 = tmp.Combine("src2.flac");
        var dst  = tmp.Combine("out", "track.flac");
        File.WriteAllText(src1, "same-audio-content");
        File.WriteAllText(src2, "different-audio-content");

        var op = new FileOperator();

        var r1 = await op.CopyAsync(src1, dst, verify: true);
        Assert.Equal(FileOpOutcome.Done, r1.Outcome);
        Assert.Equal(dst, r1.Path);

        // 同一内容はスキップ
        var r2 = await op.CopyAsync(src1, dst, verify: true);
        Assert.Equal(FileOpOutcome.AlreadyExists, r2.Outcome);

        // 内容が違う場合は _001 連番
        var r3 = await op.CopyAsync(src2, dst, verify: true);
        Assert.Equal(FileOpOutcome.Done, r3.Outcome);
        Assert.Equal(tmp.Combine("out", "track_001.flac"), r3.Path);
    }

    [Fact]
    public async Task FileOperator_WriteNewFile_SkipsWhenExistsAndVerifiesHash()
    {
        using var tmp = new TempDir();
        var cover = tmp.Combine("album", "cover.jpg");
        var op = new FileOperator();

        var r1 = await op.WriteNewFileAsync(AudioTestFactory.MinimalJpeg, cover, verify: true, skipIfDestinationExists: true);
        Assert.Equal(FileOpOutcome.Done, r1.Outcome);
        Assert.Equal(AudioTestFactory.MinimalJpeg, File.ReadAllBytes(cover));

        // 既に存在する場合は上書きしない
        var r2 = await op.WriteNewFileAsync(AudioTestFactory.MinimalPng, cover, verify: true, skipIfDestinationExists: true);
        Assert.Equal(FileOpOutcome.AlreadyExists, r2.Outcome);
        Assert.Equal(AudioTestFactory.MinimalJpeg, File.ReadAllBytes(cover));
    }

    [Fact]
    public async Task DuplicateDetector_PrioritizesTrackWithLyricsSidecarAndCleanName()
    {
        using var tmp = new TempDir();
        var dirA = tmp.Combine("backup");
        var dirB = tmp.Combine("album");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var bytes = Encoding.UTF8.GetBytes("identical-lossless-bytes-" + new string('A', 200));
        var p1 = Path.Combine(dirA, "01_Track (1).flac");
        var p2 = Path.Combine(dirB, "01_Track.flac");
        File.WriteAllBytes(p1, bytes);
        File.WriteAllBytes(p2, bytes);

        var a1 = new TrackAsset { SourcePath = p1, FileSize = bytes.Length };
        var a2 = new TrackAsset
        {
            SourcePath = p2,
            FileSize = bytes.Length,
            TrackSidecars = [new CompanionFile(Path.Combine(dirB, "01_Track.lrc"), CompanionKind.Lyrics, true)],
        };

        var detector = new DuplicateDetector();
        await detector.DetectDuplicatesAsync([a1, a2]);

        Assert.NotNull(a1.DuplicateGroupId);
        Assert.Equal(a1.DuplicateGroupId, a2.DuplicateGroupId);
        Assert.True(a2.IsKeptInDuplicateGroup);
        Assert.False(a1.IsKeptInDuplicateGroup);
        Assert.Equal(AssetStatus.Duplicate, a1.Status);
    }

    [Fact]
    public async Task FileOperator_FastMove_MovesFileAndHandlesCollisions()
    {
        using var tmp = new TempDir();
        var src1 = tmp.Combine("src1.flac");
        var src2 = tmp.Combine("src2.flac");
        var src3 = tmp.Combine("src3.flac");
        var dst  = tmp.Combine("out", "track.flac");
        File.WriteAllText(src1, "same-audio-content");
        File.WriteAllText(src2, "same-audio-content");
        File.WriteAllText(src3, "different-audio-content");

        var op = new FileOperator();

        var r1 = await op.MoveAsync(src1, dst, verify: false, fastCrossVolume: true);
        Assert.Equal(FileOpOutcome.Done, r1.Outcome);
        Assert.Equal(dst, r1.Path);
        Assert.False(File.Exists(src1));
        Assert.True(File.Exists(dst));

        // 同一内容はスキップして元を残す
        var r2 = await op.MoveAsync(src2, dst, verify: false, fastCrossVolume: true);
        Assert.Equal(FileOpOutcome.AlreadyExists, r2.Outcome);
        Assert.True(File.Exists(src2));

        // 内容が違う場合は _001 連番で移動
        var r3 = await op.MoveAsync(src3, dst, verify: false, fastCrossVolume: true);
        Assert.Equal(FileOpOutcome.Done, r3.Outcome);
        Assert.Equal(tmp.Combine("out", "track_001.flac"), r3.Path);
        Assert.False(File.Exists(src3));
        Assert.True(File.Exists(r3.Path));
    }
}
