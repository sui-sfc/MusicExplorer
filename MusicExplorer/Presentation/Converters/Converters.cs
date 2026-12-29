using System.Collections;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using MusicExplorer.Application;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Presentation.Converters;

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

public sealed class StatusToTextConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is AssetStatus s ? TrackAssetViewModel.StatusText(s) : string.Empty;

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
