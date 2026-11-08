using System.Collections;

namespace Xxsm.Desktop.Views.Pages;

public partial class StudioPage
{

    /// <summary>Starts editing the cell a Problems panel button names, once the grid has caught up.</summary>
    private void OnCellEditRequested(object? sender, StudioCellEditRequest request)
    {
        var tag = request.Field switch
        {
            Xxsm.Packs.Loading.PackDiagnosticFields.InternalName => InternalNameTag,
            Xxsm.Packs.Loading.PackDiagnosticFields.BaseCharacterId => OutfitOfTag,
            Xxsm.Packs.Loading.PackDiagnosticFields.DisplayName => NameTag,
            Xxsm.Packs.Loading.PackDiagnosticFields.AttributeValue when request.Attribute is { } attribute => AttributeTagPrefix + attribute,
            _ => null,
        };

        if (tag is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(
            () =>
            {
                var grid = CharacterGrid;

                if (grid.Columns.FirstOrDefault(c => string.Equals(c.Tag as string, tag, StringComparison.OrdinalIgnoreCase)) is not { } column
                    || grid.ItemsSource is not IList rows
                    || !rows.Contains(request.Row))
                {
                    return;
                }

                // Only selecting a row makes it current: select the one at fault, then restore the rest.
                var highlighted = _viewModel?.SelectedRows.Where(r => !ReferenceEquals(r, request.Row)).ToList() ?? [];

                grid.SelectedItem = request.Row;

                foreach (var row in highlighted.Where(rows.Contains))
                {
                    grid.SelectedItems.Add(row);
                }

                grid.ScrollIntoView(request.Row, column);
                grid.CurrentColumn = column;
                grid.Focus();
                grid.BeginEdit();
            },
            DispatcherPriority.Background);
    }

    /// <summary>Puts the caret in a chooser or a box as its cell starts editing, with the whole list open.</summary>
    private void OnPreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        if (Equals(e.Column.Tag, PictureTag))
        {
            // A picture is chosen from a file, not typed: the cell's edit becomes the picker.
            if (e.Row.DataContext is StudioCharacterRowViewModel pictureRow && _viewModel is { } owner)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    CharacterGrid.CancelEdit();
                    owner.ChoosePictureCommand.Execute(pictureRow);
                });
            }

            return;
        }

        if (Equals(e.Column.Tag, HashesTag))
        {
            // The hashes are edited in a panel, not in the cell.
            if (e.Row.DataContext is StudioCharacterRowViewModel hashRow && _viewModel is { } page)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    CharacterGrid.CancelEdit();
                    page.OpenHashes(hashRow);
                });
            }

            return;
        }

        switch (Editor(e.EditingElement))
        {
            case AutoCompleteBox box:
                // Every choice until something is typed: filtering by the current value would show only itself.
                var original = box.Text ?? string.Empty;
                var self = (e.Row.DataContext as StudioCharacterRowViewModel)?.InternalName;
                box.FilterMode = AutoCompleteFilterMode.Custom;
                box.ItemFilter = (search, item) =>
                    !IsSelf(item, self)
                    && (string.IsNullOrEmpty(search)
                    || string.Equals(search, original, StringComparison.Ordinal)
                        || (item?.ToString() ?? string.Empty).Contains(search, StringComparison.OrdinalIgnoreCase));

                Dispatcher.UIThread.Post(() =>
                {
                    box.Focus();
                    if (box.GetVisualDescendants().OfType<TextBox>().FirstOrDefault() is { } inner)
                    {
                        inner.SelectAll();
                    }

                    box.IsDropDownOpen = true;
                });
                break;

            case TextBox text:
                Dispatcher.UIThread.Post(() =>
                {
                    text.Focus();
                    text.SelectAll();
                });
                break;
        }
    }

    /// <summary>Hands what a chooser or the hashes box ended up holding to the page.</summary>
    /// <remarks>After the grid's own edit ends: the page rebuilds every row.</remarks>
    private void OnCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit
            || _viewModel is not { } page
            || e.Row.DataContext is not StudioCharacterRowViewModel row
            || e.Column.Tag is not string tag)
        {
            return;
        }

        var text = Editor(e.EditingElement) switch
        {
            AutoCompleteBox box => box.Text,
            TextBox box => box.Text,
            _ => null,
        };

        if (text is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() => Commit(page, row, tag, text));
    }

    /// <summary>What a cell's edit means, by its column.</summary>
    /// <param name="page">The page.</param>
    /// <param name="row">The row edited.</param>
    /// <param name="tag">The column's tag.</param>
    /// <param name="text">What the cell held when the edit ended.</param>
    internal static void Commit(IStudioTableEdits page, StudioCharacterRowViewModel row, string tag, string text)
    {
        switch (tag)
        {
            case NameTag:
                if (!string.Equals(text, row.DisplayName, StringComparison.Ordinal))
                {
                    page.EditName(row, text);
                }

                break;
            case InternalNameTag:
                if (!string.Equals(text, row.InternalName, StringComparison.Ordinal))
                {
                    page.EditInternalName(row, text);
                }

                break;
            case AliasesTag:
                if (!string.Equals(text, row.AliasesText, StringComparison.Ordinal))
                {
                    page.EditAliases(row, text);
                }

                break;
            case OutfitOfTag:
                page.EditOutfitOf(row, text);
                break;
            case HashesTag:
                page.EditHashes(row, text);
                break;
            case not null when tag.StartsWith(AttributeTagPrefix, StringComparison.Ordinal):
                page.EditAttribute(row, tag[AttributeTagPrefix.Length..], text);
                break;
        }
    }

    /// <summary>Whether a choice is the row being edited, which cannot be an outfit of itself.</summary>
    private static bool IsSelf(object? item, string? internalName) =>
        item is StudioOutfitChoice choice
        && string.Equals(choice.InternalName, internalName, StringComparison.OrdinalIgnoreCase);

    private static Control? Editor(Control? element) =>
        element switch
        {
            AutoCompleteBox or TextBox => element,
            null => null,
            _ => element.GetVisualDescendants().FirstOrDefault(c => c is AutoCompleteBox or TextBox) as Control,
        };

    private sealed class AttributeComparer(string attributeId) : IComparer
    {
        public int Compare(object? x, object? y) =>
            StringComparer.OrdinalIgnoreCase.Compare(
                (x as StudioCharacterRowViewModel)?.AttributeText(attributeId),
                (y as StudioCharacterRowViewModel)?.AttributeText(attributeId));
    }
}
