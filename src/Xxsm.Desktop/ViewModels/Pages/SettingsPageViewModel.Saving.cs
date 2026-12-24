namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class SettingsPageViewModel
{

    partial void OnThemeChanged(AppTheme value)
    {
        // Applied before it is saved, so the change shows at once.
        _themeApplier.Apply(value);

        SaveSetting(
            Text[nameof(Strings.Settings_Theme_Label)],
            ct => _settings.UpdateAsync(current => current with { Theme = value }, ct));
    }

    partial void OnAutoUpdatePacksChanged(bool value) =>
        SaveSetting(
            Text[nameof(Strings.Settings_PackUpdates_Auto)],
            ct => _packs.SetAutoUpdateAsync(value, ct));

    partial void OnShowPackStudioChanged(bool value) =>
        SaveSetting(
            Text[nameof(Strings.Settings_Studio_Show)],
            ct => _settings.UpdateAsync(current => current with { ShowPackStudio = value }, ct),
            beforeSave: () => _studio.IsShown = value);

    partial void OnCheckForAppUpdatesChanged(bool value) =>
        SaveSetting(
            Text[nameof(Strings.Settings_AppUpdates_Check)],
            ct => _settings.UpdateAsync(current => current with { UpdateCheckOff = !value }, ct));

    partial void OnSkinDisplayModeChanged(SkinDisplayMode value)
    {
        if (_isLoading || _game.GameId is not { Length: > 0 } gameId)
        {
            return;
        }

        // Presentation only: the grid regroups, nothing on disk moves.
        SaveSetting(
            Text[nameof(Strings.Settings_SkinDisplay_Label)],
            ct => _settings.UpdateGameAsync(gameId, current => current with { SkinDisplayMode = value }, ct),
            afterSave: () =>
            {
                if (IsCurrentGame(gameId))
                {
                    _game.SkinDisplayMode = value;
                }
            });
    }

    private bool IsCurrentGame(string gameId) => string.Equals(gameId, _game.GameId, StringComparison.OrdinalIgnoreCase);

    partial void OnAmbiguityThresholdChanged(decimal? value) => SaveThresholds();

    partial void OnMinScoreChanged(decimal? value) => SaveThresholds();

    partial void OnMarginRatioChanged(decimal? value) => SaveThresholds();

    partial void OnConfidenceCeilingChanged(decimal? value) => SaveThresholds();

    private void SaveThresholds()
    {
        if (_isLoading)
        {
            return;
        }

        var thresholds = new SortThresholdSettings
        {
            AmbiguityThreshold = (int?)AmbiguityThreshold,
            MinScore = (int?)MinScore,
            MarginRatio = MarginRatio is { } margin ? (double)margin : null,
            DefaultVariantConfidenceCeiling =
                ConfidenceCeiling is { } ceiling ? (double)ceiling : null,
        };

        // Reduced against the defaults, so a default typed back in is stored as unset.
        var reduced = thresholds.ToSortSettings().ToThresholdSettings();

        SaveSetting(
            Text[nameof(Strings.Settings_Sort_Heading)],
            ct => _settings.UpdateAsync(current => current with { Sort = reduced }, ct),
            afterSave: () => SortIsOverridden = !reduced.IsDefault);
    }

    /// <summary>Saves a setting outside a reload, keeping immediate and post-save UI changes in order.</summary>
    private void SaveSetting(
        string title,
        Func<CancellationToken, Task> write,
        Action? beforeSave = null,
        Action? afterSave = null)
    {
        if (_isLoading)
        {
            return;
        }

        beforeSave?.Invoke();
        Save(title, async ct =>
        {
            await write(ct).ConfigureAwait(true);
            afterSave?.Invoke();
            Saved();
        });
    }

    /// <summary>Queues a write behind every write already queued.</summary>
    private void Save(string title, Func<CancellationToken, Task> work) =>
        Track(SaveSerializedAsync(title, work));

    private async Task SaveSerializedAsync(string title, Func<CancellationToken, Task> work)
    {
        // Not the activation token: a save the user made finishes even if they leave.
        await _saveLock.WaitAsync(CancellationToken.None).ConfigureAwait(true);

        try
        {
            await _runner.RunAsync(title, work, CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private void Saved() => ShowSaved = true;
}
