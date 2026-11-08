namespace Xxsm.Cli.Commands;
/// <summary><c>xxsm switches …</c>: the runs of a profile or the randomiser, and undoing one.</summary>
internal static class SwitchesCommand
{
    /// <summary>Builds the command.</summary>
    public static Command Create() => new(
        "switches",
        "The mods a profile or the randomiser switched on and off, and undoing a run of them.")
    {
        CreateList(),
        CreateUndo(),
    };

    private static Command CreateList()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        return new Command("list", "List the runs recorded in a Mods folder, newest first.") { mods, game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var switcher = provider.GetRequiredService<IModSwitcher>();
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var runs = await switcher.ListRunsAsync(modsDirectory, cancellationToken).ConfigureAwait(false);

            var report = new SwitchRunsReport(
                modsDirectory,
                switcher.GetJournalPath(modsDirectory),
                [
                    .. runs.Select(run => new SwitchRunReport(
                        run.RunId,
                        run.At,
                        run.Source switch
                        {
                            ModSwitchSource.Profile => "profile",
                            ModSwitchSource.AllOff => "all-off",
                            ModSwitchSource.Install => "install",
                            _ => "randomiser",
                        },
                        run.Label,
                        run.SwitchCount,
                        run.UndoneCount,
                        run.IsFullyUndone)),
                ]);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Mods folder", PathDisplay.Show(report.ModsDirectory)),
                    ("Journal", PathDisplay.Show(report.JournalPath)),
                    ("Runs", report.Runs.Count.ToString(CultureInfo.InvariantCulture)),
                ]);

                foreach (var run in report.Runs)
                {
                    var what = run.Label is { Length: > 0 } label ? $"{run.Source} '{label}'" : run.Source;
                    var state = run.FullyUndone ? "undone" : "undoable";

                    Console.Out.WriteLine(
                        $"  {run.RunId}  {run.At.ToString("u", CultureInfo.InvariantCulture)}  {what}  " +
                        $"{EnglishCount.Plural(run.SwitchCount, "switch", "switches")}  {state}");
                }

                return 0;
            });
        });
    }

    private static Command CreateUndo()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var run = CliOptions.Option<string?>("--run",
            "The run to undo. Defaults to the most recent one that has not been undone.");

        return new Command("undo", "Switch every mod a run switched back the way it was.") { mods, game, run }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var result = await provider.GetRequiredService<IModSwitcher>()
                .UndoAsync(modsDirectory, parse.GetValue(run), cancellationToken)
                .ConfigureAwait(false);

            var report = new SwitchUndoReport(
                result.RunId,
                result.RestoredCount,
                result.NotRestored.Count,
                [.. result.Outcomes.Select(outcome => new SwitchUndoRowReport(outcome.From, outcome.To, outcome.Restored, outcome.Reason))]);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Run", report.RunId),
                    ("Put back", report.RestoredCount.ToString(CultureInfo.InvariantCulture)),
                    ("Skipped", report.SkippedCount.ToString(CultureInfo.InvariantCulture)),
                ]);

                foreach (var row in report.Rows)
                {
                    Console.Out.WriteLine(row.Restored
                        ? $"  ok    {row.From}  ->  {row.To}"
                        : $"  skip  {row.From}  —  {row.Reason}");
                }

                return report.SkippedCount > 0 ? 1 : 0;
            }, () => report.SkippedCount > 0 ? 1 : 0);
        });
    }
}

