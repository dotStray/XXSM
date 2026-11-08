namespace Xxsm.Desktop.Views.Pages;

/// <summary>Whether a Ctrl+V on a page is the page's (a GameBanana address) or the focused box's.</summary>
internal static class PagePaste
{
    /// <summary>Consumes a page paste shortcut and starts the page's asynchronous paste action.</summary>
    public static void Handle(Visual page, KeyEventArgs e, Func<Task> paste)
    {
        if (!IsForPage(page, e))
        {
            return;
        }

        e.Handled = true;
        _ = paste();
    }

    /// <summary>Whether a key press is Ctrl+V the page should handle.</summary>
    /// <param name="page">The page whose handler is asking.</param>
    /// <param name="e">The key press.</param>
    /// <returns>True when it is Ctrl+V, nothing handled it already, and no text box has the focus.</returns>
    public static bool IsForPage(Visual page, KeyEventArgs e) =>
        !e.Handled
        && e.Key == Key.V
        && e.KeyModifiers.HasFlag(KeyModifiers.Control)
        && !IsTyping(page);

    /// <summary>Whether a text box has the focus, so a key is the user's typing and not a page's shortcut.</summary>
    public static bool IsTyping(Visual page) =>
        TopLevel.GetTopLevel(page)?.FocusManager?.GetFocusedElement() is TextBox or AutoCompleteBox;
}
