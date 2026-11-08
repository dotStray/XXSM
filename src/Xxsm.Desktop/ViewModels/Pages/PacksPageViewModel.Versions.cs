namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class PacksPageViewModel
{

    // Installed versions

    /// <summary>Moves old installed versions to the trash, one notice per game with an Undo for all of them.</summary>
    /// <param name="gameId">One game, or null for every game.</param>
    /// <param name="cancellationToken">Cancels between versions.</param>
    /// <returns>A task that completes when the old versions are gone and said so.</returns>
    public async Task RemoveOldVersionsAsync(string? gameId, CancellationToken cancellationToken)
    {
        PackPruneResult result;

        try
        {
            result = await _installed.RemoveOldVersionsAsync(gameId, cancellationToken).ConfigureAwait(true);
        }
        catch (Xxsm.Core.XxsmException ex)
        {
            _notifications.Add(NotificationSeverity.Warning, Text[nameof(Strings.Packs_Heading)], ex.Message);
            return;
        }

        var days = Text.Days(result.AfterDays);

        foreach (var game in result.Removed.GroupBy(removal => removal.GameId, StringComparer.OrdinalIgnoreCase))
        {
            var removals = game.ToList();
            var name = removals[0].DisplayName is { Length: > 0 } shown ? shown : game.Key;
            _notifications.AddWithUndo(
                NotificationSeverity.Information,
                name,
                Text.Format(
                    nameof(Strings.Packs_OldVersions_Removed),
                    Text.OldVersions(removals.Count),
                    name,
                    days,
                    string.Join(", ", removals.Select(removal => PackVersionText.Display(removal.PackVersion)))),
                undo: async () =>
                {
                    var all = true;

                    foreach (var removal in removals)
                    {
                        all &= await RestoreAsync(removal, name).ConfigureAwait(true);
                    }

                    return all;
                },
                actionText: Text[nameof(Strings.Notifications_Undo)]);
        }

        foreach (var failure in result.Failed)
        {
            _notifications.Add(
                NotificationSeverity.Warning,
                failure.GameId,
                Text.Format(nameof(Strings.Packs_OldVersions_Failed), PackVersionText.Display(failure.PackVersion), failure.Message));
        }

        // With every game's tidying, the folders crashed installs left behind go too.
        if (gameId is null)
        {
            var leftovers = await _installed.RemoveLeftoversAsync(cancellationToken).ConfigureAwait(true);

            foreach (var failure in leftovers.Failed)
            {
                _notifications.Add(
                    NotificationSeverity.Warning,
                    Text[nameof(Strings.Packs_Heading)],
                    Text.Format(nameof(Strings.Packs_Leftover_Failed), PathDisplay.Show(failure.Path), failure.Message));
            }
        }

        if (result.Removed.Count > 0 && IsActive)
        {
            await RefreshAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Saves a version's <em>Keep</em> box, and says what it means.</summary>
    /// <param name="row">The version.</param>
    /// <param name="keep">Whether it is kept now.</param>
    internal Task KeepVersionAsync(PackVersionViewModel row, bool keep) =>
        _runner.RunAsync(
            row.Game.DisplayName,
            async ct =>
            {
                await _installed.KeepVersionAsync(row.Game.GameId, row.PackVersion, keep, ct).ConfigureAwait(true);

                _notifications.Add(
                    NotificationSeverity.Information,
                    row.Game.DisplayName,
                    Text.Format(keep ? nameof(Strings.Packs_Version_Kept) : nameof(Strings.Packs_Version_Unkept), row.VersionText));
            },
            ActivationToken);

    /// <summary>Makes one installed version the one the game uses.</summary>
    [RelayCommand]
    public Task UseVersionAsync(PackVersionViewModel? row)
    {
        if (row is not { CanUse: true })
        {
            return Task.CompletedTask;
        }

        return RunChangeAsync(
            row.Game.DisplayName,
            async ct =>
            {
                var preference = await _installed.UseVersionAsync(row.Game.GameId, row.PackVersion, ct)
                    .ConfigureAwait(true);

                _notifications.Add(
                    NotificationSeverity.Information,
                    row.Game.DisplayName,
                    Text.Format(
                        preference.PinnedVersion is null
                            ? nameof(Strings.Packs_Version_Used_Newest)
                            : nameof(Strings.Packs_Version_Used_Held),
                        row.PackVersion));
            });
    }

    /// <summary>Stops a game staying on an older version, as <em>Use</em> on the newest installed would.</summary>
    /// <param name="choice">The held game.</param>
    /// <returns>A task that completes when the game is loaded at the newest installed version.</returns>
    [RelayCommand]
    public Task FollowUpdatesAsync(PackChoiceViewModel? choice)
    {
        if (choice is not { IsHeld: true, Versions.Count: > 0 })
        {
            return Task.CompletedTask;
        }

        var held = choice.InstalledVersion;

        return RunChangeAsync(
            choice.DisplayName,
            async ct =>
            {
                await _installed.UseVersionAsync(choice.GameId, choice.Versions[0].PackVersion, ct).ConfigureAwait(true);

                _notifications.Add(
                    NotificationSeverity.Information,
                    choice.DisplayName,
                    Text.Format(nameof(Strings.Packs_FollowUpdates_Done), PackVersionText.Display(held)));
            });
    }

    /// <summary>Moves one installed version to the trash, with an Undo on the notice.</summary>
    [RelayCommand]
    public Task DeleteVersionAsync(PackVersionViewModel? row)
    {
        if (row is null)
        {
            return Task.CompletedTask;
        }

        return RunChangeAsync(
            row.Game.DisplayName,
            async ct =>
            {
                var removal = await _installed.RemoveVersionAsync(row.Game.GameId, row.PackVersion, ct)
                    .ConfigureAwait(true);

                NotifyWithUndo(
                    removal,
                    row.Game.DisplayName,
                    Text.Format(nameof(Strings.Packs_Version_Deleted), row.VersionText, row.Game.DisplayName));
            });
    }

    /// <summary>Asks whether to remove a game's pack. Nothing moves until the answer is yes.</summary>
    [RelayCommand]
    public void AskToRemove(PackChoiceViewModel? choice)
    {
        if (choice is { IsInstalled: true })
        {
            RemoveCorrections = false;
            PackToRemove = choice;
        }
    }

    /// <summary>Backs out of removing a pack.</summary>
    [RelayCommand]
    public void CancelRemove() => PackToRemove = null;

    /// <summary>Moves every installed version to the trash, the corrections too if ticked, with Undo.</summary>
    [RelayCommand]
    public Task ConfirmRemoveAsync()
    {
        if (PackToRemove is not { } choice)
        {
            return Task.CompletedTask;
        }

        var withCorrections = RemoveCorrections && choice.HasCorrections;
        PackToRemove = null;

        return RunChangeAsync(
            choice.DisplayName,
            async ct =>
            {
                var removal = await _installed.RemoveAsync(choice.GameId, withCorrections, ct).ConfigureAwait(true);

                NotifyWithUndo(
                    removal,
                    choice.DisplayName,
                    Text.Format(
                        removal.CorrectionsRemoved ? nameof(Strings.Packs_Removed_WithCorrections) : nameof(Strings.Packs_Removed),
                        choice.DisplayName));
            });
    }

    /// <summary>Runs a change to what is installed, then rebuilds the selector and the page even on failure.</summary>
    private Task<bool> RunChangeAsync(string title, Func<CancellationToken, Task> change)
    {
        IsBusy = true;
        BusyMessage = Text[nameof(Strings.Packs_Working)];
        Notify();

        return _runner.RunAsync(
            title,
            async ct =>
            {
                try
                {
                    try
                    {
                        await change(ct).ConfigureAwait(true);
                    }
                    finally
                    {
                        await _reloadGames(ct).ConfigureAwait(true);
                    }
                }
                finally
                {
                    IsBusy = false;
                    BusyMessage = null;
                    Notify();

                    await RefreshAsync().ConfigureAwait(true);
                }
            },
            ActivationToken);
    }

    private void NotifyWithUndo(PackRemoval removal, string displayName, string message)
    {
        _notifications.AddWithUndo(
            NotificationSeverity.Information,
            displayName,
            message,
            undo: () => RestoreAsync(removal, displayName),
            actionText: Text[nameof(Strings.Notifications_Undo)]);
    }

    /// <summary>Puts a removal back; not cancelled with the page, since the notice outlives it.</summary>
    /// <returns>True once the restore has run; false when it failed outright, and the notice keeps its Undo.</returns>
    private Task<bool> RestoreAsync(PackRemoval removal, string displayName) =>
        _runner.RunAsync(
            Text[nameof(Strings.Notifications_Undo)],
            async ct =>
            {
                try
                {
                    var result = await _installed.RestoreAsync(removal, ct).ConfigureAwait(true);

                    if (result.IsComplete)
                    {
                        _notifications.Add(
                            NotificationSeverity.Information,
                            Text[nameof(Strings.Notifications_Undo)],
                            Text.Format(nameof(Strings.Packs_Restored), displayName));
                    }
                    else
                    {
                        _notifications.Add(
                            NotificationSeverity.Warning,
                            Text[nameof(Strings.Notifications_Undo)],
                            Text.Format(
                                nameof(Strings.Packs_Restored_Partly),
                                displayName,
                                string.Join(
                                    Environment.NewLine,
                                    result.Skipped.Select(skip => $"{PathDisplay.Show(skip.Path)}: {skip.Reason}"))));
                    }
                }
                finally
                {
                    try
                    {
                        await _reloadGames(ct).ConfigureAwait(true);
                    }
                    finally
                    {
                        if (IsActive)
                        {
                            await RefreshAsync().ConfigureAwait(true);
                        }
                    }
                }
            },
            CancellationToken.None);
}
