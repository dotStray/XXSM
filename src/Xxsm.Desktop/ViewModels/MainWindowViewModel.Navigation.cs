namespace Xxsm.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{

    /// <summary>Opens the Mods page, for a notice that has a list to point at.</summary>
    [RelayCommand]
    private Task ShowModsPageAsync()
    {
        ShowMods();

        return Task.CompletedTask;
    }

    /// <summary>Sends the user to the Game Pack browser.</summary>
    [RelayCommand]
    public void ShowPacks() => SelectedNavigationItem = _packsItem;

    /// <summary>Sends the user to the Mods page.</summary>
    [RelayCommand]
    public void ShowMods() => SelectedNavigationItem = _modsItem;

    /// <summary>The installed game with this name in letters and digits, ignoring capitals and punctuation, or null.</summary>
    public GameOptionViewModel? InstalledGameNamed(string displayName)
    {
        ArgumentNullException.ThrowIfNull(displayName);

        return Games.FirstOrDefault(option => GameBananaGameNames.IsSame(displayName, null, option.DisplayName, null));
    }

    /// <summary>Selects another installed game and waits until it has loaded; an unknown one changes nothing.</summary>
    public async Task SwitchGameAsync(string gameId)
    {
        if (Games.FirstOrDefault(option => string.Equals(option.GameId, gameId, StringComparison.OrdinalIgnoreCase))
                is not { } wanted
            || ReferenceEquals(wanted, SelectedGame))
        {
            return;
        }

        SelectedGame = wanted;
        await WhenIdleAsync().ConfigureAwait(true);
    }

    /// <summary>Sends the user to one game's Mods page, switching game first when another is selected.</summary>
    /// <param name="gameId">The game; null, or one no longer installed, opens the current game's.</param>
    public void ShowMods(string? gameId)
    {
        if (gameId is { Length: > 0 }
            && !string.Equals(SelectedGame?.GameId, gameId, StringComparison.OrdinalIgnoreCase)
            && Games.FirstOrDefault(option => string.Equals(option.GameId, gameId, StringComparison.OrdinalIgnoreCase))
                is { } wanted)
        {
            SelectedGame = wanted;
        }

        ShowMods();
    }

    /// <summary>Opens the install panel on every current download, having first gone somewhere that can draw it.</summary>
    [RelayCommand]
    public void ShowDownload()
    {
        ShowPanelPage();
        Downloads.ShowList();
    }

    private void OnDownloadOpenRequested(object? sender, DownloadRowViewModel row)
    {
        if (row.IsUpdate && CurrentPage is not (CharacterDetailPageViewModel or ModsPageViewModel))
        {
            ShowMods();
        }
        else
        {
            ShowPanelPage();
        }
    }

    private void ShowPanelPage()
    {
        if (CurrentPage is CharactersPageViewModel or CharacterDetailPageViewModel or ModsPageViewModel)
        {
            return;
        }

        ShowMods();
    }

    /// <summary>Sends the user to Settings.</summary>
    [RelayCommand]
    public void ShowSettings() => SelectedNavigationItem = _settingsItem;

    /// <summary>F5: presses the current page's Refresh button, when it has one that can be pressed.</summary>
    /// <returns>Whether a refresh was started.</returns>
    public bool RefreshCurrentPage()
    {
        if (IsFirstRun || CurrentPage is not IRefreshablePage page || !page.RefreshCommand.CanExecute(null))
        {
            return false;
        }

        page.RefreshCommand.Execute(null);
        return true;
    }

    /// <summary>Ctrl+F: shows the current page's search box, for the window to focus.</summary>
    /// <returns>Whether the page has a search box.</returns>
    public bool OpenSearchOnCurrentPage()
    {
        if (IsFirstRun || CurrentPage is not ISearchablePage page)
        {
            return false;
        }

        page.OpenSearch();
        return true;
    }

    /// <summary>Opens the character detail view for the tile that was pressed.</summary>
    /// <remarks>The page is put on screen first, so its work runs on a live activation.</remarks>
    public void OpenCharacterDetail(CharacterTileViewModel tile)
    {
        ArgumentNullException.ThrowIfNull(tile);

        CurrentPage = Detail;
        Detail.Show(tile);
    }

    /// <summary>Goes to a mod: its character's page, or Unsorted or Others, with the mod selected.</summary>
    /// <returns>False when the last scan has no such mod; the screen is left as it was.</returns>
    public bool GoToMod(string modFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolder);

        var wasShowing = CurrentPage;
        var wasSelected = SelectedNavigationItem;

        // Characters first, then the page on screen, then the mod: the page's work runs on its activation.
        SelectedNavigationItem = _charactersItem;
        CurrentPage = Detail;

        if (Detail.ShowMod(modFolder))
        {
            return true;
        }

        SelectedNavigationItem = wasSelected;
        CurrentPage = wasShowing;

        return false;
    }

    /// <summary>Returns from the character detail view to whichever rail page is selected.</summary>
    public void CloseCharacterDetail()
    {
        _isDetailRemembered = false;
        CurrentPage = SelectedNavigationItem?.Page;
    }

    /// <summary>A press on the selected rail entry: back to its first screen.</summary>
    /// <param name="item">The entry pressed. Anything but the selected entry is left to the rail.</param>
    public void ReturnToTop(NavigationItemViewModel item)
    {
        ArgumentNullException.ThrowIfNull(item);

        if (!ReferenceEquals(item, SelectedNavigationItem))
        {
            return;
        }

        if (ReferenceEquals(CurrentPage, Detail))
        {
            CloseCharacterDetail();
            return;
        }

        item.Page.ReturnToTop();
    }

    /// <summary>Goes to Pack Studio with a game's draft open; does nothing while Studio is switched off.</summary>
    public Task EditInStudioAsync(string gameId)
    {
        if (!_studioVisibility.IsShown)
        {
            return Task.CompletedTask;
        }

        SelectedNavigationItem = _studioItem;
        return _studio.OpenInstalledAsync(gameId);
    }

    /// <summary>Shows the entry chosen where it was left; Characters returns to the character left, if any.</summary>
    partial void OnSelectedNavigationItemChanged(
        NavigationItemViewModel? oldValue, NavigationItemViewModel? newValue)
    {
        // Over the page, the menu is for choosing one: chosen, it gets out of the way.
        CloseMenuOver();

        if (ReferenceEquals(oldValue, _charactersItem))
        {
            _isDetailRemembered = ReferenceEquals(CurrentPage, Detail);
        }

        if (ReferenceEquals(newValue, _charactersItem) && _isDetailRemembered)
        {
            // On screen first: the page's work runs on its activation.
            CurrentPage = Detail;

            if (Detail.Resume())
            {
                return;
            }

            _isDetailRemembered = false;
        }

        CurrentPage = newValue?.Page;
    }

    partial void OnCurrentPageChanged(PageViewModel? oldValue, PageViewModel? newValue)
    {
        // Deactivate first, or a single change is handled twice for as long as the app runs.
        oldValue?.Deactivate();

        // Unsubscribed here too: the shell outlives every page and this handler is the shell's.
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnPageBusyChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnPageBusyChanged;
        }

        if (IsActive)
        {
            newValue?.Activate();
        }

        RaiseWorkingChanged();
    }
}
