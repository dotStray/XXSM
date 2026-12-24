namespace Xxsm.Desktop.ViewModels;

public sealed partial class ModInstallViewModel
{

    /// <summary>Goes on with a mod for another game, into the selected game's Mods folder.</summary>
    /// <returns>A task that completes when the download has started or the file choice is up.</returns>
    [RelayCommand]
    public Task InstallHereAnywayAsync()
    {
        if (_otherGamePage is not { } page)
        {
            return Task.CompletedTask;
        }

        ClearOtherGame();
        GoOnWith(page);

        return Task.CompletedTask;
    }

    /// <summary>Switches to the game the mod is for, and opens the mod there.</summary>
    /// <returns>A task that completes when the other game is loaded and the mod is on its way.</returns>
    [RelayCommand]
    public async Task SwitchToOtherGameAsync()
    {
        if (_otherGamePage is not { } page || _otherGameId is not { } gameId)
        {
            return;
        }

        Close();
        await switchGame(gameId).ConfigureAwait(true);
        await OpenFromGameBananaAsync(page.ModId, null, null, CancellationToken.None).ConfigureAwait(true);
    }

    private void ClearOtherGame()
    {
        _otherGamePage = null;
        _otherGameId = null;
        IsOtherGame = false;
        OtherGameText = null;
        CanSwitchToOtherGame = false;
        SwitchToOtherGameText = null;
    }

    /// <summary>Whether GameBanana lists the mod under a game other than the selected one, by its names.</summary>
    private bool IsForAnotherGame(GameBananaMod page) =>
        page.GameName is { Length: > 0 } theirs
        && game.DisplayName is { Length: > 0 } ours
        && !GameBananaGameNames.IsSame(theirs, page.GameShortName, ours, game.Data?.Game.ShortName);

    private void PauseForOtherGame(GameBananaMod page)
    {
        var theirs = page.GameName!.Trim();
        var installed = installedGameNamed(theirs);
        _otherGamePage = page;
        _otherGameId = installed?.GameId;
        GameBananaNote = null;
        OtherGameText = text.Format(nameof(Strings.GameBanana_OtherGame_Body), theirs, game.DisplayName ?? string.Empty);
        CanSwitchToOtherGame = _otherGameId is not null;
        SwitchToOtherGameText = text.Format(nameof(Strings.GameBanana_OtherGame_Switch), installed?.DisplayName ?? theirs);
        IsOtherGame = true;
        RaiseCounts();

        logger.Information(
            "GameBanana mod {ModId} is listed under {TheirGame}, not the selected {OurGame}; asked before downloading",
            page.ModId, theirs, game.DisplayName);
    }

    /// <summary>Says the selected game has no Mods folder, where an install would otherwise stop without a word.</summary>
    private void ReportNoModsFolder()
    {
        notifications.Add(
            NotificationSeverity.Warning,
            text[nameof(Strings.GameBanana_Prompt_Heading)],
            text[nameof(Strings.FirstRun_Done_NoFolder)]);
    }

    /// <summary>Opens the panel asking for a mod's address; nothing is fetched until <em>Get it</em>.</summary>
    /// <param name="targetVariantId">A character to file it under, overriding the sorter, or null.</param>
    /// <param name="targetDisplayName">That character's name, for the title.</param>
    /// <param name="address">An address to put in the box already, or null for an empty one.</param>
    public void AskForAddress(
        string? targetVariantId, string? targetDisplayName, string? address = null)
    {
        Close();

        _askTargetVariantId = targetVariantId;
        TargetName = targetDisplayName;
        AddressInput = address ?? string.Empty;
        AddressProblem = NeedsModsFolder
            ? text.Format(nameof(Strings.GameBanana_Prompt_NoFolder), game.DisplayName ?? string.Empty)
            : null;
        IsAskingForAddress = true;
        IsOpen = true;
        OnPropertiesChanged(nameof(NeedsModsFolder), nameof(CanSubmitAddress));
        RaiseCounts();
    }

    /// <summary>A paste with nothing focused: a GameBanana address opens the prompt with it in the box.</summary>
    /// <param name="targetVariantId">A character to file it under, or null to let auto-sort decide.</param>
    /// <param name="targetDisplayName">That character's name, for the title.</param>
    /// <param name="cancellationToken">Cancels reading the clipboard.</param>
    /// <returns>A task that completes when the prompt is up, or the reason it is not is.</returns>
    public async Task PasteAddressAsync(
        string? targetVariantId, string? targetDisplayName, CancellationToken cancellationToken)
    {
        var pasted = await clipboardText.ReadAsync(cancellationToken).ConfigureAwait(true);

        if (GameBananaUrl.FindModId(pasted) is not { } modId)
        {
            notifications.Add(
                NotificationSeverity.Information,
                text[nameof(Strings.GameBanana_Prompt_Heading)],
                text[nameof(Strings.GameBanana_Paste_NotFound)]);

            return;
        }

        AskForAddress(targetVariantId, targetDisplayName, GameBananaUrl.ForMod(modId));
    }

    /// <summary>Reads the address in the prompt and gets on with the install.</summary>
    /// <returns>A task that completes when the card is on screen, or the reason is.</returns>
    [RelayCommand]
    public Task SubmitAddressAsync()
    {
        if (NeedsModsFolder)
        {
            AddressProblem = text.Format(nameof(Strings.GameBanana_Prompt_NoFolder), game.DisplayName ?? string.Empty);

            return Task.CompletedTask;
        }

        if (GameBananaUrl.FindModId(AddressInput) is not { } modId)
        {
            AddressProblem = GameBananaUrl.IsFileAddress(AddressInput)
                ? text[nameof(Strings.GameBanana_Prompt_FileAddress)]
                : text[nameof(Strings.ModInstall_Url_NotGameBanana)];

            return Task.CompletedTask;
        }

        var target = _askTargetVariantId;
        var name = TargetName;
        IsAskingForAddress = false;

        return OpenFromGameBananaAsync(modId, target, name, CancellationToken.None);
    }

    /// <summary>Reads a GameBanana page, downloads its file and shows the ordinary install card, filled in.</summary>
    /// <remarks>A copy already running, listed or installed is used or asked about first.</remarks>
    /// <param name="modId">The mod id, as <see cref="GameBananaUrl.FindModId"/> read it.</param>
    /// <param name="targetVariantId">A character to file it under, overriding the sorter, or null.</param>
    /// <param name="targetDisplayName">That character's name, for the title.</param>
    /// <param name="cancellationToken">Cancels the look-up and the download.</param>
    /// <param name="again">True to download it even when installed or listed already.</param>
    /// <returns>A task that completes when the card is on screen, or the reason is.</returns>
    public async Task OpenFromGameBananaAsync(
        long modId,
        string? targetVariantId,
        string? targetDisplayName,
        CancellationToken cancellationToken,
        bool again = false)
    {
        if (game.Data is null)
        {
            return;
        }

        if (game.ModsDirectory is not { Length: > 0 })
        {
            ReportNoModsFolder();

            return;
        }

        Reset();
        var opening = _opening;

        SourceName = GameBananaUrl.ForMod(modId);
        TargetName = targetDisplayName;
        _askTargetVariantId = targetVariantId;
        IsReading = true;
        IsOpen = true;

        // An update that cannot be hidden closes the card as it opens.
        if (opening != _opening)
        {
            return;
        }

        RaiseCounts();

        if (!again)
        {
            var copies = await _copies
                .FindAsync(modId, game.GameId, game.Inventory, cancellationToken)
                .ConfigureAwait(true);

            if (opening != _opening)
            {
                return;
            }

            if (copies.Download is { IsRunning: true } running)
            {
                IsReading = false;
                Attach(running);

                return;
            }

            if (copies.Download is { } ready)
            {
                IsReading = false;
                await OpenFromDownloadAsync(ready.Id, cancellationToken).ConfigureAwait(true);

                // The card may have been closed, or opened on something else, while the archive was read.
                if (AttachedDownloadId == ready.Id)
                {
                    GameBananaNote = text[nameof(Strings.GameBanana_Already_Downloaded)];
                }

                return;
            }

            if (copies.IsInstalled)
            {
                ShowAlreadyInstalled(modId, copies.Installed);

                return;
            }
        }

        IsReading = true;
        GameBananaNote = text[nameof(Strings.GameBanana_Prompt_Reading)];
        RaiseCounts();

        GameBananaMod? page = null;

        // With the panel's own token, so Cancel really stops the page read.
        var ran = await ReadAsync(
            opening,
            text[nameof(Strings.GameBanana_Prompt_Heading)],
            async ct => page = await gameBanana.GetModAsync(modId, cancellationToken: ct).ConfigureAwait(true),
            cancellationToken).ConfigureAwait(true);

        if (opening != _opening)
        {
            return;
        }

        if (!ran || page is null)
        {
            GameBananaNote = null;
            IsOpen = false;
            Reset();
            RaiseCounts();

            return;
        }

        // Listed under another game: asked before anything downloads into this one.
        if (IsForAnotherGame(page))
        {
            PauseForOtherGame(page);

            return;
        }

        GoOnWith(page);
    }

    private void GoOnWith(GameBananaMod page)
    {
        // Several files: the user chooses before anything downloads.
        if (page is { HasFileChoice: true, IsUnavailable: false })
        {
            GameBananaNote = null;
            _choosingPage = page;
            FileChooser.Show(page);
            IsChoosingFile = true;
            RaiseCounts();

            return;
        }

        StartDownload(page, file: null);
    }

    partial void OnIsAskingForAddressChanged(bool value)
    => OnPropertiesChanged(nameof(IsEmpty), nameof(Heading), nameof(HasSummary));
}
