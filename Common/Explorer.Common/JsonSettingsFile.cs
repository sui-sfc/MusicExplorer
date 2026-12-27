using System.Diagnostics;
using Newtonsoft.Json;

namespace Explorer.Common;

/// <summary>設定を JSON ファイルに読み書きする</summary>
public static class JsonSettingsFile
{
    /// <summary>読み込む。ファイルがなければ既定値、壊れていれば .bak に退避して既定値を返す</summary>
    public static T Load<T>(string path) where T : new()
    {
        try
        {
            if (File.Exists(path))
                return JsonConvert.DeserializeObject<T>(File.ReadAllText(path)) ?? new T();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"{path} を読み込めません: {ex.Message}");
            try { File.Copy(path, path + ".bak", overwrite: true); } catch { }
        }
        return new T();
    }

    /// <summary>一時ファイルに書いてから置き換える（書き込み途中で落ちても壊れない）</summary>
    public static bool Save<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonConvert.SerializeObject(value, Formatting.Indented));
            File.Move(tmp, path, overwrite: true);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"{path} を保存できません: {ex.Message}");
            return false;
        }
    }
}
