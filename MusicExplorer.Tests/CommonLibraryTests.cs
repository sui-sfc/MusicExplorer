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
}
