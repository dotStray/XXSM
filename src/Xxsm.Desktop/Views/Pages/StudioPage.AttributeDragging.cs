namespace Xxsm.Desktop.Views.Pages;

public partial class StudioPage
{

    // Reordering attributes in Game settings

    /// <summary>Starts dragging an attribute by its handle, captured by the list since the row can change.</summary>
    private void OnAttributeHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control { DataContext: StudioAttributeEditorViewModel attribute } handle
            || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _dragging = attribute;
        handle.Focus();
        e.Pointer.Capture(AttributeList);
        MarkDragging(true);
        e.Handled = true;
    }

    private void OnAttributeListPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragging is not { } attribute || _viewModel?.GameSettings is not { } settings)
        {
            return;
        }

        var from = settings.Attributes.IndexOf(attribute);
        var to = AttributeIndexAt(e.GetPosition(AttributeList).Y);

        if (from >= 0 && to >= 0 && from != to)
        {
            MarkDragging(false);
            settings.MoveAttribute(from, to);
            MarkDragging(true);
        }
    }

    private void OnAttributeListPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragging is not null)
        {
            e.Pointer.Capture(null);
            EndAttributeDrag();
            e.Handled = true;
        }
    }

    private void OnAttributeListCaptureLost(object? sender, PointerCaptureLostEventArgs e) => EndAttributeDrag();

    private void EndAttributeDrag()
    {
        MarkDragging(false);
        _dragging = null;
    }

    /// <summary>Up and Down move the attribute whose handle has the focus, and the focus goes with it.</summary>
    private void OnAttributeHandleKeyDown(object? sender, KeyEventArgs e)
    {
        if (sender is not Control { DataContext: StudioAttributeEditorViewModel attribute }
            || _viewModel?.GameSettings is not { } settings
            || e.Key is not (Key.Up or Key.Down))
        {
            return;
        }

        if (e.Key == Key.Up)
        {
            settings.MoveAttributeUp(attribute);
        }
        else
        {
            settings.MoveAttributeDown(attribute);
        }

        e.Handled = true;
        Dispatcher.UIThread.Post(() => HandleOf(attribute)?.Focus());
    }

    /// <summary>Which place in the list a point is over: the first row whose middle is below it, or the last.</summary>
    private int AttributeIndexAt(double y)
    {
        var count = AttributeList.ItemCount;

        for (var i = 0; i < count; i++)
        {
            if (AttributeList.ContainerFromIndex(i) is { } container
                && y < container.Bounds.Top + (container.Bounds.Height / 2))
            {
                return i;
            }
        }

        return count - 1;
    }

    private void MarkDragging(bool on)
    {
        if (_dragging is { } attribute
            && AttributeList.ContainerFromItem(attribute) is { } container
            && container.GetVisualDescendants().OfType<Grid>().FirstOrDefault(g => g.Classes.Contains("attributeRow")) is { } row)
        {
            row.Classes.Set("dragging", on);
        }
    }

    private Border? HandleOf(StudioAttributeEditorViewModel attribute) =>
        AttributeList.ContainerFromItem(attribute) is { } container
            ? container.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("dragHandle"))
            : null;
}
