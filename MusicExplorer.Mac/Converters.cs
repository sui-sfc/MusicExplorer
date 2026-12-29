using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using MusicExplorer.Application;
using MusicExplorer.Domain.Enums;
using MusicExplorer.Presentation.ViewModels;

namespace MusicExplorer.Mac;

/// <summary>画面で使う変換（色の値は Windows 版の Presentation/Converters と同じ）</summary>
public static class Converters
{
    /// <summary>値の名前が ConverterParameter と同じか（列挙値ごとにスタイルを切り替える用）</summary>
    public static readonly IValueConverter Is = new IsConverter();

    public static readonly IValueConverter ModeDisplay = new FuncValueConverter<OperationMode, string>(m => m switch
    {
        OperationMode.DryRun => "DRY_RUN（確認だけ・変更しない）",
        OperationMode.Copy   => "COPY（コピー・元は残す）",
        OperationMode.Move   => "MOVE（移動・元から消える）",
        _ => m.ToString(),
    });

    public static readonly IValueConverter StatusToText =
        new FuncValueConverter<AssetStatus, string>(TrackAssetViewModel.StatusText);

    public static readonly IValueConverter QualityFilterDisplay =
        new FuncValueConverter<AudioQualityFilter, string>(f => OrganizeUseCase.QualityFilterLabel(f));

    public static readonly IValueConverter QualityTierToBrush = Map<AudioQualityTier>(t => t switch
    {
        AudioQualityTier.Dsd      => "#D97706",
        AudioQualityTier.HiRes    => "#7C3AED",
        AudioQualityTier.Lossless => "#0F766E",
        _ => "#475569",
    });

    /// <summary>行の背景</summary>
    public static readonly IValueConverter DeviceSyncToBrush = Map<DeviceSyncStatus>(s => s switch
    {
        DeviceSyncStatus.Transferred              => "#2610B981",
        DeviceSyncStatus.NeedsUpdate              => "#2B7C3AED",
        DeviceSyncStatus.DuplicatedAcrossStorages => "#2BF59E0B",
        DeviceSyncStatus.DeviceOnly               => "#260EA5E9",
        _ => null,
    });

    /// <summary>バッジの背景</summary>
    public static readonly IValueConverter DeviceSyncToBadge = Map<DeviceSyncStatus>(s => s switch
    {
        DeviceSyncStatus.Transferred              => "#15803D",
        DeviceSyncStatus.NeedsUpdate              => "#7C3AED",
        DeviceSyncStatus.DuplicatedAcrossStorages => "#D97706",
        DeviceSyncStatus.DeviceOnly               => "#0284C7",
        _ => "#94A3B8",
    });

    public static readonly IValueConverter QualityDupGroupBg = Map<bool>(alternate => alternate ? "#1664748B" : null);

    private static IImmutableSolidColorBrush Brush(string hex) => new ImmutableSolidColorBrush(Color.Parse(hex));

    private static IValueConverter Map<T>(Func<T, string?> hexOf) where T : notnull
    {
        var cache = new Dictionary<string, IBrush>();
        return new FuncValueConverter<T, IBrush>(v =>
        {
            if (v is null || hexOf(v) is not { } hex) return Brushes.Transparent;
            return cache.TryGetValue(hex, out var b) ? b : cache[hex] = Brush(hex);
        });
    }

    private sealed class IsConverter : IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            value?.ToString() == parameter?.ToString();

        public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
