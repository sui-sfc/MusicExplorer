using MusicExplorer.Application;
using MusicExplorer.Domain.Entities;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

public sealed class FileAccessGateTests
{
    private static async Task<bool> Completes(Task task, int seconds) =>
        await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(seconds))) == task;

    [Fact]
    public async Task Lock_SameFileWaits_DifferentFileRunsInParallel()
    {
        var gate = new FileAccessGate();
        using var tmp = new TempDir();
        var a = tmp.Combine("a.flac");
        var b = tmp.Combine("b.flac");

        // 別の処理の流れが保持している状態を作る（同じ流れから始めた処理は「同じ操作の続き」として待たない仕様）
        var heldA = await Task.Run(async () => await gate.LockAsync(a));

        // 別のファイルはすぐ取れる
        var lockB = gate.LockAsync(b).AsTask();
        Assert.True(await Completes(lockB, 2));
        (await lockB).Dispose();

        // 同じファイルは解放されるまで待つ
        var lockA2 = Task.Run(async () => await gate.LockAsync(a));
        await Task.Delay(150);
        Assert.False(lockA2.IsCompleted);
        Assert.True(gate.IsLocked(a));

        heldA.Dispose();
        Assert.True(await Completes(lockA2, 2));
        (await lockA2).Dispose();
        Assert.False(gate.IsLocked(a));
    }

    [Fact]
    public async Task Lock_NestedInSameFlow_DoesNotDeadlock()
    {
        var gate = new FileAccessGate();
        using var tmp = new TempDir();
        var a = tmp.Combine("a.flac");

        var work = Task.Run(async () =>
        {
            using var outer = await gate.LockAsync(a);
            using var inner = await gate.LockAsync(a);     // 同じ流れの中での再ロック（コピー → 検証のハッシュ計算など）
            using var innerSync = gate.Lock(a);
            await Task.Yield();
        });
        Assert.True(await Completes(work, 3));
        Assert.False(gate.IsLocked(a));
    }

    [Fact]
    public async Task TryLock_FailsWhileAnotherFlowHoldsTheFile()
    {
        var gate = new FileAccessGate();
        using var tmp = new TempDir();
        var a = tmp.Combine("a.flac");

        var held = await Task.Run(() => gate.Lock(a)); // 別の流れが保持
        Assert.False(gate.TryLock([a], out _));
        held.Dispose();
        Assert.True(gate.TryLock([a], out var h));
        h.Dispose();
    }

    [Fact]
    public void Reserve_OnlyBlocksRelocationOrDoubleWriteOfSameFiles()
    {
        var gate = new FileAccessGate();
        using var tmp = new TempDir();
        var lib = tmp.Combine("lib");
        var song1 = Path.Combine(lib, "Artist", "Album", "01.flac");
        var song2 = Path.Combine(lib, "Artist", "Album", "02.flac");
        var other = tmp.Combine("other", "x.flac");

        using var transfer = gate.Reserve("プレイヤーへの転送", FileAccessKind.Read, [song1]);

        // 転送中の曲のタグ書き込み（読む + 書く）は並行してよい
        using (gate.Reserve("タグの書き込み", FileAccessKind.Write, [song1])) { }

        // 転送と重ならないフォルダの MOVE は実行できる
        using (gate.Reserve("整理（移動）", FileAccessKind.Relocate, null, [Path.GetDirectoryName(other)])) { }

        // 転送中の曲を含むフォルダの MOVE は止める（理由に転送の名前とファイルが入る）
        var ex = Assert.Throws<FileReservationConflictException>(() =>
            gate.Reserve("整理（移動）", FileAccessKind.Relocate, null, [lib]));
        Assert.Contains("プレイヤーへの転送", ex.Message);
        Assert.Equal(PathUtil.NormalizeDirectory(song1), ex.Conflicts[0].Path);

        // 転送していない曲だけを移動するのは実行できる
        using (gate.Reserve("ごみ箱へ移動", FileAccessKind.Relocate, [song2])) { }

        // 2 つの書き込みが同じ曲に重なる場合は止める
        using (gate.Reserve("タグの書き込み", FileAccessKind.Write, [song2]))
        {
            Assert.Throws<FileReservationConflictException>(() =>
                gate.Reserve("ReplayGain の書き込み", FileAccessKind.Write, [song2]));
        }

        // 転送が終われば MOVE できる
        transfer.Dispose();
        using (gate.Reserve("整理（移動）", FileAccessKind.Relocate, null, [lib])) { }
    }

    [Fact]
    public void Reserve_DeviceKeysDoNotCollideWithPcPaths()
    {
        var gate = new FileAccessGate();
        using var tmp = new TempDir();
        var pc = tmp.Combine("Music", "01.flac");
        using var pull = gate.Reserve("プレイヤーからの移動", FileAccessKind.Relocate,
            [FileAccessGate.DeviceKey("sd", @"\SD card\Music\01.flac")]);

        using (gate.Reserve("プレイヤーへの転送", FileAccessKind.Read, [pc])) { }
        Assert.Throws<FileReservationConflictException>(() =>
            gate.Reserve("タグ更新の同期", FileAccessKind.Relocate, [FileAccessGate.DeviceKey("SD", @"\SD card\Music\01.flac")]));
    }

    [Fact]
    public async Task TagWrite_WaitsOnlyWhileTheSameFileIsLocked()
    {
        using var tmp = new TempDir();
        var wav = AudioTestFactory.CreateTaggedWav(tmp.Combine("lib", "01 - Song.wav"),
            title: "Old", artist: "A", albumArtist: "A", album: "Al", year: 2024, sampleSeed: 7);
        var writer = new AtlTagWriter();

        // 転送などがこのファイルを使っている間は書き込みが待つ
        var held = await Task.Run(() => FileAccessGate.Shared.Lock(wav));
        var write = Task.Run(() => writer.ApplyPatch(wav, new TagPatch { Title = "New" }, onlyFillEmpty: false));
        await Task.Delay(200);
        Assert.False(write.IsCompleted);

        held.Dispose();
        Assert.True(await Completes(write, 10));
        Assert.True(await write);
        Assert.Equal("New", writer.ReadSnapshot(wav).Title);
    }

    [Fact]
    public async Task OrganizeMove_IsRefusedWhileTransferReservesFilesInInput_ButCopyRuns()
    {
        using var tmp = new TempDir();
        var input = tmp.Combine("in");
        var wav = AudioTestFactory.CreateTaggedWav(Path.Combine(input, "A", "Al", "01.wav"),
            title: "S", artist: "A", albumArtist: "A", album: "Al", year: 2024, sampleSeed: 8);

        var (useCase, assets, journal, history, _) = AudioTestFactory.CreatePipeline(tmp);
        using var _1 = assets; using var _2 = journal; using var _3 = history;

        using (FileAccessGate.Shared.Reserve("プレイヤーへの転送", FileAccessKind.Read, [wav]))
        {
            await Assert.ThrowsAsync<FileReservationConflictException>(() => useCase.ExecuteAsync(new AppSettings
            {
                InputDirectory = input, OutputDirectory = tmp.Combine("out_move"), Mode = OperationMode.Move,
            }));
            Assert.True(File.Exists(wav));

            // 読むだけの COPY は転送と並行して実行できる
            var copy = await useCase.ExecuteAsync(new AppSettings
            {
                InputDirectory = input, OutputDirectory = tmp.Combine("out_copy"), Mode = OperationMode.Copy,
            });
            Assert.Equal(1, copy.TotalProcessed);
        }
    }
}
