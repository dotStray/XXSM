using Xxsm.Desktop.Controls;

namespace Xxsm.Desktop.Views.Pages;

/// <summary>Pack Studio: only the table's plumbing, carrying the selection both ways across rebuilds.</summary>
public partial class StudioPage : UserControl
{
    /// <summary>The <see cref="DataGridColumn.Tag"/> of the Name column.</summary>
    public const string NameTag = "name";

    /// <summary>The <see cref="DataGridColumn.Tag"/> of the Internal name column.</summary>
    public const string InternalNameTag = "internalName";

    /// <summary>The <see cref="DataGridColumn.Tag"/> of the Aliases column.</summary>
    public const string AliasesTag = "aliases";

    /// <summary>The <see cref="DataGridColumn.Tag"/> of the Outfit of column.</summary>
    public const string OutfitOfTag = "outfitOf";

    /// <summary>The <see cref="DataGridColumn.Tag"/> of the Hashes column.</summary>
    public const string HashesTag = "hashes";

    /// <summary>The <see cref="DataGridColumn.Tag"/> of the Picture column.</summary>
    public const string PictureTag = "picture";

    /// <summary>The tag of the empty column that keeps Hashes and Problems at the right-hand edge.</summary>
    public const string SpacerTag = "spacer";

    /// <summary>What an attribute column's tag starts with; the attribute's id follows.</summary>
    public const string AttributeTagPrefix = "attribute:";

    /// <summary>The table's name among the remembered column widths.</summary>
    public const string WidthsTable = StudioPageViewModel.ColumnWidthsTable;

    /// <summary>The widest a column is made when it is fitted to what it holds rather than dragged.</summary>
    public const double MaxFittedWidth = 260;

    /// <summary>An attribute column's width before it is fitted, and in a draft with no characters yet.</summary>
    private const double AttributeWidth = 110;

    /// <summary>The narrowest the spacer goes: not zero, or the sizer loses its header and cells.</summary>
    private const double SpacerMinimum = 1;

    /// <summary>The Problems panel's width when the page has the room for it.</summary>
    private const double ProblemsWide = 320;

    /// <summary>The narrowest the Problems panel goes before the table gives up width instead.</summary>
    private const double ProblemsNarrow = 300;

    /// <summary>The width the table is left with before the Problems panel starts to give any up.</summary>
    private const double TableRoom = 320;

    private readonly List<DataGridColumn> _attributeColumns = [];
    private readonly Dictionary<string, double> _designWidths = new(StringComparer.Ordinal);
    private readonly DataGridColumnSizer _sizer;
    private bool _isFitPending;
    private bool _isSpacing;
    private readonly DataGridCurrentRow _currentRow;
    private bool _isBarShown;
    private StudioAttributeEditorViewModel? _dragging;
    private StudioPageViewModel? _viewModel;
    private bool _syncing;

    /// <summary>Creates the view.</summary>
    public StudioPage()
    {
        InitializeComponent();

        CharacterGrid.AddHandler(PointerPressedEvent, OnGridPointerPressed, RoutingStrategies.Tunnel);
        CharacterGrid.AddHandler(KeyDownEvent, OnGridKeyDown);

        _sizer = new DataGridColumnSizer(CharacterGrid, MeasureHost);
        _sizer.Resized += (_, widths) => _viewModel?.ColumnWidths.Remember(WidthsTable, widths);

        foreach (var column in CharacterGrid.Columns)
        {
            if (column.Tag is string { Length: > 0 } tag && column.Width.IsAbsolute)
            {
                _designWidths[tag] = column.Width.Value;
            }
        }

        CharacterGrid.LayoutUpdated += (_, _) => UpdateSpacer();

        SizeChanged += (_, _) => SizeProblemsPanel();

        _currentRow = new DataGridCurrentRow(CharacterGrid);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);

        // The selection can arrive before the grid has its rows; it is put back once they come.
        CharacterGrid.PropertyChanged += (_, e) =>
        {
            if (e.Property == ItemsControl.ItemsSourceProperty || e.Property == DataGrid.ItemsSourceProperty)
            {
                SyncSelection();
            }
        };
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        Attach(DataContext as StudioPageViewModel);
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Attach(DataContext as StudioPageViewModel);
    }

    /// <inheritdoc />
    /// <remarks>Unsubscribes: the page outlives this view.</remarks>
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Attach(null);
        base.OnDetachedFromVisualTree(e);
    }

    private void Attach(StudioPageViewModel? viewModel)
    {
        if (ReferenceEquals(viewModel, _viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelChanged;
            _viewModel.ColumnWidths.Loaded -= OnWidthsLoaded;
            _viewModel.ColumnWidths.Forgotten -= OnWidthsForgotten;
            _viewModel.CellEditRequested -= OnCellEditRequested;
            CharacterGrid.LayoutUpdated -= OnGridLayoutUpdated;
            _isFitPending = false;
        }

        _viewModel = viewModel;

        if (_viewModel is not null)
        {
            _isBarShown = _viewModel.IsSelectionBarVisible;
            _viewModel.PropertyChanged += OnViewModelChanged;
            _viewModel.ColumnWidths.Loaded += OnWidthsLoaded;
            _viewModel.ColumnWidths.Forgotten += OnWidthsForgotten;
            _viewModel.CellEditRequested += OnCellEditRequested;
            SyncAttributeColumns();
            ApplyWidths();
            SyncSelection();
            ShowTickColumn(_viewModel.IsSelectMode);

            if (Bounds.Width > 0)
            {
                _viewModel.SetPageWidth(Bounds.Width);
            }
        }
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StudioPageViewModel.SelectedRows))
        {
            SyncSelection();
        }
        else if (e.PropertyName == nameof(StudioPageViewModel.AttributeColumns))
        {
            SyncAttributeColumns();
        }
        else if (e.PropertyName == nameof(StudioPageViewModel.IsDraftOpen) && _viewModel is { IsDraftOpen: true })
        {
            ApplyWidths();
        }
        else if (e.PropertyName == nameof(StudioPageViewModel.IsSelectMode) && _viewModel is { } page)
        {
            ShowTickColumn(page.IsSelectMode);
        }
        else if (e.PropertyName == nameof(StudioPageViewModel.IsSelectionBarVisible) && _viewModel is { } owner)
        {
            if (owner.IsSelectionBarVisible && !_isBarShown)
            {
                _currentRow.KeepInSight();
            }

            _isBarShown = owner.IsSelectionBarVisible;
        }
    }

    /// <summary>While the Character Manager is open, a picture dropped anywhere is its portrait.</summary>
    private void OnDragOver(object? sender, DragEventArgs e)
    {
        if (_viewModel is { CharacterManager.IsEditorShowing: true })
        {
            e.DragEffects = DroppedPictures.MightBePicture(e.DataTransfer) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (_viewModel is { CharacterManager.IsEditorShowing: true } page)
        {
            e.Handled = true;

            if (DroppedPictures.Read(e.DataTransfer) is { } picture)
            {
                _ = page.CharacterManager.DropPortraitAsync(picture);
            }
        }
    }
}
