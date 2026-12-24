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
    private Task SetSelectedEnabledAsync(bool enable) => SetEnabledAsync(_selectedRows, enable);

    private Task SetEnabledAsync(IReadOnlyList<ModRowViewModel> rows, bool enable)
    {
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
                    await _runner.RunAsync(row.DisplayName, async token =>
                    {
                        var result = await _modFiles.SetEnabledAsync(row.Path, enable, token).ConfigureAwait(true);
                        if (ReferenceEquals(row, SelectedRow) && _editing is { } editing)
                        {
                            _editing = (editing.Key, result.ToPath, editing.Id);
                        }
                    }, ct).ConfigureAwait(true);
                }

                await _rescan(ct).ConfigureAwait(true);
            },
            CancellationToken.None);
    }

    /// <summary>Toggles one row from its context menu.</summary>
    [RelayCommand]
    private Task ToggleRowAsync(ModRowViewModel? row) => ToggleAsync(TargetRows(row));

    /// <summary>Toggles exactly one mod, from the switch in its own row, never the rest of the selection.</summary>
    [RelayCommand]
    private Task ToggleOneAsync(ModRowViewModel? row) =>
        ToggleAsync(row is null ? [] : [row]);

    private Task ToggleAsync(IReadOnlyList<ModRowViewModel> rows) =>
        SetEnabledAsync(rows, rows.Any(row => !row.IsEnabled));
}
