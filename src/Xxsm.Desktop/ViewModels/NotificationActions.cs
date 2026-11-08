namespace Xxsm.Desktop.ViewModels;

/// <summary>Attaches an undo action whose notice remains available until the action succeeds.</summary>
internal static class NotificationActions
{
    /// <summary>Dismisses the notice after successful undo, then runs any follow-up announcement.</summary>
    public static Notification AddWithUndo(
        this INotificationService notifications,
        NotificationSeverity severity,
        string title,
        string message,
        string? actionText,
        Func<Task<bool>>? undo,
        Action? afterDismiss = null)
    {
        Notification? notice = null;
        var action = undo is null ? null : new AsyncRelayCommand(async () =>
        {
            if (await undo().ConfigureAwait(true) && notice is not null)
            {
                // The offer is spent; a failed undo keeps its button.
                notifications.Dismiss(notice);
                afterDismiss?.Invoke();
            }
        });

        notice = notifications.Add(severity, title, message, action: action, actionText: undo is null ? null : actionText);
        return notice;
    }
}
