namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharactersPageViewModel
{

    /// <summary>Orders the grid by something else.</summary>
    [RelayCommand]
    private void SetSort(CharacterSortMode mode) => SortMode = mode;

    /// <summary>Runs the current sort the other way round.</summary>
    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    partial void OnSortModeChanged(CharacterSortMode value)
    {
        if (_applyingSavedView)
        {
            return;
        }

        var natural = value == CharacterSortMode.ModCount;

        // Changing the direction rebuilds the grid itself.
        if (SortDescending != natural)
        {
            SortDescending = natural;
        }
        else
        {
            RebuildTiles();
            SaveView();
        }
    }

    partial void OnSortDescendingChanged(bool value)
    {
        if (_applyingSavedView)
        {
            return;
        }

        RebuildTiles();
        SaveView();
    }

    partial void OnShowHiddenChanged(bool value)
    {
        if (_applyingSavedView)
        {
            return;
        }

        RebuildTiles();
        SaveView();
    }

    partial void OnShowLabelsChanged(bool value) => SaveView();

    /// <summary>Puts the grid back the way this game was last left; rebuilds nothing itself.</summary>
    private void ApplySavedView()
    {
        var saved = _game.Grid;

        _applyingSavedView = true;

        try
        {
            SortMode = saved.SortBy;
            SortDescending = saved.SortDescending;
            ShowLabels = !saved.HideLabels;
            ShowHidden = saved.ShowHidden;
        }
        finally
        {
            _applyingSavedView = false;
        }
    }

    /// <summary>Saves the grid's order and chips, keeping unknown keys; not cancelled by leaving.</summary>
    private void SaveView()
    {
        if (_applyingSavedView || _game.GameId is not { Length: > 0 } gameId)
        {
            return;
        }

        var wanted = _game.Grid with
        {
            SortBy = SortMode,
            SortDescending = SortDescending,
            HideLabels = !ShowLabels,
            ShowHidden = ShowHidden,
        };

        if (wanted == _game.Grid)
        {
            return;
        }

        _game.Grid = wanted;

        Track(SaveViewAsync(gameId, wanted));
    }

    private async Task SaveViewAsync(string gameId, CharacterGridSettings view)
    {
        await _viewSaveLock.WaitAsync(CancellationToken.None).ConfigureAwait(true);

        try
        {
            await _runner.RunAsync(
                Heading,
                ct => _settings.UpdateGameAsync(gameId, current => current with { Grid = view }, ct),
                CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            _viewSaveLock.Release();
        }
    }
}
