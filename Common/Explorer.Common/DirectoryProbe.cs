namespace Explorer.Common;

public static class DirectoryProbe
{
    /// <summary>書き込み可能か確認する（未作成フォルダは作成せず、存在する最も近い親フォルダで検証する）</summary>
    public static string? CheckWritable(string directory)
    {
        try
        {
            var probeDir = Path.GetFullPath(directory);
            while (!Directory.Exists(probeDir))
            {
                var parent = Path.GetDirectoryName(probeDir);
                if (string.IsNullOrEmpty(parent) || string.Equals(parent, probeDir, StringComparison.OrdinalIgnoreCase))
                    return $"保存先のドライブまたは親フォルダが見つかりません: {directory}";
                probeDir = parent;
            }
            var probe = Path.Combine(probeDir, $".explorer_write_test_{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return null;
        }
        catch (Exception ex)
        {
            return $"フォルダに書き込めません: {directory}（{ex.Message}）";
        }
    }
}
