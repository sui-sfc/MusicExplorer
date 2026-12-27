namespace Explorer.Common.Wpf;

/// <summary>棒グラフの1本</summary>
public sealed class BarItem
{
    public string Label   { get; init; } = string.Empty;
    public int    Value   { get; init; }
    /// <summary>最大値に対する比率（0.0〜1.0）。バーの長さに使う</summary>
    public double Ratio   { get; init; }
    public string Tooltip { get; init; } = string.Empty;

    public static IReadOnlyList<BarItem> Build(IEnumerable<(string Label, int Count)> items, int? totalOverride = null, string unit = "件")
    {
        var list = items.ToList();
        int max = list.Count > 0 ? Math.Max(1, list.Max(x => x.Count)) : 1;
        int total = totalOverride is > 0 ? totalOverride.Value : Math.Max(1, list.Sum(x => x.Count));
        return list.Select(x => new BarItem
        {
            Label   = x.Label,
            Value   = x.Count,
            Ratio   = (double)x.Count / max,
            Tooltip = $"{x.Label}: {x.Count:N0} {unit}（{100.0 * x.Count / total:F1}%）",
        }).ToList();
    }
}
