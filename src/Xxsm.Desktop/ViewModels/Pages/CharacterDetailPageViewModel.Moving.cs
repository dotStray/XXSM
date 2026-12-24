namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Opens the "Move to…" picker for the current selection.</summary>
    [RelayCommand]
    private void OpenMoveTargetPicker() => OpenMoveTargetPicker(_selectedRows);

    /// <summary>Opens the "Move to…" picker for one row from its context menu.</summary>
    [RelayCommand]
    private void OpenMoveTargetPickerForRow(ModRowViewModel? row) => OpenMoveTargetPicker(TargetRows(row));

    private void OpenMoveTargetPicker(IReadOnlyList<ModRowViewModel> rows)
    {
        if (rows.Count == 0 || _game.Data is not { } data)
        {
            return;
        }

        _movingRows = rows;

        // Only the character these mods are all under is left out, not its family.
        bool AlreadyUnder(MergedVariant variant) =>
            rows.All(row => PathComparer.AreNamesEqual(row.Mod.VariantFolderName, variant.ModFilesName));

        var byName = InventoryFolders.ByName(_game.Inventory);

        // Others first, unless every one of these is in Others already.
        var others = rows.All(row => PathComparer.AreNamesEqual(row.Mod.VariantFolderName, ModsFolderLayout.UnsortedFolderName))
            ? []
            : new[]
            {
                MoveTargetViewModel.Others(
                    Text[nameof(Strings.Characters_Others)],
                    byName.GetValueOrDefault(ModsFolderLayout.UnsortedFolderName)?.Path),
            };

        MovePicker.Open(
            Text[nameof(Strings.CharacterDetail_MoveTo)],
            [
                .. others,
                .. data.VisibleVariants
                    .Where(variant => !AlreadyUnder(variant))
                    .Select(variant => new MoveTargetViewModel(
                        variant, byName.GetValueOrDefault(variant.ModFilesName)?.Path))
                    .OrderBy(target => target.DisplayName, StringComparer.CurrentCultureIgnoreCase),
            ],
            ConfirmMoveAsync);
    }

    /// <summary>Moves the mods the picker was opened for to the chosen character.</summary>
    private Task ConfirmMoveAsync(MoveTargetViewModel target)
    {
        if (_movingRows.Count == 0 || _game.ModsDirectory is not { Length: > 0 } modsDirectory)
        {
            return Task.CompletedTask;
        }

        var rows = _movingRows;
        var heading = Heading;
        var destination = target.ExistingFolderPath ?? PathComparer.Join(modsDirectory, target.ModFilesName);

        return _runner.RunAsync(
            heading,
            async ct =>
            {
                var moved = new List<ModFilingResult>();

                foreach (var row in rows)
                {
                    // One mod that cannot move does not stop the rest.
                    try
                    {
                        // Remembered as well as moved, or the next auto-sort would move it back.
                        var filed = await _filing
                            .MoveAsync(row.Path, destination, target.InternalName, ct)
                            .ConfigureAwait(true);

                        moved.Add(filed);

                        if (filed.RememberError is { } error)
                        {
                            _notifications.Add(
                                NotificationSeverity.Warning,
                                heading,
                                Text.Format(nameof(Strings.CharacterDetail_MoveTo_NotRemembered), row.DisplayName, error));
                        }
                    }
                    catch (ModOperationException exception)
                    {
                        _notifications.Add(NotificationSeverity.Error, row.DisplayName, exception.Message);
                    }
                }

                await _runner.RunAsync(Text[nameof(Strings.Mods_Heading)], _rescan, ct).ConfigureAwait(true);

                if (moved.Count > 0)
                {
                    OfferMoveBack(moved, target.DisplayName);
                }
            },
            CancellationToken.None);
    }

    /// <summary>Says what <em>Move to…</em> did, with an offer to put it back.</summary>
    private void OfferMoveBack(List<ModFilingResult> moved, string characterName)
    {
        _notifications.AddWithUndo(
            NotificationSeverity.Information,
            Text[nameof(Strings.CharacterDetail_MoveTo)],
            Text.Format(nameof(Strings.CharacterDetail_Moved), Text.Mods(moved.Count), characterName),
            undo: async () =>
            {
                await MoveBackAsync(moved).ConfigureAwait(true);

                return moved.Count == 0;
            },
            actionText: Text[nameof(Strings.Notifications_Undo)]);
    }

    /// <summary>Puts mods moved by hand back, newest first; what could not go back stays for a second try.</summary>
    private Task<bool> MoveBackAsync(List<ModFilingResult> pending) => _runner.RunAsync(
        Text[nameof(Strings.Notifications_Undo)],
        async ct =>
        {
            var restored = 0;
            var skipped = new List<(string Name, string Reason)>();

            foreach (var filed in Enumerable.Reverse(pending).ToList())
            {
                try
                {
                    await _filing
                        .UndoMoveAsync(filed.Move.ToPath, filed.Move.FromPath, filed.PreviousFiling, ct)
                        .ConfigureAwait(true);

                    pending.Remove(filed);
                    restored++;
                }
                catch (ModOperationException exception)
                {
                    skipped.Add((filed.Move.ToName, exception.Message));
                }
            }

            await _rescan(ct).ConfigureAwait(true);

            _notifications.Add(
                skipped.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
                Text[nameof(Strings.Notifications_Undo)],
                skipped.Count > 0
                    ? Text.ForCount(skipped.Count, nameof(Strings.CharacterDetail_MovedBack_WithSkips_One), nameof(Strings.CharacterDetail_MovedBack_WithSkips), Text.Mods(restored), Text.Mods(skipped.Count))
                    : Text.ForCount(restored, nameof(Strings.CharacterDetail_MovedBack_One), nameof(Strings.CharacterDetail_MovedBack), Text.Mods(restored)));

            foreach (var (name, reason) in skipped)
            {
                _notifications.Add(NotificationSeverity.Warning, name, reason);
            }
        },
        CancellationToken.None);

    /// <summary>Forgets that these mods were filed by hand, and shows where auto-sort would put them.</summary>
    /// <param name="row">The row that was right-clicked.</param>
    /// <returns>A task that completes when the review is on screen.</returns>
    [RelayCommand]
    private Task LetAutoSortDecideForRowAsync(ModRowViewModel? row)
    {
        var rows = TargetRows(row).Where(target => target.IsFiledByYou).ToList();

        if (rows.Count == 0 || _character is not { } character)
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            Heading,
            async ct =>
            {
                foreach (var target in rows)
                {
                    await _filing.LetAutoSortDecideAsync(target.Path, ct).ConfigureAwait(true);
                }

                await _rescan(ct).ConfigureAwait(true);
                await OpenSortReviewAsync(character, ct).ConfigureAwait(true);
            },
            ActivationToken);
    }

    private Task OpenSortReviewAsync(CharacterTileViewModel character, CancellationToken cancellationToken) =>
        character switch
        {
            { IsUnsorted: true } => _sortReview.OpenUnsortedAsync(cancellationToken),
            { IsOthers: true } => _sortReview.OpenOthersAsync(cancellationToken),
            _ => _sortReview.OpenAsync(character.InternalName, character.DisplayName, cancellationToken),
        };
}
