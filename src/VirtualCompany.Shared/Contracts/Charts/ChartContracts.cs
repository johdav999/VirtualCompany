namespace VirtualCompany.Shared.Charts;

/// <summary>Portable chart data. Rendering options and executable JavaScript are deliberately excluded.</summary>
public sealed record ChartDefinition(string Key, string Title, string Kind, IReadOnlyList<ChartSeries> Series,
    string? XAxisLabel = null, string? YAxisLabel = null, string? Unit = null, string? Currency = null,
    string Stacking = "none", string Orientation = "vertical", string? Description = null,
    string Version = "1.0");

public sealed record ChartSeries(string Key, string Name, IReadOnlyList<ChartPoint> Points);

/// <summary>Value is the vertical/value coordinate; X is required for scatter points. Null means unavailable, never zero.</summary>
public sealed record ChartPoint(string Key, string Label, decimal? Value, decimal? X = null,
    ChartValueReference? ValueSource = null, ChartValueReference? XSource = null, bool IsTotal = false);

/// <summary>Links a chart coordinate to an exact retained table cell. Multiplier supports an explicit display-sign reversal.</summary>
public sealed record ChartValueReference(string SectionKey, string RowKey, string ColumnKey, int Multiplier = 1);

public static class ChartKinds
{
    public const string Bar = "bar";
    public const string Pie = "pie";
    public const string Scatter = "scatter";
    public const string Waterfall = "waterfall";
}

public static class ChartStacking
{
    public const string None = "none";
    public const string Normal = "normal";
    public const string Percent = "percent";
}
