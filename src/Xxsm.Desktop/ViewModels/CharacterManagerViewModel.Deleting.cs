namespace Xxsm.Desktop.ViewModels;

public sealed partial class CharacterManagerViewModel
{

    /// <summary>Asks where a custom character's mods should go before deleting it.</summary>
    [RelayCommand]
    private void StartDelete()
    {
        if (_target is null && Editor is { Existing: { } variant, CanDelete: true } && game.Data is { } data)
        {
            Deleting = new CharacterDeleteViewModel(Text, data, variant, ModCountOf(variant));
        }
    }

    /// <summary>Backs out of deleting a character.</summary>
    [RelayCommand]
    private void CancelDelete() => Deleting = null;

    /// <summary>Deletes the character, re-homing its mods where the panel says.</summary>
    [RelayCommand]
    private Task ConfirmDeleteAsync()
    {
        if (Deleting is not { } deleting
            || game.Data is not { } data
            || game.ModsDirectory is not { Length: > 0 } modsDirectory)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                var result = await characters
                    .DeleteAsync(data, deleting.Variant.InternalName, modsDirectory, deleting.RehomeTo, ct)
                    .ConfigureAwait(true);

                Deleting = null;
                Editor = null;

                await reload(ct).ConfigureAwait(true);
                await rescan(ct).ConfigureAwait(true);

                var name = deleting.Variant.DisplayName;
                var message = result.RehomedTo is { Length: > 0 } destination
                    ? Text.Format(
                        nameof(Strings.CharacterDelete_Done_Moved), name, Text.Mods(result.RehomedMods.Count), destination)
                    : Text.Format(nameof(Strings.CharacterDelete_Done), name);

                foreach (var diagnostic in result.Diagnostics)
                {
                    notifications.Add(NotificationSeverity.Information, name, diagnostic.Message);
                }

                if (result.Deletion is not { } deletion)
                {
                    notifications.Add(NotificationSeverity.Information, name, message);
                    return;
                }

                // The undo offer lives on the notice, which outlives the delete question.
                var offer = new DeletionOffer(deletion, result.RestoreRecordPath);
                notifications.AddWithUndo(
                    NotificationSeverity.Information,
                    name,
                    message,
                    undo: async () =>
                    {
                        await RestoreCharacterAsync(offer).ConfigureAwait(true);

                        // Spent once everything is back; otherwise the button stays for the rest.
                        return offer.Done;
                    },
                    actionText: Text[nameof(Strings.Notifications_Undo)]);
            },
            CancellationToken.None);
    }

    /// <summary>Undoes a character deletion from its notice; not cancelled with the page.</summary>
    private Task<bool> RestoreCharacterAsync(DeletionOffer offer) => runner.RunAsync(
        Text[nameof(Strings.Notifications_Undo)],
        async ct =>
        {
            if (game.Data is not { } data)
            {
                return;
            }

            var restored = await characters
                .RestoreDeletedAsync(data, offer.Deletion, offer.RecordPath, ct)
                .ConfigureAwait(true);

            offer.Deletion = restored.Remaining;
            offer.Done = restored.IsComplete;

            await reload(ct).ConfigureAwait(true);
            await rescan(ct).ConfigureAwait(true);

            var name = restored.DisplayName;

            notifications.Add(
                restored.IsComplete ? NotificationSeverity.Information : NotificationSeverity.Warning,
                Text[nameof(Strings.Notifications_Undo)],
                !restored.IsComplete
                    ? Text.ForCount(restored.Skipped.Count, nameof(Strings.CharacterDelete_Restored_WithSkips_One), nameof(Strings.CharacterDelete_Restored_WithSkips), name, Text.Mods(restored.Skipped.Count))
                    : restored.RestoredMods.Count > 0
                        ? Text.Format(nameof(Strings.CharacterDelete_Restored_Mods), name, Text.Mods(restored.RestoredMods.Count))
                        : Text.Format(nameof(Strings.CharacterDelete_Restored), name));

            foreach (var skip in restored.Skipped)
            {
                notifications.Add(NotificationSeverity.Warning, skip.Path, skip.Reason);
            }

            foreach (var diagnostic in restored.Diagnostics)
            {
                notifications.Add(NotificationSeverity.Information, name, diagnostic.Message);
            }
        },
        CancellationToken.None);

    /// <summary>A deletion's undo, as it stands after each press.</summary>
    private sealed class DeletionOffer(CharacterDeletion deletion, string? recordPath)
    {
        public CharacterDeletion Deletion { get; set; } = deletion;

        public string? RecordPath { get; } = recordPath;

        public bool Done { get; set; }
    }

    /// <summary>Discards every edit to a pack character, putting it back as the pack has it.</summary>
    [RelayCommand]
    private Task ResetCharacterAsync()
    {
        if (_target is not null || Editor is not { Existing: { } variant, CanReset: true } || game.Data is not { } data)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                await characters.ResetAsync(data, variant.InternalName, fields: null, ct).ConfigureAwait(true);

                Editor = null;
                await reload(ct).ConfigureAwait(true);
            },
            CancellationToken.None);
    }

    /// <summary>Lets future pack updates change a character the user has edited.</summary>
    [RelayCommand]
    private Task UnlockCharacterAsync()
    {
        if (_target is not null || Editor is not { Existing: { } variant, CanUnlock: true } || game.Data is not { } data)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                await characters.UnlockAsync(data, variant.InternalName, fields: null, ct).ConfigureAwait(true);

                Editor = null;
                await reload(ct).ConfigureAwait(true);
            },
            CancellationToken.None);
    }

    private int ModCountOf(MergedVariant variant)
    {
        if (game.Inventory is not { } inventory)
        {
            return 0;
        }

        return inventory.VariantFolders
            .Where(folder => PathComparer.AreNamesEqual(folder.Name, variant.ModFilesName))
            .Sum(folder => folder.Mods.Count);
    }

    partial void OnDeletingChanged(CharacterDeleteViewModel? value)
    => OnPropertiesChanged(nameof(IsDeleting), nameof(IsEditorShowing), nameof(IsOpen));
}
