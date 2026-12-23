using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Explorer.Common.Wpf;

public sealed class OperationModeDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        OperationMode.DryRun => "DRY_RUN（確認だけ・変更しない）",
        OperationMode.Copy   => "COPY（コピー・元は残す）",
        OperationMode.Move   => "MOVE（移動・元から消える）",
        _ => value?.ToString() ?? string.Empty,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>
/// bool / 数値（0 以外）/ 文字列（空でない）/ コレクション（要素あり）/ その他（null でない）を Visible にする。
/// ConverterParameter=Invert で反転。
/// </summary>
public sealed class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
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
        if (string.Equals(parameter as string, "Invert", StringComparison.OrdinalIgnoreCase)) visible = !visible;
        return visible ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class FileSizeConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is long l ? Format(l) : value is int i ? Format(i) : string.Empty;

    public static string Format(long bytes) => bytes switch
    {
        >= 1L << 40 => $"{bytes / (double)(1L << 40):F2} TB",
        >= 1L << 30 => $"{bytes / (double)(1L << 30):F2} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):F1} MB",
        >= 1L << 10 => $"{bytes / 1024.0:F0} KB",
        _ => $"{bytes} B",
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>ファイル一覧の行の背景（ライト／ダークのどちらでも読めるように半透明にする）</summary>
public sealed class StatusToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Ok       = B("#2622C55E");
    private static readonly SolidColorBrush Partial  = B("#2BEAB308");
    private static readonly SolidColorBrush None     = B("#1A64748B");
    private static readonly SolidColorBrush Dup      = B("#2BF97316");
    private static readonly SolidColorBrush Done     = B("#3316A34A");
    private static readonly SolidColorBrush Skip     = B("#260EA5E9");
    private static readonly SolidColorBrush Filtered = B("#2264748B");
    private static readonly SolidColorBrush Err      = B("#2EEF4444");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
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

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

/// <summary>ログの文字色。配色を切り替えたときは一覧を更新して色を引き直す</summary>
public sealed class LogLevelToBrushConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var key = value switch
        {
            LogLevel.Debug   => "MutedBrush",
            LogLevel.Success => "SuccessTextBrush",
            LogLevel.Warning => "WarningTextBrush",
            LogLevel.Error   => "DangerTextBrush",
            _ => "HeadingBrush",
        };
        return Application.Current?.TryFindResource(key) as Brush ?? SystemColors.ControlTextBrush;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
