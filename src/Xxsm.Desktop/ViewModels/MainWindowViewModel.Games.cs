namespace Xxsm.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{

    /// <summary>Rebuilds the game selector from what is installed, keeping the selection if it survives.</summary>
    public async Task ReloadGamesAsync(CancellationToken cancellationToken)
    {
        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(true);

        await LoadGamesAsync(settings, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Reloads the selected game's pack and rescans its Mods folder.</summary>
    public async Task ReloadGameAsync(CancellationToken cancellationToken)
    {
        if (SelectedGame is not { } selected)
        {
            Game.GameId = null;
            Game.DisplayName = null;
            Game.PackVersion = null;
            Game.Data = null;
            Game.Inventory = null;
            Game.ModsDirectory = null;
            return;
        }

        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(true);
        var forGame = settings.ForGame(selected.GameId);

        Game.GameId = selected.GameId;
        Game.DisplayName = selected.DisplayName;
        Game.PackVersion = selected.PackVersion;
        Game.SkinDisplayMode = forGame.SkinDisplayMode;
        Game.PinnedCharacters = new HashSet<string>(forGame.PinnedCharacters, StringComparer.OrdinalIgnoreCase);
        Game.Grid = forGame.Grid;
        Game.ModsDirectory = forGame.ModsDirectory;

        var packDirectory = await _installer
            .FindActivePackDirectoryAsync(selected.GameId, cancellationToken)
            .ConfigureAwait(true);

        // No pack directory is legitimate: the overlay alone can hold characters.
        Game.Data = await _gameData
            .LoadAsync(selected.GameId, packDirectory, cancellationToken)
            .ConfigureAwait(true);

        await RescanModsAsync(cancellationToken).ConfigureAwait(true);
        await CheckForUpdatesAsync(settings, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Rescans the selected game's Mods folder.</summary>
    public async Task RescanModsAsync(CancellationToken cancellationToken)
    {
        if (Game.ModsDirectory is not { Length: > 0 } directory)
        {
            Game.Inventory = null;
            return;
        }

        try
        {
            Game.Inventory = await _mods.ScanAsync(directory, cancellationToken).ConfigureAwait(true);
        }
        catch (ModOperationException ex)
        {
            Game.Inventory = null;

            _notifications.Add(NotificationSeverity.Warning, _text[nameof(Strings.Mods_Heading)], ex.Message);
        }
    }

    /// <summary>Closes the shared sort review and install card when the game or its Mods folder changes.</summary>
    private void OnGameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(GameContext.GameId) or nameof(GameContext.ModsDirectory)))
        {
            return;
        }

        if (_sortReview.IsOpen)
        {
            _sortReview.Close();
        }

        if (_install.IsOpen)
        {
            _install.Close();
        }
    }

    partial void OnSelectedGameChanged(GameOptionViewModel? oldValue, GameOptionViewModel? newValue)
    {
        if (!string.Equals(oldValue?.GameId, newValue?.GameId, StringComparison.OrdinalIgnoreCase)
            && !ReferenceEquals(CurrentPage, Detail))
        {
            _isDetailRemembered = false;
        }

        if (_isSwitchingGame)
        {
            return;
        }

        Track(_runner.RunAsync(
            _text[nameof(Strings.Shell_Game_Label)],
            async ct =>
            {
                await ReloadGameAsync(ct).ConfigureAwait(true);

                if (newValue is not null)
                {
                    await _settings
                        .UpdateAsync(current => current with { LastGameId = newValue.GameId }, ct)
                        .ConfigureAwait(true);
                }
            },
            ActivationToken));
    }

    /// <summary>Fills the game selector from what is installed, and selects the game the user was last on.</summary>
    private async Task LoadGamesAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        // An empty registry list means consult none: null would reach the network.
        var catalog = await _packs.GetCatalogAsync([], cancellationToken).ConfigureAwait(true);

        _isSwitchingGame = true;

        CollectionItems.Replace(Games, () => catalog.Entries.Where(entry => entry.IsInstalled), entry => new GameOptionViewModel(entry.GameId, entry.DisplayName, entry.ActiveVersion)
        {
            Icon = _icons.Installed(entry.GameId, entry.DisplayName),
        });

        var chosen = Games.FirstOrDefault(option =>
                         string.Equals(option.GameId, settings.LastGameId, StringComparison.OrdinalIgnoreCase))
                     ?? Games.FirstOrDefault();

        SelectedGame = chosen;
        _isSwitchingGame = false;

        OnPropertyChanged(nameof(HasGames));

        await ReloadGameAsync(cancellationToken).ConfigureAwait(true);
    }
}
