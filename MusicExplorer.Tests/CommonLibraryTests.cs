using MusicExplorer.Infrastructure;

namespace MusicExplorer.Tests;

/// <summary>共通ライブラリ（Common/）が、両アプリの保存済みデータや安全性の前提を崩していないことを確かめる</summary>
public class CommonLibraryTests
{
    [Fact]
    public void IsSameOrUnder_WorksForDriveRoot()
    {
        var root = Path.GetPathRoot(Path.GetFullPath("."))!;
        Assert.True(PathUtil.IsSameOrUnder(Path.Combine(root, "a", "b"), root));
        Assert.False(PathUtil.IsSameOrUnder(root, Path.Combine(root, "a")));
        Assert.False(PathUtil.IsSameOrUnder(Path.Combine(root, "ab"), Path.Combine(root, "a")));
    }

    [Fact]
    public void CheckWritable_DoesNotCreateFolder()
    {
        var parent = Directory.CreateTempSubdirectory("probe_").FullName;
        try
        {
            var target = Path.Combine(parent, "x", "y");
            Assert.Null(DirectoryProbe.CheckWritable(target));
            Assert.Empty(Directory.EnumerateFileSystemEntries(parent));
        }
        finally { Directory.Delete(parent, recursive: true); }
    }

    /// <summary>名前が DB に保存されるので、変えると過去の実行の「元に戻す」が誤った操作になる</summary>
    [Fact]
    public void OperationKind_KeepsSavedNames() =>
        Assert.Equal(["Copy", "Move", "Trash", "Create", "CopySourceRemoved"], Enum.GetNames<OperationKind>());

    [Fact]
    public void AppPaths_KeepsNamesOfExistingData()
    {
        Assert.Equal("MUSICEXPLORER_DATA_DIR", AppPaths.DataDirEnvironmentVariable);
        Assert.Equal("music_explorer.db", Path.GetFileName(AppPaths.AssetDatabase));
        Assert.Equal("stats_history.db", Path.GetFileName(AppPaths.HistoryDatabase));
    }

    private sealed class FakeHistory : IRunHistory
    {
        public int Marked { get; private set; }
        public void MarkUndone(string runId, DateTime at) => Marked++;
    }

    /// <summary>一部だけ失敗した取り消しは「済み」にせず、失敗した分だけをやり直せる</summary>
    [Fact]
    public async Task Undo_PartialFailure_CanBeRetried()
    {
        var root = Directory.CreateTempSubdirectory("undo_").FullName;
        try
        {
            string P(string name) => Path.Combine(root, name);
            File.WriteAllText(P("moved1"), "1");
            File.WriteAllText(P("moved2"), "2");
            File.WriteAllText(P("blocked"), "元のフォルダを作れなくするファイル");
            using var journal = new OperationJournal(P("journal.db"));
            journal.Record("run", OperationKind.Move, P("orig1"), P("moved1"), null, 1);
            journal.Record("run", OperationKind.Move, Path.Combine(P("blocked"), "orig2"), P("moved2"), null, 1);
            var history = new FakeHistory();
            var undo = new UndoService(journal, history);

            var first = await undo.UndoAsync("run", null);
            Assert.Equal((1, 0, 1), (first.Restored, first.Skipped, first.Failed));
            Assert.Equal(0, history.Marked);
            Assert.Equal(P("moved2"), Assert.Single(journal.GetOperations("run")).Destination);

            File.Delete(P("blocked"));
            var second = await undo.UndoAsync("run", null);
            Assert.Equal((1, 0, 0), (second.Restored, second.Skipped, second.Failed));
            Assert.Equal(1, history.Marked);
            Assert.Equal("2", File.ReadAllText(Path.Combine(P("blocked"), "orig2")));
        }
        finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, recursive: true); }
    }

    /// <summary>元を消せなければコピーを片付け、元が見つからなければ残ったコピーを消さない</summary>
    [Fact]
    public void DeleteMovedSource_NeverLosesTheOnlyCopy()
    {
        var root = Directory.CreateTempSubdirectory("move_").FullName;
        try
        {
            var src = Path.Combine(root, "src");
            var copy = Path.Combine(root, "copy");
            File.WriteAllText(src, "x");
            File.WriteAllText(copy, "x");
            Action<string> fail = _ => throw new UnauthorizedAccessException();

            Assert.Throws<IOException>(() => FileOperator.DeleteMovedSource(src, copy, fail));
            Assert.True(File.Exists(src));
            Assert.False(File.Exists(copy));

            File.Move(src, copy);
            FileOperator.DeleteMovedSource(src, copy, fail);
            Assert.True(File.Exists(copy));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void DiskSpace_StopsOnlyWhenNewDataDoesNotFit()
    {
        var root = Directory.CreateTempSubdirectory("space_").FullName;
        try
        {
            var src = Path.Combine(root, "in", "a.bin");
            var dest = Path.Combine(root, "out", "a.bin");
            PlannedTransfer Plan(bool move) => new(src, dest, 10, move);

            Assert.Throws<InsufficientSpaceException>(() => DiskSpace.EnsureEnough([Plan(false)], _ => 9));
            DiskSpace.EnsureEnough([Plan(false)], _ => 10);
            DiskSpace.EnsureEnough([Plan(false)], _ => null);   // 分からないときは止めない
            DiskSpace.EnsureEnough([Plan(true)], _ => 0);       // 同じドライブ内の移動は容量を使わない

            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.WriteAllBytes(dest, new byte[10]);             // 前回コピー済み（再実行ではスキップされる）
            DiskSpace.EnsureEnough([Plan(false)], _ => 0);

            Assert.True(DiskSpace.GetFreeBytes(Path.Combine(root, "未作成", "x")) > 0);
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
