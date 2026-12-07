using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MusicExplorer.Application;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Presentation.Converters;

public sealed class StatusToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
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

public sealed class StatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AssetStatus s ? TrackAssetViewModel.StatusText(s) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class LogLevelToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Debug   = B("#94A3B8");
    private static readonly SolidColorBrush Info    = B("#1E293B");
    private static readonly SolidColorBrush Success = B("#16A34A");
    private static readonly SolidColorBrush Warning = B("#D97706");
    private static readonly SolidColorBrush Error   = B("#EF4444");

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        LogLevel.Debug   => Debug,
        LogLevel.Success => Success,
        LogLevel.Warning => Warning,
        LogLevel.Error   => Error,
        _ => System.Windows.Application.Current?.TryFindResource("HeadingBrush") as Brush ?? Info,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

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

public sealed class QualityFilterDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AudioQualityFilter f ? OrganizeUseCase.QualityFilterLabel(f) : string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class QualityTierToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Dsd      = B("#D97706"); // ゴールド
    private static readonly SolidColorBrush HiRes    = B("#7C3AED"); // パープル
    private static readonly SolidColorBrush Lossless = B("#0F766E"); // ティール
    private static readonly SolidColorBrush Lossy    = B("#475569"); // スレート

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        AudioQualityTier.Dsd      => Dsd,
        AudioQualityTier.HiRes    => HiRes,
        AudioQualityTier.Lossless => Lossless,
        _ => Lossy,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class DeviceSyncStatusToBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Transferred = B("#2610B981"); // 転送済み: ミントグリーン（ライト/ダーク両対応）
    private static readonly SolidColorBrush NeedsUpdate = B("#2B7C3AED"); // タグ更新あり（要同期）: バイオレット
    private static readonly SolidColorBrush Duplicated  = B("#2BF59E0B"); // 複数ストレージ重複: アンバー
    private static readonly SolidColorBrush DeviceOnly  = B("#260EA5E9"); // プレイヤーのみ: スカイブルー

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        DeviceSyncStatus.Transferred              => Transferred,
        DeviceSyncStatus.NeedsUpdate              => NeedsUpdate,
        DeviceSyncStatus.DuplicatedAcrossStorages => Duplicated,
        DeviceSyncStatus.DeviceOnly               => DeviceOnly,
        _ => Brushes.Transparent,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class DeviceSyncStatusToBadgeBrushConverter : IValueConverter
{
    private static SolidColorBrush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        b.Freeze();
        return b;
    }

    private static readonly SolidColorBrush Transferred = B("#15803D"); // 緑
    private static readonly SolidColorBrush NeedsUpdate = B("#7C3AED"); // パープル（タグ更新あり）
    private static readonly SolidColorBrush Duplicated  = B("#D97706"); // アンバー
    private static readonly SolidColorBrush DeviceOnly  = B("#0284C7"); // ブルー
    private static readonly SolidColorBrush NotSent     = B("#94A3B8"); // グレー

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        DeviceSyncStatus.Transferred              => Transferred,
        DeviceSyncStatus.NeedsUpdate              => NeedsUpdate,
        DeviceSyncStatus.DuplicatedAcrossStorages => Duplicated,
        DeviceSyncStatus.DeviceOnly               => DeviceOnly,
        _ => NotSent,
    };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

public sealed class QualityDupGroupBackgroundConverter : IValueConverter
{
    private static readonly SolidColorBrush Alternate = CreateAlternate();
    private static SolidColorBrush CreateAlternate()
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString("#1664748B")!;
        b.Freeze();
        return b;
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Alternate : Brushes.Transparent;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        => throw new NotSupportedException();
}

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
