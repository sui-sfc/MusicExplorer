using Newtonsoft.Json;

namespace MusicExplorer.Infrastructure;

/// <summary>アーティスト・ジャンル・レーベル名のカスタムマッピング設定（mappings.json）</summary>
public sealed class MappingConfig
{
    public static string DefaultPath => Path.Combine(AppPaths.DataDirectory, "mappings.json");

    /// <summary>アーティスト名マッピング: 元の名前 → 統一する名前</summary>
    public Dictionary<string, string> Artist { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>ジャンル名マッピング: 元の名前 → 統一する名前</summary>
    public Dictionary<string, string> Genre { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>レーベル名マッピング: 元の名前 → 統一する名前</summary>
    public Dictionary<string, string> Label { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    internal KeyValuePair<string, string>[] GetArtistByLength() => SortByKeyLength(Artist);
    internal KeyValuePair<string, string>[] GetGenreByLength()  => SortByKeyLength(Genre);
    internal KeyValuePair<string, string>[] GetLabelByLength()  => SortByKeyLength(Label);

    private static KeyValuePair<string, string>[] SortByKeyLength(Dictionary<string, string> map) =>
        map.Where(p => !string.IsNullOrWhiteSpace(p.Key)).OrderByDescending(p => p.Key.Length).ToArray();

    /// <summary>JSON を読み込む。構文エラーなどは例外になる。</summary>
    public static MappingConfig Load(string path)
    {
        var json = File.ReadAllText(path);
        var loaded = JsonConvert.DeserializeObject<MappingConfig>(json) ?? new MappingConfig();
        return new MappingConfig
        {
            Artist = new Dictionary<string, string>(loaded.Artist ?? [], StringComparer.OrdinalIgnoreCase),
            Genre  = new Dictionary<string, string>(loaded.Genre  ?? [], StringComparer.OrdinalIgnoreCase),
            Label  = new Dictionary<string, string>(loaded.Label  ?? [], StringComparer.OrdinalIgnoreCase),
        };
    }

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonConvert.SerializeObject(this, Formatting.Indented));
    }

    /// <summary>サンプルエントリ付きのデフォルト設定</summary>
    public static MappingConfig CreateDefault() => new()
    {
        Artist = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Miles Davis Sextet"] = "Miles Davis",
            ["Bill Evans Trio"]    = "Bill Evans",
        },
        Genre = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["J-POP"]     = "J-Pop",
            ["JPOP"]      = "J-Pop",
            ["Classical"] = "Classical",
        },
        Label = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Blue Note Records"] = "Blue Note",
        },
    };
}

/// <summary>
/// mappings.json を保持し、ファイルが更新されていたら自動で読み直す。
/// 読み込みに失敗した場合は直前の正常な設定を使い続け、LastError に理由を残す。
/// </summary>
public sealed class MappingConfigProvider
{
    private readonly string? _path;
    private MappingConfig _current;
    private DateTime _loadedStamp;
    private readonly object _lock = new();

    public MappingConfigProvider(string path)
    {
        _path = path;
        _current = new MappingConfig();
        if (!File.Exists(path))
        {
            try { MappingConfig.CreateDefault().Save(path); }
            catch (Exception ex) { LastError = $"mappings.json を作成できませんでした: {ex.Message}"; }
        }
        Reload();
    }

    private MappingConfigProvider(MappingConfig fixedConfig) => _current = fixedConfig;

    public static MappingConfigProvider Fixed(MappingConfig config) => new(config);

    public string? Path => _path;
    public string? LastError { get; private set; }

    public MappingConfig Current
    {
        get
        {
            lock (_lock)
            {
                if (_path != null && File.Exists(_path) && File.GetLastWriteTimeUtc(_path) != _loadedStamp)
                    Reload();
                return _current;
            }
        }
    }

    private void Reload()
    {
        if (_path == null || !File.Exists(_path)) return;
        try
        {
            _loadedStamp = File.GetLastWriteTimeUtc(_path);
            _current = MappingConfig.Load(_path);
            LastError = null;
        }
        catch (Exception ex)
        {
            LastError = $"mappings.json の読み込みに失敗しました（前回の設定を使用します）: {ex.Message}";
        }
    }
}
