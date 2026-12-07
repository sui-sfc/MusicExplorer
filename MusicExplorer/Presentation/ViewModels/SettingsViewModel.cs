using System.Windows.Input;
using MusicExplorer.Infrastructure;

namespace MusicExplorer.Presentation.ViewModels;

/// <summary>「設定」タブの ViewModel（確認・警告ダイアログの個別設定とプリセット管理）</summary>
public sealed class SettingsViewModel : ViewModelBase
{
    private readonly UserPreferences _preferences;
    private string _statusText = "変更は即座に保存されます。";

    public SettingsViewModel(UserPreferences preferences)
    {
        _preferences = preferences;

        EnableAllWarningsCommand = new RelayCommand(EnableAllWarnings);
        MinimizeWarningsCommand  = new RelayCommand(MinimizeWarnings);
        ResetWarningsCommand     = new RelayCommand(ResetWarnings);
    }

    public ICommand EnableAllWarningsCommand { get; }
    public ICommand MinimizeWarningsCommand { get; }
    public ICommand ResetWarningsCommand { get; }

    public string StatusText
    {
        get => _statusText;
        private set => SetField(ref _statusText, value);
    }

    public string PreferencesPath => UserPreferences.DefaultPath;

    public bool ConfirmBeforePlayerTransfer
    {
        get => _preferences.ConfirmBeforePlayerTransfer;
        set => SetPref(value, () => _preferences.ConfirmBeforePlayerTransfer, v => _preferences.ConfirmBeforePlayerTransfer = v);
    }

    public bool ConfirmBeforePlayerTagSync
    {
        get => _preferences.ConfirmBeforePlayerTagSync;
        set => SetPref(value, () => _preferences.ConfirmBeforePlayerTagSync, v => _preferences.ConfirmBeforePlayerTagSync = v);
    }

    public bool ConfirmBeforePlayerPull
    {
        get => _preferences.ConfirmBeforePlayerPull;
        set => SetPref(value, () => _preferences.ConfirmBeforePlayerPull, v => _preferences.ConfirmBeforePlayerPull = v);
    }

    public bool NotifyOnPlayerTransferComplete
    {
        get => _preferences.NotifyOnPlayerTransferComplete;
        set => SetPref(value, () => _preferences.NotifyOnPlayerTransferComplete, v => _preferences.NotifyOnPlayerTransferComplete = v);
    }

    public bool ConfirmBeforeTagWrite
    {
        get => _preferences.ConfirmBeforeTagWrite;
        set => SetPref(value, () => _preferences.ConfirmBeforeTagWrite, v => _preferences.ConfirmBeforeTagWrite = v);
    }

    public bool ConfirmBeforeLyricsDownload
    {
        get => _preferences.ConfirmBeforeLyricsDownload;
        set => SetPref(value, () => _preferences.ConfirmBeforeLyricsDownload, v => _preferences.ConfirmBeforeLyricsDownload = v);
    }

    public bool ConfirmBeforeHealthWrite
    {
        get => _preferences.ConfirmBeforeHealthWrite;
        set => SetPref(value, () => _preferences.ConfirmBeforeHealthWrite, v => _preferences.ConfirmBeforeHealthWrite = v);
    }

    public bool ConfirmBeforeDestructiveOperation
    {
        get => _preferences.ConfirmBeforeDestructiveOperation;
        set => SetPref(value, () => _preferences.ConfirmBeforeDestructiveOperation, v => _preferences.ConfirmBeforeDestructiveOperation = v);
    }

    public bool ConfirmOnUnsavedTagDiscard
    {
        get => _preferences.ConfirmOnUnsavedTagDiscard;
        set => SetPref(value, () => _preferences.ConfirmOnUnsavedTagDiscard, v => _preferences.ConfirmOnUnsavedTagDiscard = v);
    }

    public bool ConfirmOnExitWhileRunning
    {
        get => _preferences.ConfirmOnExitWhileRunning;
        set => SetPref(value, () => _preferences.ConfirmOnExitWhileRunning, v => _preferences.ConfirmOnExitWhileRunning = v);
    }

    public bool ShowPlayerConnectedBanner
    {
        get => _preferences.ShowPlayerConnectedBanner;
        set => SetPref(value, () => _preferences.ShowPlayerConnectedBanner, v => _preferences.ShowPlayerConnectedBanner = v);
    }

    public int EnabledWarningCount =>
        (ConfirmBeforePlayerTransfer ? 1 : 0)
        + (ConfirmBeforePlayerTagSync ? 1 : 0)
        + (ConfirmBeforePlayerPull ? 1 : 0)
        + (NotifyOnPlayerTransferComplete ? 1 : 0)
        + (ConfirmBeforeTagWrite ? 1 : 0)
        + (ConfirmBeforeLyricsDownload ? 1 : 0)
        + (ConfirmBeforeHealthWrite ? 1 : 0)
        + (ConfirmBeforeDestructiveOperation ? 1 : 0)
        + (ConfirmOnUnsavedTagDiscard ? 1 : 0)
        + (ConfirmOnExitWhileRunning ? 1 : 0)
        + (ShowPlayerConnectedBanner ? 1 : 0);

    public string WarningSummaryText => $"有効な確認・通知: {EnabledWarningCount} / 11 項目";

    private void SetPref(bool value, Func<bool> getter, Action<bool> setter, [System.Runtime.CompilerServices.CallerMemberName] string? propName = null)
    {
        if (getter() == value) return;
        setter(value);
        _preferences.Save();
        OnPropertyChanged(propName);
        OnPropertiesChanged(nameof(EnabledWarningCount), nameof(WarningSummaryText));
        StatusText = "設定を保存しました。";
    }

    private void EnableAllWarnings()
    {
        _preferences.ConfirmBeforePlayerTransfer = true;
        _preferences.ConfirmBeforePlayerTagSync = true;
        _preferences.ConfirmBeforePlayerPull = true;
        _preferences.NotifyOnPlayerTransferComplete = true;
        _preferences.ConfirmBeforeTagWrite = true;
        _preferences.ConfirmBeforeLyricsDownload = true;
        _preferences.ConfirmBeforeHealthWrite = true;
        _preferences.ConfirmBeforeDestructiveOperation = true;
        _preferences.ConfirmOnUnsavedTagDiscard = true;
        _preferences.ConfirmOnExitWhileRunning = true;
        _preferences.ShowPlayerConnectedBanner = true;
        _preferences.Save();
        NotifyAllWarningProperties();
        StatusText = "すべての確認・通知をオンにしました。";
    }

    private void MinimizeWarnings()
    {
        _preferences.ConfirmBeforePlayerTransfer = false;
        _preferences.ConfirmBeforePlayerTagSync = false;
        _preferences.ConfirmBeforePlayerPull = false;
        _preferences.NotifyOnPlayerTransferComplete = false;
        _preferences.ConfirmBeforeTagWrite = false;
        _preferences.ConfirmBeforeLyricsDownload = false;
        _preferences.ConfirmBeforeHealthWrite = false;
        // 削除・MOVE・未保存破棄・処理中終了などの事故防止系だけは安全のためオンのまま維持
        _preferences.ConfirmBeforeDestructiveOperation = true;
        _preferences.ConfirmOnUnsavedTagDiscard = true;
        _preferences.ConfirmOnExitWhileRunning = true;
        _preferences.ShowPlayerConnectedBanner = true;
        _preferences.Save();
        NotifyAllWarningProperties();
        StatusText = "通常操作の確認をオフにし、移動・削除・未保存破棄の警告のみ残しました。";
    }

    private void ResetWarnings()
    {
        var defaults = new UserPreferences();
        _preferences.ConfirmBeforePlayerTransfer = defaults.ConfirmBeforePlayerTransfer;
        _preferences.ConfirmBeforePlayerTagSync = defaults.ConfirmBeforePlayerTagSync;
        _preferences.ConfirmBeforePlayerPull = defaults.ConfirmBeforePlayerPull;
        _preferences.NotifyOnPlayerTransferComplete = defaults.NotifyOnPlayerTransferComplete;
        _preferences.ConfirmBeforeTagWrite = defaults.ConfirmBeforeTagWrite;
        _preferences.ConfirmBeforeLyricsDownload = defaults.ConfirmBeforeLyricsDownload;
        _preferences.ConfirmBeforeHealthWrite = defaults.ConfirmBeforeHealthWrite;
        _preferences.ConfirmBeforeDestructiveOperation = defaults.ConfirmBeforeDestructiveOperation;
        _preferences.ConfirmOnUnsavedTagDiscard = defaults.ConfirmOnUnsavedTagDiscard;
        _preferences.ConfirmOnExitWhileRunning = defaults.ConfirmOnExitWhileRunning;
        _preferences.ShowPlayerConnectedBanner = defaults.ShowPlayerConnectedBanner;
        _preferences.Save();
        NotifyAllWarningProperties();
        StatusText = "確認・警告設定を既定値に戻しました。";
    }

    private void NotifyAllWarningProperties() =>
        OnPropertiesChanged(
            nameof(ConfirmBeforePlayerTransfer),
            nameof(ConfirmBeforePlayerTagSync),
            nameof(ConfirmBeforePlayerPull),
            nameof(NotifyOnPlayerTransferComplete),
            nameof(ConfirmBeforeTagWrite),
            nameof(ConfirmBeforeLyricsDownload),
            nameof(ConfirmBeforeHealthWrite),
            nameof(ConfirmBeforeDestructiveOperation),
            nameof(ConfirmOnUnsavedTagDiscard),
            nameof(ConfirmOnExitWhileRunning),
            nameof(ShowPlayerConnectedBanner),
            nameof(EnabledWarningCount),
            nameof(WarningSummaryText));
}
