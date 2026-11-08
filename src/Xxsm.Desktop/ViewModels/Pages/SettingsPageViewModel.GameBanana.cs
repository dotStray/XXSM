namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class SettingsPageViewModel
{

    partial void OnGameBananaEnabledChanged(bool value)
    {
        SaveGameBanana(Text[nameof(Strings.Settings_GameBanana_Enabled)], current => current with { Enabled = value });

        // Off stops what is running; the list, archives and links stay for switching back on.
        if (!value && !_isLoading && _downloads.CancelAll() is > 0 and var stopped)
        {
            _notifications.Add(
                NotificationSeverity.Information,
                Text[nameof(Strings.Settings_GameBanana_Enabled)],
                Text.Format(nameof(Strings.Settings_GameBanana_Off_Stopped), Text.Downloads(stopped)));
        }
    }

    partial void OnGameBananaFetchOnInstallChanged(bool value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_FetchOnInstall)],
        current => current with { FetchOnInstall = value });

    partial void OnGameBananaAddFromUrlChanged(bool value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_AddFromUrl)],
        current => current with { AddFromUrl = value });

    partial void OnGameBananaPasteStartsLookupChanged(bool value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_Paste)],
        current => current with { PasteStartsLookup = value });

    partial void OnGameBananaPasteIntoExistingChanged(GameBananaPasteAction value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_PasteInto)],
        current => current with { PasteIntoExisting = value });

    partial void OnGameBananaDownloadPicturesChanged(bool value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_Pictures)],
        current => current with { DownloadPictures = value });

    partial void OnGameBananaCheckForUpdatesChanged(bool value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_CheckUpdates)],
        current => current with { CheckForUpdates = value });

    partial void OnGameBananaCheckIntervalHoursChanged(decimal? value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_CheckInterval)],
        current => current with { CheckIntervalHours = value is { } hours ? (double)hours : null });

    partial void OnGameBananaKeepDownloadsDaysChanged(decimal? value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_KeepDownloads)],
        current => current with { KeepDownloadsDays = value is { } days ? (double)days : null });

    partial void OnGameBananaCacheHoursChanged(decimal? value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_CacheHours)],
        current => current with { CacheHours = value is { } hours ? (double)hours : null });

    partial void OnGameBananaSecondsBetweenRequestsChanged(decimal? value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_Rate)],
        current => current with { SecondsBetweenRequests = value is { } seconds ? (double)seconds : null });

    partial void OnGameBananaApiBaseUrlChanged(string value) => SaveGameBanana(
        Text[nameof(Strings.Settings_GameBanana_Api)],
        current => current with
        {
            ApiBaseUrl = value.Trim() is { Length: > 0 } address ? address : null,
        });

    /// <summary>Asks GameBanana about every linked mod, forced, and says what it found; downloads nothing.</summary>
    [RelayCommand]
    public async Task CheckForUpdatesNowAsync()
    {
        if (_game.ModsDirectory is not { Length: > 0 } mods)
        {
            return;
        }

        GameBananaCheckNote = Text[nameof(Strings.Settings_GameBanana_Checking)];

        var report = await _updates.RunAsync(mods, force: true).ConfigureAwait(true);

        if (report is null)
        {
            // The runner has already said what went wrong.
            GameBananaCheckNote = null;

            return;
        }

        GameBananaCheckNote = report.Linked == 0
            ? Text[nameof(Strings.Settings_GameBanana_NoneLinked)]
            : report.HasUpdates
                ? Text.ForCount(report.Updates.Count, nameof(Strings.Settings_GameBanana_FoundUpdates_One), nameof(Strings.Settings_GameBanana_FoundUpdates), Text.Mods(report.Updates.Count))
                : Text[nameof(Strings.Settings_GameBanana_AllCurrent)];
    }

    private void SaveGameBanana(string what, Func<GameBananaSettings, GameBananaSettings> change) =>
        SaveSetting(what, ct => _settings.UpdateAsync(current => current with { GameBanana = change(current.GameBanana) }, ct));
}
