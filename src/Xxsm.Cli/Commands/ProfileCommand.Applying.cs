namespace Xxsm.Cli.Commands;

internal static partial class ProfileCommand
{

    private static Command CreateApply()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        var dryRun = CliOptions.Option<bool>("--dry-run", "Show what would be switched and change nothing.");

        return new Command(
            "apply",
            "Switch on the mods a profile lists and switch every other mod off. " +
            "Undo with: xxsm switches undo")
        {
            profile,
            mods,
            game,
            dryRun,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var profiles = provider.GetRequiredService<IProfileService>();
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var plan = await profiles.PlanApplyAsync(modsDirectory, parse.GetValue(profile)!, cancellationToken)
                .ConfigureAwait(false);

            ModSwitchRunResult? run = null;

            if (!parse.GetValue(dryRun) && !plan.IsEmpty)
            {
                run = await profiles.ApplyAsync(plan, cancellationToken).ConfigureAwait(false);
            }

            var errors = run?.Outcomes
                             .Where(outcome => !outcome.Succeeded)
                             .ToDictionary(outcome => outcome.Switch.ModFolder, outcome => outcome.Error, PathComparer.Instance)
                         ?? new Dictionary<string, string?>(PathComparer.Instance);

            var report = new ProfileApplyReport(
                plan.Profile.Name,
                run is not null,
                run?.RunId,
                plan.EnableCount,
                plan.DisableCount,
                plan.UnchangedCount,
                [
                    .. plan.Switches.Select(change => new ProfileSwitchReport(
                        change.Mod.Path, change.Enable, errors.GetValueOrDefault(change.Mod.Path))),
                ],
                [.. plan.Missing.Select(entry => new ProfileEntryReport(entry.Id, entry.Path, entry.Name))],
                [
                    .. plan.Copies.Select(copy => new ProfileCopyReport(
                        copy.Entry.Path, copy.Chosen.Path, [.. copy.Others.Select(other => other.Path)])),
                ],
                errors.Count);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Profile", report.Profile),
                    ("Switch on", report.EnableCount.ToString(CultureInfo.InvariantCulture)),
                    ("Switch off", report.DisableCount.ToString(CultureInfo.InvariantCulture)),
                    ("Already right", report.UnchangedCount.ToString(CultureInfo.InvariantCulture)),
                    ("Not found", report.Missing.Count.ToString(CultureInfo.InvariantCulture)),
                ]);

                foreach (var change in report.Switches)
                {
                    Console.Out.WriteLine(change.Error is { } error
                        ? $"  fail  {change.Mod}  —  {error}"
                        : $"  {(change.Enable ? "on " : "off")}   {change.Mod}");
                }

                foreach (var entry in report.Missing)
                {
                    Console.Out.WriteLine($"  gone  {PathDisplay.Show(entry.Path)}");
                }

                foreach (var copy in report.Copies)
                {
                    Console.Out.WriteLine($"  copy  {PathDisplay.Show(copy.Path)} is there more than once; switching on {copy.Chosen}");
                }

                if (report.RunId is { } runId)
                {
                    Console.Out.WriteLine($"Undo with: xxsm switches undo --run {runId}");
                }
                else if (parse.GetValue(dryRun))
                {
                    Console.Out.WriteLine("Nothing was switched (--dry-run).");
                }
                else
                {
                    Console.Out.WriteLine("Nothing to switch: every mod is already as the profile has it.");
                }

                return report.FailureCount > 0 ? 1 : 0;
            }, () => report.FailureCount > 0 ? 1 : 0);
        });
    }

    private static ProfileReport Report(ModProfile profile, bool withEntries) => new(
        profile.Id,
        profile.Name,
        profile.ReadOnly,
        profile.CreatedAt,
        profile.UpdatedAt,
        profile.Enabled.Count,
        withEntries ? [.. profile.Enabled.Select(entry => new ProfileEntryReport(entry.Id, entry.Path, entry.Name))] : null);
}
