namespace Xxsm.Desktop.ViewModels;

/// <summary>The notice a profile or randomiser run leaves, with an Undo for that run by its id.</summary>
public sealed class SwitchRunNotices(
    IModSwitcher switcher,
    INotificationService notifications,
    ViewModelWorkRunner work,
    ITextCatalogue text,
    Func<CancellationToken, Task> rescan)
{

    /// <summary>Says what a run did, with an Undo if it changed anything, and a notice per mod not switched.</summary>
    /// <param name="modsDirectory">The Mods folder the run was in.</param>
    /// <param name="result">What the run did.</param>
    /// <param name="title">The notice's headline: the profile's name, or the randomiser's.</param>
    /// <returns>The summary notice.</returns>
    public Notification Report(string modsDirectory, ModSwitchRunResult result, string title)
    {
        ArgumentNullException.ThrowIfNull(result);

        var canUndo = result.ChangedCount > 0;
        var done = text.Format(
            nameof(Strings.SwitchRun_Done), text.Mods(result.EnabledCount), text.Mods(result.DisabledCount));

        var notice = notifications.AddWithUndo(
            result.Failures.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
            title,
            result.Failures.Count > 0
                ? done + " " + text.ForCount(result.Failures.Count, nameof(Strings.SwitchRun_Failures_One), nameof(Strings.SwitchRun_Failures), text.Mods(result.Failures.Count))
                : done,
            canUndo ? text[nameof(Strings.Notifications_Undo)] : null,
            canUndo ? () => UndoAsync(modsDirectory, result.RunId) : null);

        foreach (var failure in result.Failures)
        {
            notifications.Add(NotificationSeverity.Error, failure.ModName, failure.Error!);
        }

        return notice;
    }

    private Task<bool> UndoAsync(string modsDirectory, string runId) => work.RunAsync(
        text[nameof(Strings.Notifications_Undo)],
        async ct =>
        {
            var undone = await switcher.UndoAsync(modsDirectory, runId, ct).ConfigureAwait(true);

            await rescan(ct).ConfigureAwait(true);

            notifications.Add(
                undone.NotRestored.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
                text[nameof(Strings.Notifications_Undo)],
                undone.NotRestored.Count > 0
                    ? text.ForCount(undone.NotRestored.Count, nameof(Strings.SwitchRun_Undone_WithSkips_One), nameof(Strings.SwitchRun_Undone_WithSkips),
                        text.Mods(undone.RestoredCount),
                        text.Mods(undone.NotRestored.Count))
                    : text.Format(nameof(Strings.SwitchRun_Undone), text.Mods(undone.RestoredCount)));

            foreach (var skipped in undone.NotRestored)
            {
                notifications.Add(NotificationSeverity.Warning, skipped.From, skipped.Reason!);
            }
        },
        CancellationToken.None);
}
