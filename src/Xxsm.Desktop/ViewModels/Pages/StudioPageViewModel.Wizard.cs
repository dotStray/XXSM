namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <summary>Whether an icon has been chosen.</summary>
    public bool HasNewGameIcon => NewGameIcon is not null;

    /// <summary>Whether a Mods folder has been chosen.</summary>
    public bool HasNewGameModsFolder => NewGameModsFolder is not null;

    /// <summary>Whether the game can be created: it has a name.</summary>
    public bool CanCreateGame => NewGameName.Trim().Length > 0;

    /// <summary>Whether there is a next step, and the name that gates it has been given.</summary>
    public bool CanWizardNext => WizardStep < WizardSteps && CanCreateGame;

    /// <summary>Whether there is a step before this one.</summary>
    public bool CanWizardBack => WizardStep > 1;

    /// <summary>Whether the name step is showing.</summary>
    public bool IsWizardStep1 => WizardStep == 1;

    /// <summary>Whether the short name and importer step is showing.</summary>
    public bool IsWizardStep2 => WizardStep == 2;

    /// <summary>Whether the icon and Mods folder step is showing.</summary>
    public bool IsWizardStep3 => WizardStep == 3;

    /// <summary>"Step 2 of 3".</summary>
    public string WizardStepText => Text.Format(nameof(Strings.Studio_Wizard_Step), WizardStep, WizardSteps);

    // Wizard commands

    /// <summary>Opens the new-game wizard, empty.</summary>
    [RelayCommand]
    public void OpenNewGame()
    {
        NewGameName = string.Empty;
        NewGameShortName = string.Empty;
        NewGameImporter = string.Empty;
        NewGameIcon = null;
        NewGameModsFolder = null;
        WizardStep = 1;
        IsNewGameOpen = true;
    }

    /// <summary>Closes the wizard without creating anything.</summary>
    [RelayCommand]
    public void CancelNewGame() => IsNewGameOpen = false;

    /// <summary>Moves to the wizard's next step.</summary>
    [RelayCommand]
    public void WizardNext()
    {
        if (CanWizardNext)
        {
            WizardStep++;
        }
    }

    /// <summary>Moves to the wizard's previous step.</summary>
    [RelayCommand]
    public void WizardBack()
    {
        if (CanWizardBack)
        {
            WizardStep--;
        }
    }

    /// <summary>Chooses the game's Mods folder.</summary>
    [RelayCommand]
    public Task BrowseNewGameModsAsync() =>
        _runner.RunAsync(
            Heading,
            async ct =>
            {
                var folder = await _picker
                    .PickFolderAsync(Text[nameof(Strings.Studio_Wizard_PickMods)], NewGameModsFolder, ct)
                    .ConfigureAwait(true);

                if (folder is not null)
                {
                    NewGameModsFolder = folder;
                }
            },
            ActivationToken);

    /// <summary>Chooses a picture for the game's icon.</summary>
    [RelayCommand]
    public Task BrowseNewGameIconAsync() =>
        _runner.RunAsync(
            Heading,
            async ct =>
            {
                var file = await _picker
                    .PickFileAsync(
                        Text[nameof(Strings.Studio_Wizard_PickIcon)],
                        [new FileTypeFilter(Text[nameof(Strings.Studio_Wizard_Images)], StudioDraftStore.ImageExtensions)],
                        null,
                        ct)
                    .ConfigureAwait(true);

                if (file is not null)
                {
                    NewGameIcon = file;
                }
            },
            ActivationToken);

    /// <summary>Creates the game's draft and opens it.</summary>
    [RelayCommand]
    public Task CreateGameAsync()
    {
        if (!CanCreateGame)
        {
            return Task.CompletedTask;
        }

        var request = new NewGame
        {
            DisplayName = NewGameName.Trim(),
            ShortName = Blank(NewGameShortName),
            Importer = Blank(NewGameImporter),
            ModsDirectory = NewGameModsFolder,
        };
        var icon = NewGameIcon;

        return RunBusyAsync(
            Text[nameof(Strings.Studio_Creating)],
            async ct =>
            {
                if (!await SaveOpenDraftAsync().ConfigureAwait(true))
                {
                    return;
                }

                var installed = await _installer.ListInstalledAsync(ct).ConfigureAwait(true);
                var drafts = await _store.ListAsync(ct).ConfigureAwait(true);

                var draft = PackDrafts.Create(
                    request,
                    [.. installed.Select(p => p.GameId), .. drafts.Select(d => d.GameId)],
                    _time.GetUtcNow());

                await _store.CreateAsync(draft, ct).ConfigureAwait(true);

                IsNewGameOpen = false;

                if (icon is not null)
                {
                    // The draft exists by now: a picture that cannot be copied costs only the icon.
                    try
                    {
                        var relative = await _store.StoreImageAsync(draft.GameId, "_game", icon, ct).ConfigureAwait(true);
                        draft = DraftEdits.EditGame(draft, new GameEdit { Icon = EditField<string>.To(relative) });
                        await _store.WriteAsync(draft, ct).ConfigureAwait(true);
                    }
                    catch (ModOperationException ex)
                    {
                        _notifications.Add(NotificationSeverity.Warning, request.DisplayName, ex.Message);
                    }
                }

                Open(draft);
            });
    }
}
