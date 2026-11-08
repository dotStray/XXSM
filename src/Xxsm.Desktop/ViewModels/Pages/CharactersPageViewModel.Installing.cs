namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharactersPageViewModel
{

    /// <summary>Reads a dropped folder or archive and shows what it would install.</summary>
    /// <param name="source">The folder or archive that was dropped.</param>
    /// <param name="tile">The character it was dropped on, which overrides the sorter, or null for the grid.</param>
    public Task DropAsync(string source, CharacterTileViewModel? tile)
    {
        IsDragOver = false;

        // Dropped on the Unsorted or Others tile is dropped on no character.
        var target = tile is { IsPlace: false } ? tile : null;

        return string.IsNullOrWhiteSpace(source)
            ? Task.CompletedTask
            : _install.OpenAsync(source, target?.InternalName, target?.DisplayName, ActivationToken);
    }

    /// <summary>Chooses a mod folder, or a folder of mods, and reads it.</summary>
    [RelayCommand]
    private async Task AddFromFolderAsync() =>
        await _runner.RunAsync(Heading, ct => _install.PickFolderAsync(null, null, ct), ActivationToken);

    /// <summary>Opens the install panel asking for a GameBanana address; auto-sort chooses the character.</summary>
    [RelayCommand]
    private void AddFromGameBanana() => _install.AskForAddress(null, null);

    /// <summary>A paste on the grid with nothing focused: a GameBanana address opens the prompt.</summary>
    /// <returns>A task that completes when the address has been read, or refused.</returns>
    public Task PasteAddressAsync() =>
        _pasteStartsLookup && CanAddFromGameBanana && !IsAnyPanelOpen
            ? _install.PasteAddressAsync(null, null, ActivationToken)
            : Task.CompletedTask;

    /// <summary>Reads what XXSM is allowed to do with GameBanana, for the entries that depend on it.</summary>
    private async Task ReadGameBananaSettingsAsync()
    {
        var gameBanana = (await _settings.ReadAsync(ActivationToken).ConfigureAwait(true)).GameBanana;

        CanAddFromGameBanana = gameBanana.Enabled && gameBanana.AddFromUrlOrDefault;
        _pasteStartsLookup = gameBanana.Enabled && gameBanana.PasteStartsLookupOrDefault;

        // Rebuilt only when it changes, or every portrait reloads for nothing.
        if (_showsUpdates != gameBanana.Enabled)
        {
            _showsUpdates = gameBanana.Enabled;
            RebuildTiles();
        }
    }

    /// <summary>Chooses a mod archive from the file picker and reads it.</summary>
    [RelayCommand]
    private async Task AddFromArchiveAsync() =>
        await _runner.RunAsync(Heading, ct => _install.PickArchiveAsync(null, null, ct), ActivationToken);

    /// <summary>Shows what auto-sort would do for one character: mods to move out of it and into it.</summary>
    [RelayCommand]
    private Task SortCharacterAsync(CharacterTileViewModel? tile) =>
        tile switch
        {
            null => Task.CompletedTask,
            { IsUnsorted: true } => _sortReview.OpenUnsortedAsync(ActivationToken),
            { IsOthers: true } => _sortReview.OpenOthersAsync(ActivationToken),
            _ => _sortReview.OpenAsync(tile.InternalName, tile.DisplayName, ActivationToken),
        };
}
