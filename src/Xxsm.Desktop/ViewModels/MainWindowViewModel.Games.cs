namespace Xxsm.Desktop.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly ReadOrder _settingsReads = new();
    private readonly ReadOrder _dataReads = new();
    private readonly ReadOrder _scans = new();

    /// <summary>The game the last reload was for, or null when none was selected.</summary>
    private string? _reloadedGameId;

    /// <summary>How often a reload was for another game than the one before it; a change ends older reloads.</summary>
    private int _gameSwitches;

    /// <summary>Rebuilds the game selector from what is installed, keeping the selection if it survives.</summary>
    public async Task ReloadGamesAsync(CancellationToken cancellationToken)
    {
        var selectedBefore = SelectedGame?.GameId;
        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(true);

        await LoadGamesAsync(settings, selectedBefore, cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Reloads the selected game's pack and rescans its Mods folder.</summary>
    /// <remarks>Afterwards what is shown was read since this call, unless another game was selected meanwhile.</remarks>
    public Task ReloadGameAsync(CancellationToken cancellationToken) =>
        ReloadGameAsync(rememberSelection: false, cancellationToken);

    private async Task ReloadGameAsync(bool rememberSelection, CancellationToken cancellationToken)
    {
        var selected = SelectedGame;

        if (!IsSameGame(selected?.GameId, _reloadedGameId))
        {
            _reloadedGameId = selected?.GameId;
            _gameSwitches++;
            _settingsReads.DropStarted();
            _dataReads.DropStarted();
            _scans.DropStarted();
        }

        if (selected is null)
        {
            Game.GameId = null;
            Game.DisplayName = null;
            Game.PackVersion = null;
            Game.Data = null;
            Game.Inventory = null;
            Game.ModsDirectory = null;
            return;
        }

        var switches = _gameSwitches;
        AppSettings? shown = null;

        await ReadLatestAsync(
            _settingsReads,
            () => _settings.ReadAsync(cancellationToken),
            settings =>
            {
                shown = settings;
                ShowGame(selected, settings.ForGame(selected.GameId));
            }).ConfigureAwait(true);

        if (switches != _gameSwitches)
        {
            return;
        }

        await ReadLatestAsync(
            _dataReads,
            () => LoadDataAsync(selected.GameId, cancellationToken),
            data => Game.Data = data).ConfigureAwait(true);

        if (switches != _gameSwitches)
        {
            return;
        }

        await RescanModsAsync(cancellationToken).ConfigureAwait(true);

        if (rememberSelection && switches == _gameSwitches && Game.Data is not null)
        {
            // Read as the file is written: another game may have been selected since.
            await _settings.UpdateAsync(current => switches == _gameSwitches
                ? current with { LastGameId = selected.GameId }
                : current, cancellationToken).ConfigureAwait(true);
        }

        // With no settings shown, a newer reload of this game showed its own, and does the check.
        if (switches == _gameSwitches && shown is not null)
        {
            await CheckForUpdatesAsync(shown, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Rescans the selected game's Mods folder.</summary>
    /// <remarks>Afterwards the mods shown were read since this call, unless the game or folder changed meanwhile.</remarks>
    public async Task RescanModsAsync(CancellationToken cancellationToken)
    {
        if (Game.ModsDirectory is not { Length: > 0 } directory)
        {
            Game.Inventory = null;
            return;
        }

        try
        {
            await ReadLatestAsync(
                _scans,
                () => _mods.ScanAsync(directory, cancellationToken),
                inventory => Game.Inventory = inventory).ConfigureAwait(true);
        }
        catch (ModOperationException ex)
        {
            Game.Inventory = null;

            _notifications.Add(NotificationSeverity.Warning, _text[nameof(Strings.Mods_Heading)], ex.Message);
        }
    }

    /// <summary>Puts a game and its settings on show; another game's characters and mods are cleared.</summary>
    private void ShowGame(GameOptionViewModel selected, GameSettings settings)
    {
        var isAnotherGame = !IsSameGame(Game.GameId, selected.GameId);

        Game.GameId = selected.GameId;

        if (isAnotherGame)
        {
            Game.Data = null;
            Game.Inventory = null;
        }

        Game.DisplayName = selected.DisplayName;
        Game.PackVersion = selected.PackVersion;
        Game.SkinDisplayMode = settings.SkinDisplayMode;
        Game.PinnedCharacters = new HashSet<string>(settings.PinnedCharacters, StringComparer.OrdinalIgnoreCase);
        Game.Grid = settings.Grid;
        Game.ModsDirectory = settings.ModsDirectory;
    }

    private async Task<GameData> LoadDataAsync(string gameId, CancellationToken cancellationToken)
    {
        var packDirectory = await _installer
            .FindActivePackDirectoryAsync(gameId, cancellationToken)
            .ConfigureAwait(true);

        // No pack directory is legitimate: the overlay alone can hold characters.
        return await _gameData
            .LoadAsync(gameId, packDirectory, cancellationToken)
            .ConfigureAwait(true);
    }

    /// <summary>Reads something and shows it, unless a later read finished first or this one was dropped.</summary>
    /// <remarks>An outdated failure is logged, not thrown. No read waits for another.</remarks>
    private async Task ReadLatestAsync<T>(ReadOrder order, Func<Task<T>> read, Action<T> show)
    {
        var number = order.Start();
        T answer;

        try
        {
            answer = await read().ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (order.TryFinish(number))
            {
                throw;
            }

            _logger.Information(ex, "Ignored the failure of an outdated read of {Kind}", typeof(T).Name);
            return;
        }

        if (order.TryFinish(number))
        {
            show(answer);
        }
    }

    private static bool IsSameGame(string? first, string? second) =>
        string.Equals(first, second, StringComparison.OrdinalIgnoreCase);

    /// <summary>Drops running scans and closes the shared sort review and install card when the game or its Mods
    /// folder changes.</summary>
    private void OnGameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(GameContext.GameId) or nameof(GameContext.ModsDirectory)))
        {
            return;
        }

        _scans.DropStarted();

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
        if (!IsSameGame(oldValue?.GameId, newValue?.GameId)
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
            ct => ReloadGameAsync(rememberSelection: true, ct),
            ActivationToken));
    }

    /// <summary>Fills the game selector from what is installed, and selects the game the user was last on.</summary>
    /// <param name="settings">The settings, which name the last game.</param>
    /// <param name="selectedBefore">The game selected before they were read, or null; one selected since is kept.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    private async Task LoadGamesAsync(AppSettings settings, string? selectedBefore, CancellationToken cancellationToken)
    {
        // An empty registry list means consult none: null would reach the network.
        var catalog = await _packs.GetCatalogAsync([], cancellationToken).ConfigureAwait(true);

        var wanted = IsSameGame(SelectedGame?.GameId, selectedBefore) ? settings.LastGameId : SelectedGame?.GameId;

        _isSwitchingGame = true;

        CollectionItems.Replace(Games, () => catalog.Entries.Where(entry => entry.IsInstalled), entry => new GameOptionViewModel(entry.GameId, entry.DisplayName, entry.ActiveVersion)
        {
            Icon = _icons.Installed(entry.GameId, entry.DisplayName),
        });

        var chosen = Games.FirstOrDefault(option => IsSameGame(option.GameId, wanted))
                     ?? Games.FirstOrDefault();

        SelectedGame = chosen;
        _isSwitchingGame = false;

        OnPropertyChanged(nameof(HasGames));

        await ReloadGameAsync(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Numbers overlapping reads of one thing, so an outdated answer is not shown.</summary>
    private sealed class ReadOrder
    {
        private int _started;
        private int _finished;

        /// <summary>Numbers a read that is about to start.</summary>
        public int Start() => ++_started;

        /// <summary>Records that a read finished.</summary>
        /// <returns>False when a later read finished first, or this one was dropped.</returns>
        public bool TryFinish(int number)
        {
            if (number <= _finished)
            {
                return false;
            }

            _finished = number;
            return true;
        }

        /// <summary>Makes every read started so far outdated.</summary>
        public void DropStarted() => _finished = _started;
    }
}
