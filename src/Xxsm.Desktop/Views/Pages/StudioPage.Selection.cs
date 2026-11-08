using System.Collections;

namespace Xxsm.Desktop.Views.Pages;

public partial class StudioPage
{

    /// <summary>A right-click selects the row under it, so <em>Edit…</em> acts on that row.</summary>
    private void OnGridPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (TryToggleRowPick(e))
        {
            return;
        }

        if (!e.GetCurrentPoint(CharacterGrid).Properties.IsRightButtonPressed
            || (e.Source as Control)?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault()
                is not { DataContext: StudioCharacterRowViewModel row }
            || CharacterGrid.SelectedItems.Contains(row))
        {
            return;
        }

        CharacterGrid.SelectedItem = row;
    }

    /// <summary>While <em>Select</em> is on, a left click anywhere on a row ticks or unticks it.</summary>
    /// <remarks>Tunnelled and handled, before the grid reads a plain click as "edit this cell".</remarks>
    private bool TryToggleRowPick(PointerPressedEventArgs e)
    {
        if (_viewModel is not { IsSelectMode: true }
            || !e.GetCurrentPoint(CharacterGrid).Properties.IsLeftButtonPressed
            || (e.Source as Control)?.GetSelfAndVisualAncestors().OfType<DataGridRow>().FirstOrDefault()
                is not { DataContext: StudioCharacterRowViewModel row }
            || (e.Source as Control)?.GetSelfAndVisualAncestors().OfType<Button>().Any() == true)
        {
            return false;
        }

        e.Handled = true;

        if (CharacterGrid.SelectedItems.Contains(row))
        {
            CharacterGrid.SelectedItems.Remove(row);
        }
        else
        {
            CharacterGrid.SelectedItems.Add(row);
        }

        return true;
    }

    /// <summary>Shows or hides the tick-box column, found by its tag, since its visibility cannot be bound.</summary>
    private void ShowTickColumn(bool visible)
    {
        foreach (var column in CharacterGrid.Columns.Where(column => column.Tag is "tick"))
        {
            column.IsVisible = visible;
        }
    }

    /// <summary>Delete removes the selected characters, unless a cell is being typed in.</summary>
    private void OnGridKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled
            || e.Key != Key.Delete
            || e.KeyModifiers != KeyModifiers.None
            || _viewModel is not { HasSelection: true } page
            || (e.Source as Control)?.GetSelfAndVisualAncestors().Any(c => c is TextBox or AutoCompleteBox or ComboBox) == true)
        {
            return;
        }

        e.Handled = true;
        page.DeleteSelected();
    }

    private void SyncSelection()
    {
        if (_viewModel is null)
        {
            return;
        }

        var grid = CharacterGrid;

        // A grid may only select what it holds, and throws on anything else.
        var held = grid.ItemsSource as IList;
        IReadOnlyList<StudioCharacterRowViewModel> wanted = [.. _viewModel.SelectedRows.Where(row => held?.Contains(row) == true)];

        if (grid.SelectedItems.Count == wanted.Count && wanted.All(row => grid.SelectedItems.Contains(row)))
        {
            return;
        }

        _syncing = true;

        try
        {
            grid.SelectedItems.Clear();

            foreach (var row in wanted)
            {
                grid.SelectedItems.Add(row);
            }

            if (wanted.Count > 0)
            {
                grid.ScrollIntoView(wanted[0], null);
            }
        }
        finally
        {
            _syncing = false;
        }
    }

    private void OnRowsSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncing || _viewModel is null || sender is not DataGrid grid)
        {
            return;
        }

        _viewModel.UpdateSelection([.. grid.SelectedItems.Cast<StudioCharacterRowViewModel>()]);
    }
}
