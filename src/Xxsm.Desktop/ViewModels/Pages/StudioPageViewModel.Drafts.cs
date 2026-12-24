namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    // List commands

    /// <summary>Lists the drafts and the installed packs that could become one.</summary>
    [RelayCommand]
    public Task RefreshAsync() => RunBusyAsync(Text[nameof(Strings.Studio_Loading)], LoadListAsync);

    /// <summary>Opens a draft from the list.</summary>
    [RelayCommand]
    public Task OpenDraftAsync(StudioDraftChoiceViewModel? choice) =>
        choice is not { CanOpen: true }
            ? Task.CompletedTask
            : RunBusyAsync(
                Text[nameof(Strings.Studio_Opening)],
                async ct =>
                {
                    if (await SaveOpenDraftAsync().ConfigureAwait(true))
                    {
                        Open(await _store.ReadAsync(choice.GameId, ct).ConfigureAwait(true));
                    }
                });

    /// <summary>Opens an installed pack as a draft.</summary>
    [RelayCommand]
    public Task OpenPackAsync(StudioPackChoiceViewModel? choice) =>
        choice is null ? Task.CompletedTask : OpenInstalledAsync(choice.GameId);

    /// <summary>Opens a game's draft, starting one from its installed pack when there is none yet.</summary>
    public Task OpenInstalledAsync(string gameId) =>
        RunBusyAsync(
            Text[nameof(Strings.Studio_Opening)],
            async ct =>
            {
                if (!await SaveOpenDraftAsync().ConfigureAwait(true))
                {
                    return;
                }

                if (_store.Exists(gameId))
                {
                    Open(await _store.ReadAsync(gameId, ct).ConfigureAwait(true));
                    return;
                }

                var directory = await _installer.FindActivePackDirectoryAsync(gameId, ct).ConfigureAwait(true)
                                ?? throw new ModOperationException($"There is no pack installed for '{gameId}'.");

                var pack = await _loader.LoadAsync(directory, ct).ConfigureAwait(true);

                Open(await _store.CreateFromPackAsync(pack, ct).ConfigureAwait(true));
            });

    /// <summary>Asks whether to delete a draft. Nothing is deleted until the answer is yes.</summary>
    /// <param name="choice">The draft. One that cannot be read can be deleted too.</param>
    [RelayCommand]
    public void AskToDeleteDraft(StudioDraftChoiceViewModel? choice)
    {
        if (choice is not null)
        {
            DraftToDelete = choice;
        }
    }

    /// <summary>Backs out of deleting a draft.</summary>
    [RelayCommand]
    public void CancelDeleteDraft() => DraftToDelete = null;

    /// <summary>Saves and closes the draft if open, then moves it to the trash, with an Undo on the notice.</summary>
    [RelayCommand]
    public Task ConfirmDeleteDraftAsync()
    {
        if (DraftToDelete is not { } choice)
        {
            return Task.CompletedTask;
        }

        DraftToDelete = null;

        return RunBusyAsync(
            Text[nameof(Strings.Studio_Deleting)],
            async ct =>
            {
                if (Session is { } session
                    && string.Equals(session.Current.GameId, choice.GameId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!await SaveOpenDraftAsync().ConfigureAwait(true))
                    {
                        return;
                    }

                    CloseSession();
                    Rebuild();
                }

                TrashResult trashed;

                try
                {
                    trashed = await _store.DeleteAsync(choice.GameId, ct).ConfigureAwait(true);
                }
                finally
                {
                    // Leaving cancels the list refresh, not the offer to restore a trashed draft.
                    await _runner.RunAsync(Heading, LoadListAsync, ct).ConfigureAwait(true);
                }

                _notifications.AddWithUndo(
                    NotificationSeverity.Information,
                    Text[nameof(Strings.Studio_Deleted_Title)],
                    Text.Format(nameof(Strings.Studio_Deleted), choice.DisplayName),
                    undo: () => RestoreDraftAsync(trashed, choice.DisplayName),
                    actionText: Text[nameof(Strings.Notifications_Undo)]);
            });
    }

    /// <summary>Puts a deleted draft back. Not cancelled with the page: the notice outlives it.</summary>
    private Task<bool> RestoreDraftAsync(TrashResult trashed, string displayName) =>
        _runner.RunAsync(
            Text[nameof(Strings.Notifications_Undo)],
            async ct =>
            {
                await _store.RestoreAsync(trashed, ct).ConfigureAwait(true);

                _notifications.Add(
                    NotificationSeverity.Information,
                    Text[nameof(Strings.Notifications_Undo)],
                    Text.Format(nameof(Strings.Studio_Restored), displayName));

                if (Session is null)
                {
                    await LoadListAsync(ct).ConfigureAwait(true);
                }
            },
            CancellationToken.None);

    /// <summary>Saves the open draft, closes it, and shows the list.</summary>
    [RelayCommand]
    public Task BackToDraftsAsync() =>
        RunBusyAsync(
            Text[nameof(Strings.Studio_Status_Saving)],
            async ct =>
            {
                if (Session is { } session)
                {
                    await session.FlushAsync(CancellationToken.None).ConfigureAwait(true);

                    // Closing a draft whose last write failed would drop the change that failed.
                    if (session.HasFailed)
                    {
                        _notifications.Add(NotificationSeverity.Error, DraftTitle, session.StatusText);
                        return;
                    }

                    CloseSession();
                    Rebuild();
                }

                await LoadListAsync(ct).ConfigureAwait(true);
            });

    /// <inheritdoc />
    /// <remarks>An open draft is saved and closed, as <em>Back</em> does.</remarks>
    public override void ReturnToTop()
    {
        if (Session is not null)
        {
            Track(BackToDraftsAsync());
        }
    }

    /// <summary>Writes anything the open draft has not saved yet.</summary>
    /// <returns>A task that completes when the draft is on disk, or the write has failed.</returns>
    public Task FlushAsync(CancellationToken cancellationToken) =>
        Session?.FlushAsync(cancellationToken) ?? Task.CompletedTask;

    private void ResetPanels()
    {
        Import.Close();
        GameSettings.Close();
        HashList.Close();
        HashesRow = null;
        IsSharingOpen = false;
        IgnoreCost = null;
        IsDefaultChoiceOpen = false;
        UnclaimedName = null;
        IsTryOpen = false;
        IsExportOpen = false;
        TryModsFolder = null;
        _tryPlan = null;
        ShowTryRows();
        SetExportOutcome(null);
    }

    private Task<bool> PickFolderAsync(string title, string? startAt, Action<string> chosen) =>
        _runner.RunAsync(
            Heading,
            async ct =>
            {
                var folder = await _picker.PickFolderAsync(title, startAt, ct).ConfigureAwait(true);

                if (folder is not null)
                {
                    chosen(folder);
                }
            },
            ActivationToken);

    private Task<bool> RunBusyAsync(string message, Func<CancellationToken, Task> work)
    {
        IsBusy = true;
        BusyMessage = message;
        NotifyList();

        return _runner.RunAsync(
            Heading,
            async ct =>
            {
                try
                {
                    await work(ct).ConfigureAwait(true);
                }
                finally
                {
                    IsBusy = false;
                    BusyMessage = null;
                    NotifyList();
                }
            },
            ActivationToken);
    }

    private async Task LoadListAsync(CancellationToken cancellationToken)
    {
        var drafts = await _store.ListAsync(cancellationToken).ConfigureAwait(true);
        var installed = await _installer.ListInstalledAsync(cancellationToken).ConfigureAwait(true);

        CollectionItems.Replace(Drafts, () => drafts, draft => new StudioDraftChoiceViewModel(
                draft,
                Text.Format(nameof(Strings.Studio_Draft_Summary), Text.Characters(draft.VariantCount), PackVersionText.Display(draft.PackVersion)))
        {
            Icon = _icons.Draft(draft.GameId, draft.DisplayName, draft.Icon),
        });

        CollectionItems.Replace(InstalledPacks, () => installed.Where(p => !drafts.Any(d => string.Equals(d.GameId, p.GameId, StringComparison.OrdinalIgnoreCase))), pack => new StudioPackChoiceViewModel(pack.GameId, pack.DisplayName ?? pack.GameId, pack.PackVersion)
        {
            Icon = _icons.Installed(pack.GameId, pack.DisplayName ?? pack.GameId),
        });

        NotifyList();
    }

    /// <summary>Writes the open draft before another replaces it; false keeps it open, as the write failed.</summary>
    private async Task<bool> SaveOpenDraftAsync()
    {
        if (Session is not { } session)
        {
            return true;
        }

        await session.FlushAsync(CancellationToken.None).ConfigureAwait(true);

        if (session.HasFailed)
        {
            _notifications.Add(NotificationSeverity.Error, DraftTitle, session.StatusText);
            return false;
        }

        return true;
    }

    private void Open(PackDraft draft)
    {
        CloseSession();
        ResetPanels();

        var session = new StudioDraftSession(draft, _store, _time, _dispatcher, Text, _logger);
        session.DraftChanged += OnDraftChanged;

        _selected.Clear();
        Session = session;
        Rebuild();
    }

    private void CloseSession()
    {
        if (Session is not { } session)
        {
            return;
        }

        // An editor open on this draft would write into a draft no longer on screen.
        if (_manager.IsEditingElsewhere)
        {
            _manager.Close();
        }

        session.DraftChanged -= OnDraftChanged;
        session.Dispose();
        Session = null;
        ReleasePictures([]);
        ResetPanels();
    }

    private void OnDraftChanged(object? sender, EventArgs e) => Rebuild();
}
