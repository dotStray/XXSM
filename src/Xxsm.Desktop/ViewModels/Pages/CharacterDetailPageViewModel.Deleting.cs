namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Asks to delete the selected mods, confirmed in place.</summary>
    [RelayCommand]
    private void DeleteSelected() => AskToDelete(_selectedRows);

    /// <summary>Asks to delete one row from its context menu.</summary>
    [RelayCommand]
    private void DeleteRow(ModRowViewModel? row) => AskToDelete(TargetRows(row));

    private void AskToDelete(IReadOnlyList<ModRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            return;
        }

        PendingConfirmationMessage = rows.Count == 1
            ? Text.Format(nameof(Strings.CharacterDetail_Delete_ConfirmOne), rows[0].DisplayName)
            : Text.Format(nameof(Strings.CharacterDetail_Delete_ConfirmMany), rows.Count);

        _pendingConfirmation = ct => DeleteAsync(rows, ct);
    }

    /// <summary>Moves mods to the trash and says so with Undo; one that cannot go does not stop the rest.</summary>
    private async Task DeleteAsync(IReadOnlyList<ModRowViewModel> rows, CancellationToken cancellationToken)
    {
        if (_game.ModsDirectory is not { Length: > 0 } modsDirectory)
        {
            return;
        }

        var trashed = new List<TrashResult>();

        foreach (var row in rows)
        {
            try
            {
                var result = await _modFiles.DeleteAsync(row.Path, modsDirectory, cancellationToken).ConfigureAwait(true);

                if (result.Trash is { } record)
                {
                    trashed.Add(record);
                }
            }
            catch (ModOperationException exception)
            {
                _notifications.Add(NotificationSeverity.Error, row.DisplayName, exception.Message);
            }
        }

        await _runner.RunAsync(Text[nameof(Strings.Mods_Heading)], _rescan, cancellationToken).ConfigureAwait(true);

        if (trashed.Count == 0)
        {
            return;
        }

        _notifications.AddWithUndo(
            NotificationSeverity.Information,
            Text[nameof(Strings.CharacterDetail_Deleted_Title)],
            Text.Format(nameof(Strings.CharacterDetail_Deleted), Text.Mods(trashed.Count)),
            undo: async () =>
            {
                await RestoreAsync(trashed).ConfigureAwait(true);

                return trashed.Count == 0;
            },
            actionText: Text[nameof(Strings.Notifications_Undo)]);
    }

    /// <summary>Puts deleted mods back; what could not come back stays for a second try.</summary>
    private Task<bool> RestoreAsync(List<TrashResult> pending) => _runner.RunAsync(
        Text[nameof(Strings.Notifications_Undo)],
        async ct =>
        {
            var restored = 0;
            var skipped = new List<(string Path, string Reason)>();

            foreach (var record in pending.ToList())
            {
                try
                {
                    await _modFiles.RestoreAsync(record, ct).ConfigureAwait(true);
                    pending.Remove(record);
                    restored++;
                }
                catch (ModOperationException exception)
                {
                    skipped.Add((record.OriginalPath, exception.Message));
                }
            }

            await _rescan(ct).ConfigureAwait(true);

            _notifications.Add(
                skipped.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
                Text[nameof(Strings.Notifications_Undo)],
                skipped.Count > 0
                    ? Text.ForCount(skipped.Count, nameof(Strings.CharacterDetail_Restored_WithSkips_One), nameof(Strings.CharacterDetail_Restored_WithSkips), Text.Mods(restored), Text.Mods(skipped.Count))
                    : Text.Format(nameof(Strings.CharacterDetail_Restored), Text.Mods(restored)));

            foreach (var (path, reason) in skipped)
            {
                _notifications.Add(NotificationSeverity.Warning, path, reason);
            }
        },
        CancellationToken.None);

    /// <summary>Runs whatever <see cref="PendingConfirmationMessage"/> describes.</summary>
    [RelayCommand]
    private Task ConfirmPendingAsync()
    {
        var action = _pendingConfirmation;
        PendingConfirmationMessage = null;
        _pendingConfirmation = null;

        return action is null
            ? Task.CompletedTask
            : _runner.RunAsync(Heading, action, CancellationToken.None);
    }

    /// <summary>Backs out of whatever <see cref="PendingConfirmationMessage"/> describes.</summary>
    [RelayCommand]
    private void CancelPending()
    {
        PendingConfirmationMessage = null;
        _pendingConfirmation = null;
    }
}
