namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Toggles the selected mods: enables all if any is disabled, else disables all. <c>SPACE</c>.</summary>
    [RelayCommand]
    private Task ToggleSelectedAsync() => ToggleAsync(_selectedRows);

    /// <summary>Enables every selected mod, whatever state each was in.</summary>
    [RelayCommand]
    private Task EnableSelectedAsync() => SetSelectedEnabledAsync(enable: true);

    /// <summary>Disables every selected mod, whatever state each was in.</summary>
    [RelayCommand]
    private Task DisableSelectedAsync() => SetSelectedEnabledAsync(enable: false);

    /// <summary>Puts every selected mod into one state, including those already in it.</summary>
    private Task SetSelectedEnabledAsync(bool enable)
    {
        var rows = _selectedRows;

        if (rows.Count == 0)
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            Heading,
            async ct =>
            {
                foreach (var row in rows.Where(row => row.IsEnabled != enable))
                {
                    await _modFiles.SetEnabledAsync(row.Path, enable, ct).ConfigureAwait(true);
                }

                await _rescan(ct).ConfigureAwait(true);
            },
            ActivationToken);
    }

    /// <summary>Toggles one row from its context menu.</summary>
    [RelayCommand]
    private Task ToggleRowAsync(ModRowViewModel? row) => ToggleAsync(TargetRows(row));

    /// <summary>Toggles exactly one mod, from the switch in its own row, never the rest of the selection.</summary>
    [RelayCommand]
    private Task ToggleOneAsync(ModRowViewModel? row) =>
        ToggleAsync(row is null ? [] : [row]);

    private Task ToggleAsync(IReadOnlyList<ModRowViewModel> rows)
    {
        if (rows.Count == 0)
        {
            return Task.CompletedTask;
        }

        var enable = rows.Any(row => !row.IsEnabled);

        return _runner.RunAsync(
            Heading,
            async ct =>
            {
                foreach (var row in rows)
                {
                    await _modFiles.SetEnabledAsync(row.Path, enable, ct).ConfigureAwait(true);
                }

                await _rescan(ct).ConfigureAwait(true);
            },
            ActivationToken);
    }
}
