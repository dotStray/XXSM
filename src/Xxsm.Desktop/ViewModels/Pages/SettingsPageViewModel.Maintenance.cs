namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class SettingsPageViewModel
{

    /// <summary>Asks for a Mods folder, checks it, and saves it if it will work.</summary>
    [RelayCommand]
    public async Task BrowseForModsFolderAsync()
    {
        if (_game.GameId is not { Length: > 0 } gameId)
        {
            return;
        }

        var token = ActivationToken;

        var chosen = await _folders
            .PickFolderAsync(Text[nameof(Strings.Settings_ModsFolder_Label)], ModsDirectory, token)
            .ConfigureAwait(true);

        if (chosen is not { Length: > 0 })
        {
            return;
        }

        var title = Text[nameof(Strings.Settings_ModsFolder_Label)];
        var reload = false;
        await SaveSerializedAsync(
            title,
            async ct =>
            {
                var probe = await _probe.ProbeAsync(chosen, ct).ConfigureAwait(true);

                if (IsCurrentGame(gameId))
                {
                    ModsDirectoryNote = probe.Summary;
                }

                if (!probe.IsUsable)
                {
                    // Refused rather than saved: every operation is a move inside this folder.
                    _notifications.Add(
                        NotificationSeverity.Warning,
                        Text[nameof(Strings.Settings_ModsFolder_Label)],
                        probe.Summary);

                    return;
                }

                await _settings.UpdateGameAsync(
                    gameId,
                    current => current with { ModsDirectory = probe.Path },
                    ct).ConfigureAwait(true);

                if (!IsCurrentGame(gameId))
                {
                    return;
                }

                _isLoading = true;
                ModsDirectory = probe.Path;
                _isLoading = false;

                _game.ModsDirectory = probe.Path;
                Saved();
                reload = true;
            }).ConfigureAwait(true);

        if (reload && IsCurrentGame(gameId))
        {
            await _runner.RunAsync(title, _reloadGame, CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>Puts every auto-sort constant back to its measured default.</summary>
    [RelayCommand]
    public Task ResetSortAsync()
    {
        var defaults = SortSettings.Default;

        _isLoading = true;
        AmbiguityThreshold = defaults.AmbiguityThreshold;
        MinScore = defaults.MinScore;
        MarginRatio = (decimal)defaults.MarginRatio;
        ConfidenceCeiling = (decimal)defaults.DefaultVariantConfidenceCeiling;
        _isLoading = false;

        return SaveSerializedAsync(
            Text[nameof(Strings.Settings_Sort_Heading)],
            async ct =>
            {
                await _settings.UpdateAsync(
                    current => current with { Sort = SortThresholdSettings.Default },
                    ct).ConfigureAwait(true);

                SortIsOverridden = false;
                Saved();
            });
    }

    /// <summary>Writes a starter <c>text.json</c>, every entry present and off; never over an existing one.</summary>
    [RelayCommand]
    public Task CreateTextFileAsync() =>
        _runner.RunAsync(
            Text[nameof(Strings.Settings_Text_Heading)],
            async ct =>
            {
                var written = await _textOverrides
                    .CreateOverridesAsync(Text.BuiltIn, overwrite: false, ct)
                    .ConfigureAwait(true);

                TextNote = written
                    ? Text[nameof(Strings.Settings_Text_Created)]
                    : Text[nameof(Strings.Settings_Text_Exists)];

                OnPropertyChanged(nameof(HasTextFile));
            },
            ActivationToken);

    /// <summary>Opens one of the places "Where XXSM keeps things" lists, in the desktop's file manager.</summary>
    /// <param name="folder">The folder, as its row shows it.</param>
    [RelayCommand]
    public Task OpenPlaceAsync(string? folder) =>
        folder is not { Length: > 0 } path
            ? Task.CompletedTask
            : _runner.RunAsync(Text[nameof(Strings.Settings_Files_Heading)], ct => _launcher.OpenAsync(path, ct), ActivationToken);

    /// <summary>Opens the configuration folder in the desktop's file manager.</summary>
    [RelayCommand]
    public Task OpenConfigFolderAsync() =>
        _runner.RunAsync(
            Text[nameof(Strings.Settings_Text_Heading)],
            ct => _launcher.OpenAsync(_paths.ConfigDirectory, ct),
            ActivationToken);

    /// <summary>Works out what a reset would clear, and asks whether to go ahead; nothing happens yet.</summary>
    [RelayCommand]
    public Task AskResetAsync() =>
        _runner.RunAsync(
            Text[nameof(Strings.Settings_Reset_Heading)],
            async ct =>
            {
                var plan = await _reset.PlanAsync(ct).ConfigureAwait(true);

                ResetSummary = Text.Format(nameof(Strings.Settings_Reset_Count), Text.Items(plan.Items.Count));
                ResetDirectories = plan.Directories;
                IsConfirmingReset = true;
            },
            ActivationToken);

    /// <summary>Puts the card back without resetting anything.</summary>
    [RelayCommand]
    public void CancelReset() => IsConfirmingReset = false;

    /// <summary>Schedules the reset and restarts XXSM to carry it out; if scheduling fails, nothing restarts.</summary>
    [RelayCommand]
    public async Task ConfirmResetAsync()
    {
        var scheduled = await _runner.RunAsync(
            Text[nameof(Strings.Settings_Reset_Heading)],
            ct => _reset.ScheduleAsync(ct),
            ActivationToken).ConfigureAwait(true);

        IsConfirmingReset = false;

        if (scheduled)
        {
            _restarter.Restart();
        }
    }
}
