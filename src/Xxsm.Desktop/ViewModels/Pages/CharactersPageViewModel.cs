namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>The character grid: search, attribute chips, sorting, pinning, both skin modes, and portraits.</summary>
public sealed partial class CharactersPageViewModel : PageViewModel, IRefreshablePage, ISearchablePage
{
    private readonly GameContext _game;
    private readonly IGameIconProvider _icons;
    private readonly IFolderLauncher _launcher;
    private readonly IModFileOperations _modFiles;
    private readonly IAppSettingsStore _settings;
    private readonly IPortraitCache _portraits;
    private readonly INotificationService _notifications;
    private readonly ViewModelWorkRunner _runner;
    private readonly ICharacterEditor _characters;
    private readonly SortReviewViewModel _sortReview;
    private readonly ModInstallViewModel _install;
    private readonly CharacterManagerViewModel _manager;
    private readonly PackInstallFollowUp _followUp;
    private readonly Action<CharacterTileViewModel> _openDetail;
    private readonly Func<CancellationToken, Task> _rescan;
    private readonly Func<CancellationToken, Task> _reload;

    private readonly SemaphoreSlim _viewSaveLock = new(1, 1);

    private GameData? _filterGroupsBuiltFor;
    private bool _applyingSavedView;

    /// <summary>Creates the page.</summary>
    public CharactersPageViewModel(
        GameContext game,
        IFolderLauncher launcher,
        IModFileOperations modFiles,
        IAppSettingsStore settings,
        IPortraitCache portraits,
        INotificationService notifications,
        ViewModelWorkRunner runner,
        ICharacterEditor characters,
        SortReviewViewModel sortReview,
        ModInstallViewModel install,
        CharacterManagerViewModel manager,
        PackInstallFollowUp followUp,
        ITextCatalogue text,
        IGameIconProvider icons,
        Action<CharacterTileViewModel> openDetail,
        Func<CancellationToken, Task> rescan,
        Func<CancellationToken, Task> reload)
        : base(text)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(modFiles);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(portraits);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(characters);
        ArgumentNullException.ThrowIfNull(sortReview);
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentNullException.ThrowIfNull(icons);
        ArgumentNullException.ThrowIfNull(openDetail);
        ArgumentNullException.ThrowIfNull(rescan);
        ArgumentNullException.ThrowIfNull(reload);

        _game = game;
        _icons = icons;
        _launcher = launcher;
        _modFiles = modFiles;
        _settings = settings;
        _portraits = portraits;
        _notifications = notifications;
        _runner = runner;
        _characters = characters;
        _sortReview = sortReview;
        _install = install;
        _manager = manager;
        _followUp = followUp;
        _openDetail = openDetail;
        _rescan = rescan;
        _reload = reload;
    }

    /// <inheritdoc />
    public override string Heading => Text[nameof(Strings.Characters_Heading)];

    /// <summary>What the page's heading says: the selected game's name, or <em>Characters</em> with no game.</summary>
    public string HeadingText => _game.DisplayName is { Length: > 0 } name ? name : Heading;

    /// <summary>The selected game's icon, before its name in the heading; none with no game.</summary>
    public GameIconViewModel? GameIcon => _game.GameId is { Length: > 0 } id
        ? _icons.Installed(id, _game.DisplayName ?? id)
        : null;

    /// <summary>Whether there is an icon to draw.</summary>
    public bool HasGameIcon => GameIcon is not null;

    /// <summary>The tiles, after search and filters, in sort order with pins first.</summary>
    public ObservableCollection<CharacterTileViewModel> Tiles { get; } = [];

    /// <summary>The filter chips, one group per attribute the pack declares.</summary>
    public ObservableCollection<AttributeFilterGroupViewModel> AttributeFilterGroups { get; } = [];

    /// <summary>Whether the pack declares any attributes to filter by.</summary>
    public bool HasAttributeFilters => AttributeFilterGroups.Count > 0;

    /// <summary>What the user has typed into the search box.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>How the grid is ordered, beyond pinning.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortModeText))]
    private CharacterSortMode _sortMode;

    /// <summary>Whether the sort runs the other way; choosing a sort resets it to that sort's natural way.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDirectionText))]
    private bool _sortDescending;

    /// <summary>Whether the custom, hidden and no-hashes labels are drawn over the portraits. On by default.</summary>
    [ObservableProperty]
    private bool _showLabels = true;

    /// <summary>Whether characters the user hid are in the grid too, faded, so one can be shown again.</summary>
    [ObservableProperty]
    private bool _showHidden;

    /// <summary>How many characters are hidden from the grid.</summary>
    public int HiddenCount => _game.Data?.Variants.Count(variant => variant.Hidden) ?? 0;

    /// <summary>Whether there is anything hidden, so the chip that shows it is worth drawing.</summary>
    public bool HasHidden => HiddenCount > 0;

    /// <summary>The label on the chip that shows hidden characters.</summary>
    public string ShowHiddenText => Text.Format(nameof(Strings.Characters_ShowHidden), HiddenCount);

    /// <summary>Whether GameBanana is on, so tiles carry the update mark.</summary>
    private bool _showsUpdates;

    /// <summary>Whether the grid shows only the characters with a mod that has an update.</summary>
    [ObservableProperty]
    private bool _updatesOnly;

    /// <summary>How many mods in the Mods folder have an update marked; zero while GameBanana is off.</summary>
    public int UpdateModCount =>
        _showsUpdates ? _game.Inventory?.AllMods.Count(HasUpdate) ?? 0 : 0;

    /// <summary>Whether anything has an update, so the chip that narrows the grid to them is worth drawing.</summary>
    public bool HasUpdateMarks => UpdateModCount > 0;

    /// <summary>The label on that chip.</summary>
    public string UpdatesOnlyText => Text.Format(nameof(Strings.Characters_UpdatesOnly), UpdateModCount);

    /// <summary>The current sort's name, shown on the toolbar's sort button.</summary>
    public string SortModeText => Text[SortMode == CharacterSortMode.ModCount
        ? nameof(Strings.Characters_Sort_ModCount)
        : nameof(Strings.Characters_Sort_Name)];

    /// <summary>Which way the sort runs, for the direction button's tooltip.</summary>
    public string SortDirectionText => Text[SortDescending
        ? nameof(Strings.Characters_Sort_Descending)
        : nameof(Strings.Characters_Sort_Ascending)];

    /// <summary>Whether the selected game's characters are loaded.</summary>
    public bool HasPack => _game.Data is not null;

    /// <summary>Whether no pack is installed; false while one is loading or could not be read.</summary>
    public bool IsWithoutPack => !_game.HasGame;

    /// <summary>Whether a pack is installed but the grid, after filtering, has nothing to show.</summary>
    public bool IsEmptyPack => HasPack && Tiles.Count == 0 && !HasActiveFilter;

    /// <summary>Whether a search or filter is active and matched nothing.</summary>
    public bool IsNoMatches => HasPack && Tiles.Count == 0 && HasActiveFilter;

    /// <summary>Whether there are tiles to show.</summary>
    public bool HasTiles => Tiles.Count > 0;

    /// <summary>Whether the search box or any filter chip is narrowing the grid.</summary>
    public bool HasActiveFilter => IsSearchingOrFiltering || UpdatesOnly;

    /// <summary>Whether search or a filter chip is narrowing the grid; Unsorted and Others never match.</summary>
    private bool IsSearchingOrFiltering =>
        SearchText.Length > 0 || AttributeFilterGroups.Any(group => group.SelectedIds.Count > 0);

    /// <summary>The count line under the heading.</summary>
    public string CountText => CharacterTileCount == 1
        ? Text[nameof(Strings.Characters_Count_One)]
        : Text.Format(nameof(Strings.Characters_Count_Many), CharacterTileCount);

    /// <summary>How many tiles are characters. The <em>Unsorted</em> and <em>Others</em> tiles are not.</summary>
    private int CharacterTileCount => Tiles.Count(tile => !tile.IsPlace);

    /// <summary>Opens the character detail view.</summary>
    /// <param name="tile">The tile that was pressed.</param>
    [RelayCommand]
    public void OpenCharacter(CharacterTileViewModel? tile)
    {
        if (tile is not null)
        {
            _openDetail(tile);
        }
    }

    /// <summary>Opens a character's folder in the desktop's file manager. On the tile's context menu.</summary>
    /// <param name="tile">The tile whose folder should open.</param>
    [RelayCommand]
    public Task OpenFolderAsync(CharacterTileViewModel? tile)
    {
        if (tile is null)
        {
            return Task.CompletedTask;
        }

        // No folder yet is normal for most of a roster: say so rather than open nothing.
        if (tile.FolderPath is not { Length: > 0 } path)
        {
            _notifications.Add(
                NotificationSeverity.Information,
                tile.DisplayName,
                Text.Format(nameof(Strings.Characters_Tile_NoFolder), tile.DisplayName));

            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            tile.DisplayName,
            ct => _launcher.OpenAsync(path, ct),
            ActivationToken);
    }

    /// <summary>Disables every mod filed under a character. On the tile's context menu.</summary>
    /// <param name="tile">The tile whose mods should all be disabled.</param>
    [RelayCommand]
    public Task DisableAllAsync(CharacterTileViewModel? tile)
    {
        if (tile is null || _game.Inventory is not { } inventory)
        {
            return Task.CompletedTask;
        }

        var byName = InventoryFolders.ByName(inventory);

        var data = _game.Data;

        IEnumerable<InstalledMod> candidates = tile switch
        {
            { IsUnsorted: true } when data is not null => Xxsm.Packs.Sorting.UnsortedMods.Find(inventory, data),
            { IsOthers: true } when data is not null =>
                Xxsm.Packs.Sorting.UnsortedMods.OthersFolder(inventory, data)?.Mods ?? [],
            _ => tile.Family
                .Select(member => byName.GetValueOrDefault(member.ModFilesName))
                .Where(folder => folder is not null)
                .Cast<VariantFolder>()
                .DistinctBy(folder => folder.Path, PathComparer.Instance)
                .SelectMany(folder => folder.Mods),
        };

        var mods = candidates.Where(mod => mod.IsEnabled).ToList();

        return _runner.RunAsync(
            tile.DisplayName,
            async ct =>
            {
                foreach (var mod in mods)
                {
                    await _runner.RunAsync(mod.DisplayName,
                        token => _modFiles.SetEnabledAsync(mod.Path, enabled: false, token), ct).ConfigureAwait(true);
                }

                await _rescan(ct).ConfigureAwait(true);
            },
            CancellationToken.None);
    }

    /// <summary>Pins or unpins a character. The hover control on the tile.</summary>
    /// <param name="tile">The tile to pin or unpin.</param>
    [RelayCommand]
    public Task TogglePinAsync(CharacterTileViewModel? tile)
    {
        if (tile is null || _game.GameId is not { Length: > 0 } gameId)
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            tile.DisplayName,
            async ct =>
            {
                var updated = await _settings.UpdateGameAsync(
                    gameId,
                    current =>
                    {
                        var pinned = new List<string>(current.PinnedCharacters);

                        if (tile.IsPinned)
                        {
                            pinned.RemoveAll(name =>
                                string.Equals(name, tile.InternalName, StringComparison.OrdinalIgnoreCase));
                        }
                        else if (!pinned.Contains(tile.InternalName, StringComparer.OrdinalIgnoreCase))
                        {
                            pinned.Add(tile.InternalName);
                        }

                        return current with { PinnedCharacters = pinned };
                    },
                    ct).ConfigureAwait(true);

                _game.PinnedCharacters = new HashSet<string>(
                    updated.ForGame(gameId).PinnedCharacters, StringComparer.OrdinalIgnoreCase);
            },
            ActivationToken);
    }

    /// <summary>Shows a hidden character in the grid again, as unticking <em>Hide</em> in the editor does.</summary>
    [RelayCommand]
    private Task UnhideCharacterAsync(CharacterTileViewModel? tile)
    {
        if (tile is null || _game.Data is not { } data)
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            tile.DisplayName,
            async ct =>
            {
                await _characters
                    .EditAsync(data, tile.InternalName, new CharacterEdit { Hidden = EditField<bool>.To(false) }, ct)
                    .ConfigureAwait(true);

                await _reload(ct).ConfigureAwait(true);
            },
            ActivationToken);
    }

    /// <summary>The sort preview, shown over the grid when a character's auto-sort is asked for.</summary>
    public SortReviewViewModel SortReview => _sortReview;

    /// <summary>The install confirm step, shown over the grid when something is dropped or chosen.</summary>
    public ModInstallViewModel Install => _install;

    /// <summary>Whether something is being dragged across the grid.</summary>
    [ObservableProperty]
    private bool _isDragOver;

    /// <summary>Whether <em>Add mod</em> offers <em>From GameBanana…</em>: switched on, and not turned off.</summary>
    [ObservableProperty]
    private bool _canAddFromGameBanana;

    /// <summary>Whether a paste with nothing focused opens the GameBanana prompt.</summary>
    private bool _pasteStartsLookup;

    // The Character Manager

    /// <summary>The Character Manager, shared with the detail view, so either can edit a character or skin.</summary>
    public CharacterManagerViewModel CharacterManager => _manager;

    /// <summary>Whether anything is covering the grid, so the scrim behind it should be drawn.</summary>
    public bool IsAnyPanelOpen => _manager.IsOpen || SortReview.IsOpen || Install.IsOpen || WhatsNew.IsOpen;

    /// <summary><em>What's new</em> for the selected game's pack when it updated by itself.</summary>
    public WhatsNewViewModel WhatsNew => _followUp.WhatsNew;

    /// <inheritdoc />
    protected override void OnActivated()
    {
        ApplySavedView();

        _game.PropertyChanged += OnGameChanged;

        // Shared singletons: heard while on screen and let go of below, or they keep the page alive.
        _sortReview.PropertyChanged += OnPanelChanged;
        _install.PropertyChanged += OnPanelChanged;
        _manager.PropertyChanged += OnPanelChanged;
        WhatsNew.PropertyChanged += OnPanelChanged;
        _followUp.QueueChanged += OnQueueChanged;

        Rebuild();
        Track(ReadGameBananaSettingsAsync());
        ShowQueuedWhatsNew();
    }

    /// <inheritdoc />
    protected override void OnDeactivated()
    {
        _game.PropertyChanged -= OnGameChanged;
        _sortReview.PropertyChanged -= OnPanelChanged;
        _install.PropertyChanged -= OnPanelChanged;
        _manager.PropertyChanged -= OnPanelChanged;
        WhatsNew.PropertyChanged -= OnPanelChanged;
        _followUp.QueueChanged -= OnQueueChanged;
        _manager.Close();
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SortReviewViewModel.IsOpen) or nameof(ModInstallViewModel.IsOpen))
        {
            OnPropertyChanged(nameof(IsAnyPanelOpen));
            ShowQueuedWhatsNew();
        }
    }

    private void OnQueueChanged(object? sender, EventArgs e) => ShowQueuedWhatsNew();

    private void ShowQueuedWhatsNew()
    {
        if (!IsAnyPanelOpen && _game.GameId is { Length: > 0 } gameId)
        {
            _followUp.ShowQueued(gameId);
        }
    }

    partial void OnSearchTextChanged(string value) => RebuildTiles();

    /// <summary>Does nothing: the grid's search box is always shown.</summary>
    public void OpenSearch()
    {
    }

    /// <summary>Rescans the Mods folder, for changes made outside XXSM.</summary>
    [RelayCommand]
    private async Task RefreshAsync() =>
        await _runner.RunAsync(Heading, _rescan, ActivationToken).ConfigureAwait(true);

    private void OnGameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameContext.GameId) or nameof(GameContext.DisplayName))
        {
            OnPropertiesChanged(
                nameof(HeadingText), nameof(GameIcon), nameof(HasGameIcon), nameof(IsWithoutPack));

            ShowQueuedWhatsNew();
            return;
        }

        if (e.PropertyName is nameof(GameContext.Grid))
        {
            // Its own saved view replaces the one on screen, without saving it straight back.
            ApplySavedView();
            return;
        }

        if (e.PropertyName is nameof(GameContext.Data)
            or nameof(GameContext.Inventory)
            or nameof(GameContext.SkinDisplayMode)
            or nameof(GameContext.PinnedCharacters))
        {
            Rebuild();
        }
    }

    private void Rebuild()
    {
        RebuildFilterGroups();
        RebuildTiles();
    }

    partial void OnUpdatesOnlyChanged(bool value) => RebuildTiles();
}
