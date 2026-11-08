namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Reads a folder or archive dropped here, and shows what it would install into this character.</summary>
    /// <param name="source">The folder or archive that was dropped.</param>
    /// <returns>A task that completes when the confirm step is on screen.</returns>
    public Task DropAsync(string source)
    {
        IsDragOver = false;

        return string.IsNullOrWhiteSpace(source) || _character is null
            ? Task.CompletedTask
            : _install.OpenAsync(source, InstallTarget.Id, InstallTarget.Name, ActivationToken);
    }

    /// <summary>The character an install here goes into; none for Unsorted and Others.</summary>
    private (string? Id, string? Name) InstallTarget =>
        _character is null || _character.IsPlace ? (null, null) : (_character.InternalName, _character.DisplayName);

    /// <summary>Installs a mod folder, or a folder of mods, that the user picks under this character.</summary>
    [RelayCommand]
    private Task AddModFromFolderAsync() =>
        _character is null || _game.ModsDirectory is not { Length: > 0 }
            ? Task.CompletedTask
            : _runner.RunAsync(
                Heading, ct => _install.PickFolderAsync(InstallTarget.Id, InstallTarget.Name, ct), ActivationToken);

    /// <summary>Installs a mod archive the user picks under this character.</summary>
    [RelayCommand]
    private Task AddModFromArchiveAsync() =>
        _character is null || _game.ModsDirectory is not { Length: > 0 }
            ? Task.CompletedTask
            : _runner.RunAsync(
                Heading, ct => _install.PickArchiveAsync(InstallTarget.Id, InstallTarget.Name, ct), ActivationToken);

    /// <summary>Downloads the selected mod's newer version and shows what it changes, to confirm.</summary>
    [RelayCommand]
    private Task UpdateModAsync() =>
        SelectedRow is { } row ? _update.OpenAsync(row.Path) : Task.CompletedTask;

    /// <summary>Marks a mod as having an update without asking GameBanana, to see the mark.</summary>
    /// <param name="row">The row right-clicked.</param>
    /// <returns>A task that completes when the mark is on screen, or the reason it is not is.</returns>
    [RelayCommand]
    private async Task PretendUpdateForRowAsync(ModRowViewModel? row)
    {
        if (row is null || !CanPretendUpdate)
        {
            return;
        }

        await _runner.RunAsync(
            Heading,
            async ct =>
            {
                var marked = await _updates
                    .PretendAsync(row.Path, Text[nameof(Strings.CharacterDetail_PretendUpdate_Version)], ct)
                    .ConfigureAwait(true);

                if (!marked)
                {
                    _notifications.Add(
                        NotificationSeverity.Information,
                        Text[nameof(Strings.CharacterDetail_PretendUpdate)],
                        Text.Format(nameof(Strings.CharacterDetail_PretendUpdate_NotLinked), row.DisplayName));

                    return;
                }

                _reselectPath = row.Path;
                await _rescan(ct).ConfigureAwait(true);
            },
            ActivationToken).ConfigureAwait(true);
    }

    /// <summary>Whether the selected mod's address is one that can be read.</summary>
    public bool CanFetchMod =>
        CanFetchModDetails && GameBananaUrl.FindModId(EditModUrl) is not null;

    /// <summary>Opens the install panel asking for a GameBanana address, rather than reading the clipboard.</summary>
    [RelayCommand]
    private void AddModFromGameBanana()
    {
        if (_character is null)
        {
            return;
        }

        if (_character.IsPlace)
        {
            _install.AskForAddress(null, null);
        }
        else
        {
            _install.AskForAddress(_character.InternalName, _character.DisplayName);
        }
    }

    /// <summary>Reads the mod's page and does with it whatever the paste setting says.</summary>
    /// <returns>A task that completes when the panel is up, or the writing is done.</returns>
    [RelayCommand]
    private async Task FetchModDetailsAsync()
    {
        if (SelectedRow is not { } row || GameBananaUrl.FindModId(EditModUrl) is not { } modId)
        {
            return;
        }

        await _runner.RunAsync(
            Text[nameof(Strings.GameBanana_Fill_Heading)],
            ct => _fill.LinkAsync(row.Path, modId, ct),
            ActivationToken).ConfigureAwait(true);
    }

    /// <summary>A paste on the page with nothing focused: a GameBanana address opens the prompt for here.</summary>
    /// <returns>A task that completes when the address has been read, or refused.</returns>
    public Task PasteAddressAsync()
    {
        if (!_pasteStartsLookup || !CanAddFromGameBanana)
        {
            return Task.CompletedTask;
        }

        var target = _character is null or { IsPlace: true } ? null : _character;

        return _install.PasteAddressAsync(target?.InternalName, target?.DisplayName, ActivationToken);
    }

    /// <summary>Agrees that the selected mod's installed version is current, clearing the mark.</summary>
    [RelayCommand]
    private async Task DismissUpdateAsync()
    {
        if (SelectedRow is not { } row)
        {
            return;
        }

        await _runner.RunAsync(
            Heading,
            async ct =>
            {
                await _updates.AcceptAsync(row.Path, ct).ConfigureAwait(true);
                await _rescan(ct).ConfigureAwait(true);
            },
            ActivationToken).ConfigureAwait(true);
    }

    /// <summary>Reads what XXSM is allowed to do with GameBanana, for the buttons that depend on it.</summary>
    private async Task ReadGameBananaSettingsAsync()
    {
        var settings = await _settings.ReadAsync(ActivationToken).ConfigureAwait(true);
        var gameBanana = settings.GameBanana;

        CanAddFromGameBanana = gameBanana.Enabled && gameBanana.AddFromUrlOrDefault;
        _pasteStartsLookup = gameBanana.Enabled && gameBanana.PasteStartsLookupOrDefault;
        CanFetchModDetails = gameBanana.Enabled;
        CanPretendUpdate = gameBanana.Enabled && gameBanana.DeveloperTools;
        ShowsUpdates = gameBanana.Enabled;
    }

    /// <summary>Shows what auto-sort would do for this character, in both directions.</summary>
    [RelayCommand]
    private Task SortThisCharacterAsync() =>
        _character is null
            ? Task.CompletedTask
            : OpenSortReviewAsync(_character, ActivationToken);
}
