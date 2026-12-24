namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Tells the view model which rows the grid's selection holds; it cannot be bound.</summary>
    /// <param name="rows">Every currently selected row.</param>
    public void UpdateSelection(IReadOnlyList<ModRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        // Clearing the bound grid reports a temporary empty selection before the new rows arrive.
        if (_clearingRows)
        {
            return;
        }

        _selectedRows = rows;

        var picked = rows.Count > 1 ? rows.ToHashSet() : null;
        foreach (var row in Rows)
        {
            row.IsTicked = picked?.Contains(row) ?? rows.Contains(row);
        }

        RaiseSelectionChanged();
    }

    private void RaiseSelectionChanged()
    {
        OnPropertiesChanged(
            nameof(SelectedCount), nameof(SelectionCountText), nameof(HasSelection), nameof(IsSelectionBarVisible),
            nameof(SelectedRow), nameof(HasSelectedRow), nameof(FolderNameNotice), nameof(GameBananaLinkText));
        RaiseProfilesChanged();

        // Exact comparison on purpose: two mods can differ only by case on ext4.
        var same = SelectedRow is { } row && _editing is { } previous
            && string.Equals(row.SelectionKey, previous.Key, StringComparison.Ordinal)
            && SameFolder(row.Path, previous.Path)
            && (previous.Id is not { Length: > 0 } || previous.Id == row.Mod.Config?.Id);
        _editing = SelectedRow is { } current ? (current.SelectionKey, current.Path, current.Mod.Config?.Id) : null;

        if (!same || !IsEditDirty)
        {
            ResetEdits();
        }

        OnPropertyChanged(nameof(IsEditDirty));
        SaveEditsCommand.NotifyCanExecuteChanged();

        UpdatePreviewImage();
        Track(KeySwaps.LoadAsync(SelectedRow?.Path, same, ActivationToken));
        Track(LoadIniStateAsync(SelectedRow?.Path, ActivationToken));
    }

    private IReadOnlyList<ModRowViewModel> TargetRows(ModRowViewModel? clicked) =>
        HasSelection ? _selectedRows : clicked is not null ? [clicked] : [];

    private void RebuildRows()
    {
        // Remembered before the rows are thrown away, so the rescan reselects them.
        var reselect = _reselectPath ?? _editing?.Path;
        var toggleSource = _reselectPath is null && SelectedRow is { } selected
            && !string.IsNullOrWhiteSpace(selected.Mod.Config?.Id)
            && !Rows.Any(row => row != selected && row.Mod.Config?.Id == selected.Mod.Config.Id
                && StringComparer.Ordinal.Equals(row.SelectionKey, selected.SelectionKey))
            ? selected : null;
        _reselectPath = null;

        // A single row's exact path after any edit; else a key per row, which survives an enable's rename.
        var keep = reselect is null
            ? (IReadOnlyList<string>)[.. _selectedRows.Select(row => row.SelectionKey)]
            : [];

        _clearingRows = true;
        try
        {
            Rows.Clear();
        }
        finally
        {
            _clearingRows = false;
        }

        _totalModCount = 0;

        if (_character is { IsPlace: true } place && _game.Inventory is { } placeInventory && _game.Data is { } data)
        {
            var mods = place.IsOthers
                ? Xxsm.Packs.Sorting.UnsortedMods.OthersFolder(placeInventory, data)?.Mods ?? []
                : Xxsm.Packs.Sorting.UnsortedMods.Find(placeInventory, data);

            _totalModCount = mods.Count;

            foreach (var mod in Order(mods.Where(Matches)))
            {
                var where = place.IsOthers
                    ? null
                    : mod.VariantFolderName ?? Text[nameof(Strings.CharacterDetail_Unsorted_Loose)];

                Rows.Add(new ModRowViewModel(mod, Text, where));
            }
        }
        else if (_character is not null && _game.Inventory is { } inventory)
        {
            var byName = InventoryFolders.ByName(inventory);

            var family = SelectedSkinFilter?.InternalName is { } chosen
                ? _character.Family.Where(member => string.Equals(
                    member.InternalName, chosen, StringComparison.OrdinalIgnoreCase))
                : _character.Family;

            var skinOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            var folders = new List<VariantFolder>();

            foreach (var member in family)
            {
                if (byName.GetValueOrDefault(member.ModFilesName) is not { } folder ||
                    skinOf.ContainsKey(folder.Name))
                {
                    continue;
                }

                skinOf[folder.Name] = member.DisplayName;
                folders.Add(folder);
            }

            var mods = folders.SelectMany(folder => folder.Mods).ToList();

            _totalModCount = mods.Count;

            var filtered = mods.Where(Matches);

            var ordered = Order(filtered);

            var labelRows = IsShowingAllSkins;

            foreach (var mod in ordered)
            {
                var skin = labelRows && mod.VariantFolderName is { } folderName
                    ? skinOf.GetValueOrDefault(folderName)
                    : null;

                Rows.Add(new ModRowViewModel(mod, Text, skin));
            }
        }

        OnPropertiesChanged(nameof(HasNoMods), nameof(HasNoMatches), nameof(HasRows));

        RestoreSelection(reselect, keep, toggleSource);
    }

    /// <summary>Same folder including case: two siblings may have names that differ only by case.</summary>
    private static bool SameFolder(string first, string second) =>
        StringComparer.Ordinal.Equals(PathComparer.Normalize(first), PathComparer.Normalize(second));

    /// <summary>Puts the selection back after a rescan, as far as the mods are still there.</summary>
    /// <param name="path">The single row to keep, by its path after any rename, or null.</param>
    /// <param name="keys">A selection key per picked row, used when <paramref name="path"/> is null.</param>
    /// <param name="toggleSource">The previous row if its identity was unambiguous before the scan.</param>
    private void RestoreSelection(string? path, IReadOnlyList<string> keys, ModRowViewModel? toggleSource)
    {
        var selectedKeys = keys.Count == 0 ? null : keys.ToHashSet(PathComparer.Instance);
        var restored = path is { } one
            ? Rows.Where(row => SameFolder(row.Path, one)).ToList()
            : selectedKeys is null
                ? []
                : Rows.Where(row => selectedKeys.Contains(row.SelectionKey)).ToList();

        if (restored.Count == 0 && toggleSource is { } source && _editing is { } editing
            && SameFolder(source.Path, editing.Path) && _game.Inventory is { } inventory)
        {
            // Check the unfiltered inventory so a hidden copy cannot make a match look unique.
            var matches = inventory.AllMods
                .Where(mod => mod.Config?.Id == editing.Id && StringComparer.Ordinal.Equals(mod.Name, source.BareFolderName)
                    && SameFolder(Parent(mod), Parent(source.Mod)))
                .Take(2).ToList();
            if (matches is [var match] && match.IsEnabled != source.IsEnabled
                && Rows.FirstOrDefault(row => SameFolder(row.Path, match.Path)) is { } toggled)
            {
                _editing = (editing.Key, toggled.Path, editing.Id);
                restored.Add(toggled);
            }
        }

        _restoringSelection = true;

        try
        {
            CurrentRow = restored.Count > 0 ? restored[0] : null;
        }
        finally
        {
            _restoringSelection = false;
        }

        UpdateSelection(restored);

        if (restored.Count > 1)
        {
            SelectionRestoreRequested?.Invoke(this, restored);
        }

        static string Parent(InstalledMod mod) => mod.Path[..^mod.FolderName.Length];
    }

    /// <summary>Puts the rows in the toolbar's order, by name within it; unknown values sort last either way.</summary>
    private IEnumerable<InstalledMod> Order(IEnumerable<InstalledMod> mods)
    {
        var byName = mods.OrderBy(mod => mod.DisplayName, StringComparer.CurrentCultureIgnoreCase);

        return SortMode switch
        {
            ModSortMode.Status => By(mods, mod => mod.IsEnabled),
            ModSortMode.Author => KnownFirst(
                mod => mod.Config?.Author is { Length: > 0 },
                mod => mod.Config?.Author ?? string.Empty,
                StringComparer.CurrentCultureIgnoreCase),
            ModSortMode.DateAdded => KnownFirst(
                mod => mod.DateAdded is not null, mod => mod.DateAdded ?? default, null),
            ModSortMode.DateModified => KnownFirst(
                mod => mod.LastWriteTimeUtc is not null,
                mod => mod.LastWriteTimeUtc ?? default,
                null),
            _ => SortDescending ? byName.Reverse() : byName,
        };

        // The direction applies to the chosen field; name stays ascending underneath.
        IEnumerable<InstalledMod> By<TKey>(
            IEnumerable<InstalledMod> source,
            Func<InstalledMod, TKey> key,
            IComparer<TKey>? comparer = null)
        {
            var ordered = SortDescending
                ? source.OrderByDescending(key, comparer)
                : source.OrderBy(key, comparer);

            return ordered.ThenBy(mod => mod.DisplayName, StringComparer.CurrentCultureIgnoreCase);
        }

        IEnumerable<InstalledMod> KnownFirst<TKey>(
            Func<InstalledMod, bool> isKnown,
            Func<InstalledMod, TKey> key,
            IComparer<TKey>? comparer)
        {
            var known = mods.Where(isKnown);
            var unknown = mods.Where(mod => !isKnown(mod)).OrderBy(mod => mod.DisplayName, StringComparer.CurrentCultureIgnoreCase);

            return By(known, key, comparer).Concat(unknown);
        }
    }

    private bool Matches(InstalledMod mod)
    {
        if (SearchText is { Length: > 0 } search
            && mod.DisplayName.IndexOf(search, StringComparison.CurrentCultureIgnoreCase) < 0)
        {
            return false;
        }

        return StatusFilter switch
        {
            ModStatusFilter.Enabled => mod.IsEnabled,
            ModStatusFilter.Disabled => !mod.IsEnabled,
            _ => true,
        };
    }
}
