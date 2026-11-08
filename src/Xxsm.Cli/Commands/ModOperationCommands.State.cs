namespace Xxsm.Cli.Commands;

internal static partial class ModOperationCommands
{

    private static Command CreateList()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        return new Command("list", "List the mods in a Mods folder.") { mods, game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var inventory = await provider
                .GetRequiredService<IModRepository>()
                .ScanAsync(modsDirectory, cancellationToken)
                .ConfigureAwait(false);

            var report = ModsReportBuilder.Build(inventory, knownVariants: null);

            return CliOutput.WriteReport(parse, report, () =>
            {
                ModsReportBuilder.WriteHuman(report);
                return 0;
            });
        });
    }

    private static Command CreateSetEnabled(string name, bool enabled)
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder, in either state.");

        return new Command(
            name,
            enabled
                ? "Enable a mod, so 3DMigoto loads it."
                : "Disable a mod, so 3DMigoto ignores it.")
        {
            folder,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var result = await provider
                .GetRequiredService<IModFileOperations>()
                .SetEnabledAsync(parse.GetValue(folder)!, enabled, cancellationToken)
                .ConfigureAwait(false);

            Report(parse, result);
            return 0;
        });
    }

    /// <summary><c>xxsm mod disable-all</c>: every mod off as one run, undone with <c>xxsm switches undo</c>.</summary>
    private static Command CreateDisableAll()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var dryRun = CliOptions.Option<bool>("--dry-run", "Show what would be switched off and change nothing.");

        return new Command(
            "disable-all",
            "Switch every mod in the Mods folder off, so 3DMigoto loads none. Undo with: xxsm switches undo")
        {
            mods,
            game,
            dryRun,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var profiles = provider.GetRequiredService<IProfileService>();
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var plan = await profiles.PlanAllOffAsync(modsDirectory, cancellationToken).ConfigureAwait(false);
            var run = !parse.GetValue(dryRun) && !plan.IsEmpty
                ? await profiles.ApplyAsync(plan, cancellationToken).ConfigureAwait(false)
                : null;

            var errors = run?.Outcomes
                             .Where(outcome => !outcome.Succeeded)
                             .ToDictionary(outcome => outcome.Switch.ModFolder, outcome => outcome.Error, PathComparer.Instance)
                         ?? new Dictionary<string, string?>(PathComparer.Instance);

            var report = new DisableAllReport(
                run is not null,
                run?.RunId,
                plan.DisableCount,
                plan.UnchangedCount,
                [.. plan.Switches.Select(change => new ProfileSwitchReport(change.Mod.Path, false, errors.GetValueOrDefault(change.Mod.Path)))],
                errors.Count);

            return CliOutput.WriteReport(parse, report, () =>
            {
                foreach (var change in report.Switches)
                {
                    Console.Out.WriteLine(change.Error is { } error ? $"  fail  {change.Mod}  —  {error}" : $"  off   {change.Mod}");
                }

                if (report.RunId is { } runId)
                {
                    Console.Out.WriteLine(
                        $"{EnglishCount.Plural(report.DisableCount - report.FailureCount, "mod", "mods")} switched off. " +
                        $"Undo with: xxsm switches undo --run {runId}");
                }
                else if (plan.IsEmpty)
                {
                    Console.Out.WriteLine("Nothing to switch: every mod is already off.");
                }
                else
                {
                    Console.Out.WriteLine($"{EnglishCount.Plural(report.DisableCount, "mod", "mods")} would be switched off (--dry-run).");
                }

                return report.FailureCount > 0 ? 1 : 0;
            }, () => report.FailureCount > 0 ? 1 : 0);
        });
    }
}
