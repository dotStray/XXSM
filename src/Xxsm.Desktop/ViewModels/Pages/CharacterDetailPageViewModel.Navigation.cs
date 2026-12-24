namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>A details box as it is stored: trimmed, and an empty box is no value at all.</summary>
    private static string? Detail(string text) => text.Trim() is { Length: > 0 } value ? value : null;

    /// <summary>Shows a character: called by the shell each time the grid opens one.</summary>
    /// <param name="character">The tile that was opened.</param>
    public void Show(CharacterTileViewModel character) => Show(character, selectPath: null, skin: null);

    /// <summary>Shows a character, on one skin's tab, with one mod selected, in one rebuild of the rows.</summary>
    /// <param name="character">The tile to show.</param>
    /// <param name="selectPath">The mod to select, or null for none.</param>
    /// <param name="skin">The skin whose tab to open on, or null for the character's own.</param>
    /// <param name="refresh">Keep the current selection, filters and edits while refreshing the pack.</param>
    private void Show(CharacterTileViewModel character, string? selectPath, string? skin, bool refresh = false)
    {
        ArgumentNullException.ThrowIfNull(character);

        _portraitHandle?.Dispose();
        _portraitHandle = null;
        Portrait = null;

        var showAll = refresh && IsShowingAllSkins;
        _character = character;
        if (!refresh)
        {
            _selectedRows = [];
            _editing = null;
            SearchText = string.Empty;
            StatusFilter = ModStatusFilter.All;
            SortMode = ModSortMode.Name;
        }

        MovePicker.Cancel();
        PendingConfirmationMessage = null;
        _pendingConfirmation = null;

        ReleaseSkinPortraits();
        SkinFilters.Clear();

        if (character.Family.Count > 1)
        {
            SkinFilters.Add(new SkinFilterViewModel(null, Text[nameof(Strings.CharacterDetail_Skins_All)]));

            CollectionItems.Append(
                SkinFilters,
                character.Family,
                member => new SkinFilterViewModel(member.InternalName, member.DisplayName));
        }

        // The setter does nothing when the value is unchanged, so RebuildRows below runs regardless.
        SelectedSkinFilter = SkinFilters.FirstOrDefault(filter => string.Equals(
                                 filter.InternalName,
                                 showAll ? null : skin ?? character.Variant?.InternalName,
                                 StringComparison.OrdinalIgnoreCase))
                             ?? SkinFilters.FirstOrDefault();

        EditTargets.Clear();

        IReadOnlyList<MergedVariant> editable = character.Family.Count > 0
            ? character.Family
            : character.Variant is { } only ? [only] : [];

        CollectionItems.Append(EditTargets, editable, member => new CharacterEditTargetViewModel(
                Text.Format(nameof(Strings.CharacterDetail_EditCharacter), member.DisplayName),
                new RelayCommand(() => _manager.Edit(member))));

        OnPropertiesChanged(
            nameof(Heading), nameof(Initial), nameof(HasCharacter), nameof(IsPlace), nameof(HasSkinFilters),
            nameof(IsShowingAllSkins));
        if (!refresh)
        {
            RaiseSelectionChanged();
            _reselectPath = selectPath;
        }

        RebuildRows();

        if (_game.Data is { } data && character.Variant is { } variant)
        {
            Track(LoadPortraitAsync(data, variant));
            Track(LoadSkinPortraitsAsync(data, character));
        }

        // The rows came from the last scan: show at once, then rescan to correct them. A pack reload already rescans.
        if (!refresh)
        {
            Track(_rescan(ActivationToken));
        }
    }

    /// <summary>Returns to the character grid; with the Character Manager open, closes that first.</summary>
    [RelayCommand]
    private void Back()
    {
        if (_manager.IsOpen)
        {
            _manager.Close();
            return;
        }

        _goBack();
    }

    /// <summary>Reads the character again after the data reloaded, keeping the tab; if gone, to the grid.</summary>
    private void RefreshCharacter()
    {
        if (_character is not { } shown || _game.Data is not { } data)
        {
            return;
        }

        if (shown.IsPlace)
        {
            RebuildRows();
            return;
        }

        if (FindAgain(shown, data) is not { } match)
        {
            _goBack();
            return;
        }

        Show(match, null, SelectedSkinFilter?.InternalName, refresh: true);
    }

    /// <summary>Shows the character this page was left on again, read afresh, as it was left.</summary>
    /// <returns>False when there is nothing to come back to: no character was open, or it is gone.</returns>
    public bool Resume()
    {
        if (_character is not { } shown || _game.Data is not { } data)
        {
            return false;
        }

        if ((shown.IsPlace ? shown : FindAgain(shown, data)) is not { } match)
        {
            return false;
        }

        var wasShowingAll = IsShowingAllSkins;
        var skin = SelectedSkinFilter?.InternalName;
        var search = SearchText;
        var status = StatusFilter;
        var sort = SortMode;

        Show(match);
        ReturnToSkin(wasShowingAll, skin);

        SearchText = search;
        StatusFilter = status;
        SortMode = sort;

        return true;
    }

    /// <summary>Shows whichever page holds a mod, with that mod selected and its skin's tab chosen.</summary>
    /// <param name="modFolder">The mod's own folder, as the last scan found it.</param>
    /// <param name="activate">Puts the page on screen once the mod and its tile have been found.</param>
    /// <returns>False when the last scan has no such mod, and nothing changed.</returns>
    public bool ShowMod(string modFolder, Action? activate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolder);

        if (_game.Data is not { } data
            || _game.Inventory is not { } inventory
            || inventory.AllMods.FirstOrDefault(mod => PathComparer.AreEqual(mod.Path, modFolder)) is not { } mod
            || TileHolding(mod, inventory, data) is not { } tile)
        {
            return false;
        }

        // A skin's mod is under that skin's tab, not the base character's.
        var member = tile.Family.FirstOrDefault(variant =>
            string.Equals(variant.ModFilesName, mod.VariantFolderName, StringComparison.OrdinalIgnoreCase));

        activate?.Invoke();
        Show(tile, mod.Path, member?.InternalName);

        return true;
    }

    /// <summary>The tile a mod is shown under: Unsorted, Others, or its character's as the grid builds it.</summary>
    private CharacterTileViewModel? TileHolding(InstalledMod mod, ModsInventory inventory, GameData data)
    {
        var unsorted = Xxsm.Packs.Sorting.UnsortedMods.Find(inventory, data);

        if (unsorted.Any(loose => PathComparer.AreEqual(loose.Path, mod.Path)))
        {
            return CharacterTileViewModel.Unsorted(unsorted.Count, unsorted.Count(loose => loose.IsEnabled), Text);
        }

        if (Xxsm.Packs.Sorting.UnsortedMods.OthersFolder(inventory, data) is { } others
            && others.Mods.Any(other => PathComparer.AreEqual(other.Path, mod.Path)))
        {
            return CharacterTileViewModel.Others(others.Mods.Count, others.EnabledCount, others.Path, Text);
        }

        var tiles = CharactersPageViewModel.Build(
            data, inventory, _game.SkinDisplayMode, Text, new CharacterGridQuery { IncludeHidden = true });

        var match = tiles.FirstOrDefault(tile => tile.Family.Any(member =>
            string.Equals(member.ModFilesName, mod.VariantFolderName, StringComparison.OrdinalIgnoreCase)));

        foreach (var tile in tiles.Where(tile => !ReferenceEquals(tile, match)))
        {
            tile.Dispose();
        }

        return match;
    }

    /// <summary>The character's tile as the grid would build it now, or null when it is gone.</summary>
    private CharacterTileViewModel? FindAgain(CharacterTileViewModel shown, GameData data)
    {
        var tiles = CharactersPageViewModel.Build(
            data, _game.Inventory, _game.SkinDisplayMode, Text, new CharacterGridQuery { IncludeHidden = true });

        var match = tiles.FirstOrDefault(tile =>
                        string.Equals(tile.InternalName, shown.InternalName, StringComparison.OrdinalIgnoreCase))
                    ?? tiles.FirstOrDefault(tile => tile.Family.Any(member =>
                        string.Equals(member.InternalName, shown.Variant?.InternalName, StringComparison.OrdinalIgnoreCase)));

        foreach (var tile in tiles.Where(tile => !ReferenceEquals(tile, match)))
        {
            tile.Dispose();
        }

        return match;
    }

    /// <summary>Puts back the skin tab the user was on, which <c>Show</c> does not know.</summary>
    private void ReturnToSkin(bool wasShowingAll, string? skin) =>
        SelectedSkinFilter = wasShowingAll
            ? SkinFilters.FirstOrDefault()
            : SkinFilters.FirstOrDefault(filter =>
                  string.Equals(filter.InternalName, skin, StringComparison.OrdinalIgnoreCase))
              ?? SelectedSkinFilter;
}
