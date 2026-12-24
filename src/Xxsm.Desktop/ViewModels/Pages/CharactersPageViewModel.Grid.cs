namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharactersPageViewModel
{

    /// <summary>Rebuilds the filter chips, unless the same game data is current, so selected chips survive.</summary>
    private void RebuildFilterGroups()
    {
        if (ReferenceEquals(_game.Data, _filterGroupsBuiltFor))
        {
            return;
        }

        _filterGroupsBuiltFor = _game.Data;
        AttributeFilterGroups.Clear();

        if (_game.Data is not { } data || data.Game.Attributes is not { Count: > 0 } attributes)
        {
            OnPropertyChanged(nameof(HasAttributeFilters));
            return;
        }

        foreach (var (id, definition) in attributes)
        {
            var values = AttributeValues(data, id, definition)
                .Select(value => new AttributeFilterValueViewModel(value.Id, value.DisplayName, RebuildTiles))
                .ToList();

            if (values.Count == 0)
            {
                continue;
            }

            AttributeFilterGroups.Add(new AttributeFilterGroupViewModel(
                id, definition.DisplayName is { Length: > 0 } name ? name : id, values));
        }

        OnPropertyChanged(nameof(HasAttributeFilters));
    }

    private void RebuildTiles()
    {
        // The last hidden character was shown again: the chip and the mode go.
        if (ShowHidden && HiddenCount == 0)
        {
            ShowHidden = false;
            return;
        }

        // The same for the last update dealt with, or GameBanana switched off.
        if (UpdatesOnly && !HasUpdateMarks)
        {
            UpdatesOnly = false;
            return;
        }

        foreach (var tile in Tiles)
        {
            tile.Dispose();
        }

        Tiles.Clear();

        if (_game.Data is { } data)
        {
            var query = new CharacterGridQuery
            {
                SearchText = SearchText,
                AttributeFilters = AttributeFilterGroups.ToDictionary(
                    group => group.Id, group => group.SelectedIds, StringComparer.OrdinalIgnoreCase),
                SortMode = SortMode,
                SortDescending = SortDescending,
                PinnedInternalNames = _game.PinnedCharacters,
                IncludeHidden = ShowHidden,
                CountUpdates = _showsUpdates,
                UpdatesOnly = UpdatesOnly,
            };

            foreach (var tile in Build(data, _game.Inventory, _game.SkinDisplayMode, Text, query, _portraits))
            {
                Tiles.Add(tile);
                Track(tile.LoadPortraitAsync());
            }

            // Unsorted then Others, last, and only while nothing is looking for a character.
            if (!IsSearchingOrFiltering && _game.Inventory is { } inventory)
            {
                if (Xxsm.Packs.Sorting.UnsortedMods.Find(inventory, data) is { Count: > 0 } unsorted)
                {
                    AddPlace(CharacterTileViewModel.Unsorted(
                        unsorted.Count,
                        unsorted.Count(mod => mod.IsEnabled),
                        Text,
                        _showsUpdates ? unsorted.Count(HasUpdate) : 0));
                }

                if (Xxsm.Packs.Sorting.UnsortedMods.OthersFolder(inventory, data) is { Mods.Count: > 0 } others)
                {
                    AddPlace(CharacterTileViewModel.Others(
                        others.Mods.Count,
                        others.EnabledCount,
                        others.Path,
                        Text,
                        _showsUpdates ? others.Mods.Count(HasUpdate) : 0));
                }
            }
        }

        OnPropertiesChanged(
            nameof(HasPack), nameof(IsWithoutPack), nameof(HasTiles), nameof(IsEmptyPack), nameof(IsNoMatches), nameof(HasActiveFilter),
            nameof(CountText), nameof(HiddenCount), nameof(HasHidden), nameof(ShowHiddenText), nameof(UpdateModCount),
            nameof(HasUpdateMarks), nameof(UpdatesOnlyText));
    }

    private void AddPlace(CharacterTileViewModel place)
    {
        if (UpdatesOnly && !place.HasUpdates)
        {
            place.Dispose();
            return;
        }

        Tiles.Add(place);
    }

    /// <summary>Turns the merged game data into tiles, filtered, sorted and pinned. Pure, for tests.</summary>
    /// <param name="data">The merged pack and overlay.</param>
    /// <param name="inventory">What is on disk, or null when the folder has not been scanned.</param>
    /// <param name="mode">Grouped or separate.</param>
    /// <param name="text">The interface's wording, for what a tile says.</param>
    /// <param name="query">Search, filters, sort and pins. Defaults to none of any of them.</param>
    /// <param name="portraits">The portrait cache tiles load from, or null to leave initials.</param>
    /// <returns>The tiles, filtered and ordered.</returns>
    internal static IReadOnlyList<CharacterTileViewModel> Build(
        GameData data,
        ModsInventory? inventory,
        SkinDisplayMode mode,
        ITextCatalogue text,
        CharacterGridQuery? query = null,
        IPortraitCache? portraits = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(text);

        var effectiveQuery = query ?? CharacterGridQuery.Default;
        var counts = InventoryFolders.ByName(inventory);

        var shown = effectiveQuery.IncludeHidden ? data.Variants : data.VisibleVariants;

        // A skin of a hidden base, or a hidden skin while hidden ones show, gets a tile of its own.
        var tiles = (mode == SkinDisplayMode.Separate
                ? shown.Select(variant =>
                    Tile(variant, [variant], counts, text, data, portraits, effectiveQuery))
                : shown
                    .Where(variant => IsFamilyTile(data, variant) || variant.Hidden || !HasVisibleBase(data, variant))
                    .Select(variant => IsFamilyTile(data, variant) && !variant.Hidden
                        ? Tile(variant, VisibleFamily(data, variant), counts, text, data, portraits, effectiveQuery)
                        : Tile(variant, [variant], counts, text, data, portraits, effectiveQuery)))
            .Where(tile => Matches(tile, effectiveQuery))
            .Where(tile => !effectiveQuery.UpdatesOnly || tile.HasUpdates);

        // Pinned lead either way; ties on mod count stay A to Z.
        var pinnedFirst = tiles.OrderByDescending(tile => tile.IsPinned);
        var descending = effectiveQuery.SortDescending;

        var ordered = effectiveQuery.SortMode == CharacterSortMode.ModCount
            ? (descending
                    ? pinnedFirst.ThenByDescending(tile => tile.ModCount)
                    : pinnedFirst.ThenBy(tile => tile.ModCount))
                .ThenBy(tile => tile.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(tile => tile.InternalName, StringComparer.OrdinalIgnoreCase)
            : descending
                ? pinnedFirst
                    .ThenByDescending(tile => tile.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenByDescending(tile => tile.InternalName, StringComparer.OrdinalIgnoreCase)
                : pinnedFirst
                    .ThenBy(tile => tile.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(tile => tile.InternalName, StringComparer.OrdinalIgnoreCase);

        return [.. ordered];
    }

    /// <summary>The values the chips for one attribute come from: declared, or observed for a number.</summary>
    private static IEnumerable<(string Id, string DisplayName)> AttributeValues(
        GameData data, string attributeId, AttributeDefinition definition)
    {
        if (definition.Values is { Count: > 0 } declared)
        {
            return declared.Select(value =>
                (value.Id, value.DisplayName is { Length: > 0 } name ? name : value.Id));
        }

        return data.VisibleVariants
            .SelectMany(variant => variant.Attributes.TryGetValue(attributeId, out var value) ? value.Ids : [])
            .Distinct(StringComparer.Ordinal)
            .OrderBy(id => double.TryParse(id, NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
                ? n
                : double.MaxValue)
            .Select(id => (id, id));
    }

    private static bool Matches(CharacterTileViewModel tile, CharacterGridQuery query)
    {
        if (query.SearchText is { Length: > 0 } search
            && tile.DisplayName.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0)
        {
            return false;
        }

        foreach (var (attributeId, selected) in query.AttributeFilters)
        {
            if (selected.Count == 0)
            {
                continue;
            }

            if (tile.Variant is not { } variant
                || !variant.Attributes.TryGetValue(attributeId, out var value)
                || !value.Ids.Any(selected.Contains))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Whether a variant heads a tile in grouped mode: its family's default, or alone in it.</summary>
    private static bool IsFamilyTile(GameData data, MergedVariant variant) =>
        variant.IsDefaultVariant || data.GetFamily(variant.FamilyId).Count == 0;

    /// <summary>Whether a skin has a visible base character whose tile it is folded into.</summary>
    private static bool HasVisibleBase(GameData data, MergedVariant variant) =>
        data.GetFamily(variant.FamilyId)
            .Any(member => member.IsDefaultVariant && !member.Hidden && !ReferenceEquals(member, variant));

    private static List<MergedVariant> VisibleFamily(GameData data, MergedVariant variant)
    {
        var members = data.GetFamily(variant.FamilyId).Where(member => !member.Hidden).ToList();

        return members.Count == 0 ? [variant] : members;
    }

    private static CharacterTileViewModel Tile(
        MergedVariant variant,
        IReadOnlyList<MergedVariant> family,
        Dictionary<string, VariantFolder> folders,
        ITextCatalogue text,
        GameData data,
        IPortraitCache? portraits,
        CharacterGridQuery query)
    {
        var total = 0;
        var enabled = 0;
        var updates = 0;
        var clashing = new List<string>();
        string? path = null;

        foreach (var member in family)
        {
            if (!folders.TryGetValue(member.ModFilesName, out var found))
            {
                continue;
            }

            total += found.Mods.Count;
            enabled += found.EnabledCount;

            // Per character or outfit, not per tile: different models can both be on.
            if (found.EnabledCount > 1)
            {
                clashing.Add(member.DisplayName);
            }

            updates += query.CountUpdates ? found.Mods.Count(HasUpdate) : 0;

            // Never a path built here: the scan knows the real one, case and all.
            path ??= found.Path;
        }

        if (folders.TryGetValue(variant.ModFilesName, out var own))
        {
            path = own.Path;
        }

        var isPinned = query.PinnedInternalNames.Contains(variant.InternalName);

        return new CharacterTileViewModel(variant, family, total, enabled, text, path, isPinned, data, portraits)
        {
            UpdateCount = updates,
            ClashingVariants = clashing,
        };
    }

    /// <summary>Whether the last update check left this mod marked as having a newer version.</summary>
    internal static bool HasUpdate(InstalledMod mod) => mod.Config?.GameBanana?.UpdateAvailable == true;
}
