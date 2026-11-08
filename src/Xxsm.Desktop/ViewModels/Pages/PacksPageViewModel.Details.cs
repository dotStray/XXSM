namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class PacksPageViewModel
{

    /// <summary>Opens the <em>Skipped updates</em> review again, for a game whose update withheld something.</summary>
    /// <param name="choice">The game whose review to open.</param>
    [RelayCommand]
    public Task OpenSkippedUpdatesAsync(PackChoiceViewModel? choice)
    {
        if (choice is not { HasWithheldUpdates: true })
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            choice.DisplayName,
            async ct =>
            {
                if (await _skippedStore.ReadAsync(choice.GameId, ct).ConfigureAwait(true) is { } record)
                {
                    SkippedUpdates.Show(record.Updates, record.PackVersion, record.GameId, choice.DisplayName);
                    return;
                }

                // Gone since the page was built: the card is stale, so rebuild it.
                await RefreshAsync().ConfigureAwait(true);
            },
            ActivationToken);
    }

    /// <summary>Opens <em>What's new</em> again: what a game's last update changed.</summary>
    [RelayCommand]
    public Task OpenWhatsNewAsync(PackChoiceViewModel? choice)
    {
        if (choice is not { HasWhatsNew: true })
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            choice.DisplayName,
            async ct =>
            {
                if (await _changesStore.ReadAsync(choice.GameId, ct).ConfigureAwait(true) is { } changes)
                {
                    WhatsNew.Show(changes, choice.DisplayName);
                    return;
                }

                // Gone since the page was built: the card is stale, so rebuild it.
                await RefreshAsync().ConfigureAwait(true);
            },
            ActivationToken);
    }

    /// <summary>What the installed pack holds, for the line under its name, or null; unreadable is a notice.</summary>
    private async Task<string?> ContentsAsync(PackCatalogEntry entry, CancellationToken cancellationToken)
    {
        if (!entry.IsInstalled)
        {
            return null;
        }

        try
        {
            return await _packs.ReadContentsAsync(entry.GameId, cancellationToken).ConfigureAwait(true) is { } contents
                ? Text.PackContents(contents)
                : null;
        }
        catch (Xxsm.Core.XxsmException ex)
        {
            _notifications.Add(NotificationSeverity.Warning, entry.DisplayName, ex.Message);
            return null;
        }
    }

    /// <summary>Whether a card offers What's new: its last update is recorded and in use; unreadable is none.</summary>
    private async Task<bool> HasWhatsNewAsync(PackCatalogEntry entry, CancellationToken cancellationToken)
    {
        if (!entry.IsInstalled)
        {
            return false;
        }

        try
        {
            var changes = await _changesStore.ReadAsync(entry.GameId, cancellationToken).ConfigureAwait(true);

            return changes is not null && string.Equals(changes.ToVersion, entry.ActiveVersion, StringComparison.OrdinalIgnoreCase);
        }
        catch (Xxsm.Core.XxsmException ex)
        {
            _notifications.Add(NotificationSeverity.Warning, entry.DisplayName, ex.Message);
            return false;
        }
    }

    /// <summary>How many characters a game's last update withheld changes from; unreadable is a notice and 0.</summary>
    private async Task<int> CountWithheldAsync(string gameId, CancellationToken cancellationToken)
    {
        try
        {
            var record = await _skippedStore.ReadAsync(gameId, cancellationToken).ConfigureAwait(true);

            return record?.Updates.Count ?? 0;
        }
        catch (Xxsm.Core.XxsmException ex)
        {
            _notifications.Add(NotificationSeverity.Warning, gameId, ex.Message);
            return 0;
        }
    }

    /// <summary>Opens an installed game in Pack Studio, to change its pack and export it again.</summary>
    [RelayCommand]
    public Task EditInStudioAsync(PackChoiceViewModel? choice) =>
        choice is { IsInstalled: true } && Studio.IsShown ? _editInStudio(choice.GameId) : Task.CompletedTask;
}
