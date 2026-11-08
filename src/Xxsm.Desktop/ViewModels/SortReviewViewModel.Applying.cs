namespace Xxsm.Desktop.ViewModels;

public sealed partial class SortReviewViewModel
{

    /// <summary>Moves the mods whose rows are still ticked.</summary>
    [RelayCommand]
    private Task ApplyAsync()
    {
        if (_plan is not { } plan || !CanApply || game.Data is not { } data)
        {
            return Task.CompletedTask;
        }

        var rows = ShownMoves.Where(row => row.IsSelected).Select(row => row.Row).ToList();

        // Unticked under a character is remembered, so the next sort does not ask again.
        var unticked = ShownMoves.Where(row => !row.IsSelected).Select(row => row.Row).ToList();

        return work.RunAsync(
            Heading,
            async ct =>
            {
                if (unticked.Count > 0)
                {
                    ReportKept(await runner.KeepAsync(unticked, data, ct).ConfigureAwait(true));
                }

                if (rows.Count == 0)
                {
                    Close();
                    await rescan(ct).ConfigureAwait(true);
                    return;
                }

                var result = await runner.ApplyAsync(plan.ModsDirectory, rows, ct).ConfigureAwait(true);

                Close();
                await rescan(ct).ConfigureAwait(true);

                // The undo offer lives on the notice: the review has closed by now.
                notifications.AddWithUndo(
                    result.Failures.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
                    text[nameof(Strings.SortReview_Heading)],
                    result.Failures.Count > 0
                        ? text.Format(
                            nameof(Strings.SortReview_Done_WithFailures),
                            text.Mods(result.MovedCount),
                            text.Mods(result.Failures.Count),
                            result.RunId)
                        : text.Format(
                            nameof(Strings.SortReview_Done), text.Mods(result.MovedCount), result.RunId),
                    undo: result.MovedCount > 0 ? () => UndoAsync(plan.ModsDirectory, result.RunId) : null,
                    actionText: result.MovedCount > 0 ? text[nameof(Strings.Notifications_Undo)] : null);

                foreach (var failure in result.Failures)
                {
                    notifications.Add(
                        NotificationSeverity.Error, failure.Row.Mod.DisplayName, failure.Error!);
                }
            },
            CancellationToken.None);
    }

    /// <summary>Puts a whole sort run back, by its id rather than the latest; what cannot come back is named.</summary>
    private Task<bool> UndoAsync(string modsDirectory, string runId) => work.RunAsync(
        text[nameof(Strings.Notifications_Undo)],
        async ct =>
        {
            var undone = await runner.UndoAsync(modsDirectory, runId, ct).ConfigureAwait(true);

            await rescan(ct).ConfigureAwait(true);

            notifications.Add(
                undone.Skipped.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
                text[nameof(Strings.Notifications_Undo)],
                undone.Skipped.Count > 0
                    ? text.ForCount(undone.Skipped.Count, nameof(Strings.SortReview_Undone_WithSkips_One), nameof(Strings.SortReview_Undone_WithSkips),
                        text.Mods(undone.RestoredCount),
                        text.Mods(undone.Skipped.Count))
                    : text.Format(
                        nameof(Strings.SortReview_Undone), text.Mods(undone.RestoredCount)));

            foreach (var skipped in undone.Skipped)
            {
                notifications.Add(NotificationSeverity.Warning, skipped.From, skipped.Note!);
            }
        },
        CancellationToken.None);

    /// <summary>Says what keeping the unticked rows did.</summary>
    private void ReportKept(SortKeepResult kept)
    {
        if (kept.Remembered.Count > 0)
        {
            notifications.Add(
                NotificationSeverity.Information,
                text[nameof(Strings.SortReview_Heading)],
                text.Format(nameof(Strings.SortReview_Kept), text.Mods(kept.Remembered.Count)));
        }

        foreach (var failure in kept.Failures)
        {
            notifications.Add(NotificationSeverity.Error, failure.Row.Mod.DisplayName, failure.Error);
        }
    }
}
