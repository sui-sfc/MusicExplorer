using System.Collections;
using System.Globalization;
using Avalonia.Data;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Explorer.Common.Mac;

/// <summary>ラジオボタン用。値（列挙型）の名前が ConverterParameter と同じなら true</summary>
public sealed class EnumToBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter as string;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Enum.Parse(targetType, (string)parameter!) : BindingOperations.DoNothing;
}

/// <summary>
/// bool / 数値（0 以外）/ 文字列（空でない）/ コレクション（要素あり）/ その他（null でない）を true にする（IsVisible 用）。
/// ConverterParameter=Invert で反転。
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool visible = value switch
        {
            bool b        => b,
            int i         => i != 0,
            long l        => l != 0,
            string s      => !string.IsNullOrWhiteSpace(s),
            ICollection c => c.Count > 0,
            null          => false,
            _             => true,
        };
        return string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase) ? !visible : visible;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class FileSizeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is long l ? ByteSize.Format(l) : value is int i ? ByteSize.Format(i) : string.Empty;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>ファイル一覧の行の背景（ライト／ダークのどちらでも読めるように半透明にする）</summary>
public sealed class StatusToBrushConverter : IValueConverter
{
    private static readonly IBrush Ok       = Brush.Parse("#2622C55E");
    private static readonly IBrush Partial  = Brush.Parse("#2BEAB308");
    private static readonly IBrush None     = Brush.Parse("#1A64748B");
    private static readonly IBrush Dup      = Brush.Parse("#2BF97316");
    private static readonly IBrush Done     = Brush.Parse("#3316A34A");
    private static readonly IBrush Skip     = Brush.Parse("#260EA5E9");
    private static readonly IBrush Filtered = Brush.Parse("#2264748B");
    private static readonly IBrush Err      = Brush.Parse("#2EEF4444");

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        AssetStatus.MetadataOk      => Ok,
        AssetStatus.PartialMetadata => Partial,
        AssetStatus.NoMetadata      => None,
        AssetStatus.Duplicate       => Dup,
        AssetStatus.Processed       => Done,
        AssetStatus.Skipped         => Skip,
        AssetStatus.Filtered        => Filtered,
        AssetStatus.Error           => Err,
        _ => Brushes.Transparent,
    };

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>ログの文字色。配色を切り替えたときは一覧を更新して色を引き直す</summary>
public sealed class LogLevelToBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => AppTheme.Brush(value switch
    {
        LogLevel.Debug   => "MutedBrush",
        LogLevel.Success => "SuccessTextBrush",
        LogLevel.Warning => "WarningTextBrush",
        LogLevel.Error   => "DangerTextBrush",
        _ => "HeadingBrush",
    });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
