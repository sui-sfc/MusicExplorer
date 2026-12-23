using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

namespace MusicExplorer.Tests;

/// <summary>
/// 画面（XAML）の書き間違いは Linux ではビルドが通ってしまい、Windows で起動した瞬間に落ちる。
/// その代表であるアイコン名（WPF UI の SymbolRegular）とボタンの見た目（ControlAppearance）を実在する値と照らし合わせる。
/// </summary>
public partial class XamlResourceTests
{
    [GeneratedRegex(@"(?:Symbol=""|\{ui:SymbolIcon\s+(?:Symbol=)?)(?<name>[A-Za-z][A-Za-z0-9]*)")]
    private static partial Regex SymbolUsage();

    [GeneratedRegex(@"SymbolRegular\.(?<name>[A-Za-z][A-Za-z0-9]*)")]
    private static partial Regex SymbolInCode();

    [GeneratedRegex(@"\bAppearance=""(?<name>[A-Za-z]+)""")]
    private static partial Regex AppearanceUsage();

    [GeneratedRegex(@"<PackageReference\s+Include=""WPF-UI""\s+Version=""(?<v>[^""]+)""")]
    private static partial Regex WpfUiVersion();

    [Fact]
    public void Xaml_UsesOnlyExistingWpfUiSymbolsAndAppearances()
    {
        var root = RepoRoot();
        var appDir = Path.Combine(root, "MusicExplorer");
        var version = WpfUiVersion().Match(File.ReadAllText(Path.Combine(appDir, "MusicExplorer.csproj"))).Groups["v"].Value;
        var dll = WpfUiAssembly(version);

        var symbols = EnumNames(dll, "SymbolRegular");
        var appearances = EnumNames(dll, "ControlAppearance");
        Assert.NotEmpty(symbols);

        var problems = new List<string>();
        foreach (var file in Directory.EnumerateFiles(appDir, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                                 && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                                 && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(file);
            var isXaml = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
            var symbolMatches = isXaml ? SymbolUsage().Matches(text) : SymbolInCode().Matches(text);
            foreach (Match m in symbolMatches)
            {
                var name = m.Groups["name"].Value;
                if (name is "Binding" or "StaticResource" or "DynamicResource") continue;
                if (!symbols.Contains(name)) problems.Add($"{Path.GetRelativePath(root, file)}: アイコン {name} は WPF UI {version} にありません");
            }
            if (!isXaml) continue;
            foreach (Match m in AppearanceUsage().Matches(text))
            {
                var name = m.Groups["name"].Value;
                if (!appearances.Contains(name)) problems.Add($"{Path.GetRelativePath(root, file)}: Appearance {name} は WPF UI {version} にありません");
            }
        }
        Assert.True(problems.Count == 0, string.Join(Environment.NewLine, problems));
    }

    [GeneratedRegex(@"<Style\s+TargetType=""(?<type>\w+)""\s+BasedOn=""\{StaticResource \{x:Type \k<type>\}\}""")]
    private static partial Regex SelfBasedStyle();

    /// <summary>App.xaml で自分自身の型を BasedOn にすると、WPF UI ではなく標準の見た目になり、ダークテーマで文字が読めなくなる</summary>
    [Fact]
    public void AppStyles_AreBasedOnNamedWpfUiStyles()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "MusicExplorer", "App.xaml"));
        Assert.Empty(SelfBasedStyle().Matches(text).Select(m => m.Value));
    }

    [GeneratedRegex(@"<(?<tag>(?:ui:)?TextBox|ComboBox|DatePicker|Slider|ListBox|DataGrid|ProgressBar|CheckBox|Button|ui:Button)(?=[\s/>])(?:\s+[\w.:]+=""[^""]*"")*\s*/?>")]
    private static partial Regex ControlTag();

    [GeneratedRegex(@"\sContent=""(?:\{|[^""]{2})")]
    private static partial Regex TextContent();

    [GeneratedRegex(@"FontSize=""(?<size>[\d.]+)""")]
    private static partial Regex FontSizeUsage();

    /// <summary>見出しの付いていない入力欄や記号だけのボタンは、読み上げソフトで何の部品か分からない</summary>
    [Fact]
    public void Xaml_ControlsHaveAccessibleNames_AndTextIsNotTooSmall()
    {
        var file = Directory.EnumerateFiles(RepoRoot(), "MainWindow.xaml", SearchOption.AllDirectories).Single();
        var text = File.ReadAllText(file);
        var unnamed = ControlTag().Matches(text)
            .Where(m => !m.Value.Contains("AutomationProperties.Name=", StringComparison.Ordinal)
                        && !(m.Groups["tag"].Value is "Button" or "ui:Button" or "CheckBox" && TextContent().IsMatch(m.Value)))
            .Select(m => m.Value);
        Assert.Empty(unnamed);

        Assert.DoesNotContain(FontSizeUsage().Matches(text),
            m => double.Parse(m.Groups["size"].Value, System.Globalization.CultureInfo.InvariantCulture) < 11);
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (dir.EnumerateFiles("*.sln").Any()) return dir.FullName;
        throw new DirectoryNotFoundException("リポジトリのルート（.sln のあるフォルダ）が見つかりません。");
    }

    private static string WpfUiAssembly(string version)
    {
        var packages = typeof(XamlResourceTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "NuGetPackageRoot")?.Value;
        Assert.False(string.IsNullOrEmpty(packages), "NuGet のパッケージフォルダがわかりません");
        var lib = Path.Combine(packages!, "wpf-ui", version, "lib");
        Assert.True(Directory.Exists(lib),
            $"WPF UI {version} が見つかりません。アプリの WPF-UI の版を変えたら、テストプロジェクトの PackageDownload の版も合わせてください: {lib}");
        return Directory.EnumerateFiles(lib, "Wpf.Ui.dll", SearchOption.AllDirectories)
            .OrderByDescending(p => p.Contains("net8.0", StringComparison.Ordinal))
            .First();
    }

    /// <summary>アセンブリを読み込まずに、列挙型の値の名前を取り出す</summary>
    private static HashSet<string> EnumNames(string assemblyPath, string typeName)
    {
        using var stream = File.OpenRead(assemblyPath);
        using var pe = new PEReader(stream);
        var md = pe.GetMetadataReader();
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var handle in md.TypeDefinitions)
        {
            var type = md.GetTypeDefinition(handle);
            if (md.GetString(type.Name) != typeName) continue;
            foreach (var f in type.GetFields())
            {
                var name = md.GetString(md.GetFieldDefinition(f).Name);
                if (name != "value__") names.Add(name);
            }
        }
        return names;
    }
}
