using Avalonia.Automation;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;

namespace Xxsm.Desktop.Views.Pages;

public partial class StudioPage
{

    /// <summary>One column per attribute the game defines, before Hashes; built without bindings.</summary>
    private void SyncAttributeColumns()
    {
        if (_viewModel is null)
        {
            return;
        }

        var grid = CharacterGrid;

        foreach (var column in _attributeColumns)
        {
            grid.Columns.Remove(column);
        }

        _attributeColumns.Clear();

        // Before the spacer, so it joins the columns about the character.
        var at = grid.Columns.IndexOf(grid.Columns.First(c => Equals(c.Tag, SpacerTag)));

        foreach (var attribute in _viewModel.AttributeColumns)
        {
            var id = attribute.Id;
            var column = new DataGridTemplateColumn
            {
                Header = attribute.Header,
                Tag = AttributeTagPrefix + id,
                Width = new DataGridLength(AttributeWidth),
                MinWidth = 60,
                CustomSortComparer = new AttributeComparer(id),
                CellTemplate = new FuncDataTemplate<StudioCharacterRowViewModel>((_, _) => RowText(row => row.AttributeText(id))),
                CellEditingTemplate = new FuncDataTemplate<StudioCharacterRowViewModel>((row, _) =>
                {
                    var box = new AutoCompleteBox
                    {
                        Text = row?.AttributeText(id) ?? string.Empty,
                        ItemsSource = attribute.Suggestions,
                    };
                    box.Classes.Add("cell");
                    AutomationProperties.SetName(box, attribute.Header);
                    return box;
                }),
            };

            grid.Columns.Insert(at++, column);
            _attributeColumns.Add(column);
        }

        ApplyWidths();
    }

    private void OnWidthsLoaded(object? sender, EventArgs e) => ApplyWidths();

    private void OnWidthsForgotten(object? sender, string table)
    {
        if (table == WidthsTable)
        {
            ApplyWidths();
        }
    }

    /// <summary>Gives each column its remembered width and fits the others to what they hold, once drawn.</summary>
    private void ApplyWidths()
    {
        if (_viewModel is not { } page)
        {
            return;
        }

        var remembered = page.ColumnWidths.For(WidthsTable);

        foreach (var column in CharacterGrid.Columns)
        {
            if (column.Tag is string { Length: > 0 } tag && column.CanUserResize && !remembered.ContainsKey(tag))
            {
                column.Width = new DataGridLength(_designWidths.TryGetValue(tag, out var width) ? width : AttributeWidth);
            }
        }

        _sizer.Apply(remembered);

        if (!_isFitPending)
        {
            _isFitPending = true;
            CharacterGrid.LayoutUpdated += OnGridLayoutUpdated;
        }

        Dispatcher.UIThread.Post(FitUnsizedColumns, DispatcherPriority.Loaded);
    }

    private void OnGridLayoutUpdated(object? sender, EventArgs e) => FitUnsizedColumns();

    /// <summary>Gives the spacer column the width the others leave; written only when a pixel out.</summary>
    private void UpdateSpacer()
    {
        if (_isSpacing
            || CharacterGrid.Columns.FirstOrDefault(c => Equals(c.Tag, SpacerTag)) is not { } spacer)
        {
            return;
        }

        var viewport = ColumnsWidth();

        if (viewport <= 0)
        {
            return;
        }

        var used = CharacterGrid.Columns
            .Where(column => column.IsVisible && !ReferenceEquals(column, spacer))
            .Sum(column => column.ActualWidth);

        var slack = Math.Max(SpacerMinimum, viewport - used);

        if (Math.Abs(spacer.ActualWidth - slack) < 1)
        {
            return;
        }

        _isSpacing = true;

        try
        {
            spacer.Width = new DataGridLength(slack);
        }
        finally
        {
            _isSpacing = false;
        }
    }

    /// <summary>Keeps the Problems panel at full width while there is room, narrowing it before the table.</summary>
    private void SizeProblemsPanel()
    {
        var page = Bounds.Width;

        if (page <= 0)
        {
            return;
        }

        _viewModel?.SetPageWidth(page);

        var width = Math.Clamp(Math.Round(page - TableRoom), ProblemsNarrow, ProblemsWide);

        if (Math.Abs(ProblemsPanel.Width - width) >= 1)
        {
            ProblemsPanel.Width = width;
        }
    }

    /// <summary>The width the table has for its columns: its own, less the scroll bar drawn over the headers.</summary>
    private double ColumnsWidth()
    {
        var headers = CharacterGrid.GetVisualDescendants()
            .OfType<Control>()
            .FirstOrDefault(c => c.Name == "PART_ColumnHeadersPresenter");

        if (headers is null)
        {
            return 0;
        }

        var bar = CharacterGrid.GetVisualDescendants()
            .OfType<ScrollBar>()
            .FirstOrDefault(b => b.Name == "PART_VerticalScrollbar");

        return headers.Bounds.Width - (bar is { IsVisible: true } ? bar.Bounds.Width : 0);
    }

    private void FitUnsizedColumns()
    {
        if (!_isFitPending || _viewModel is not { } page)
        {
            return;
        }

        if (page.Rows.Count > 0 && !_sizer.CanMeasure)
        {
            return;
        }

        _isFitPending = false;
        CharacterGrid.LayoutUpdated -= OnGridLayoutUpdated;

        if (page.Rows.Count > 0)
        {
            _sizer.FitUnsized(page.ColumnWidths.For(WidthsTable), MaxFittedWidth);
        }
    }

    private static TextBlock RowText(Func<StudioCharacterRowViewModel, string> read)
    {
        var text = new TextBlock();
        text.Classes.Add("cell");
        text.DataContextChanged += (_, _) =>
            text.Text = text.DataContext is StudioCharacterRowViewModel row ? read(row) : string.Empty;
        return text;
    }
}
