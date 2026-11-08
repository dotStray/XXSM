using Xxsm.Packs.GameBanana;

namespace Xxsm.Cli.Commands;

internal static partial class ModGameBananaCommands
{

    /// <summary><c>xxsm mod update</c>: replace a mod with its page's newer version, dry by default.</summary>
    private static Command CreateUpdate()
    {
        var folder = CliOptions.Argument<string>("folder",
            "The mod's own folder. It must be linked to a GameBanana page.");

        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();

        var fileId = CliOptions.Option<long?>("--file",
            "Which of the page's files, by its id. Without it, the one the mod came from, or the "
                + "page's only file; a page with several files and no record of which one is listed instead.");

        var apply = CliOptions.Option<bool>("--apply", "Actually replace the mod. Without it nothing is changed.");

        var dropIniChanges = CliOptions.Option<bool>("--drop-ini-changes",
            "Leave the new version's INIs as its author made them. Without it, the key and default changes " +
                          "made in XXSM are made again in the new version.");

        return new Command(
            "update",
            "Replace a mod with the newer version on its GameBanana page. Shows every file that "
            + "changes first; the previous version goes to the trash.")
        {
            folder, mods, game, fileId, apply, dropIniChanges,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var updater = provider.GetRequiredService<IModUpdater>();

            using var plan = await updater
                .PlanAsync(parse.GetValue(folder)!, parse.GetValue(game), parse.GetValue(fileId), cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            plan.KeepIniChanges = !parse.GetValue(dropIniChanges);

            var result = parse.GetValue(apply)
                ? await updater.ApplyAsync(plan, modsDirectory, cancellationToken).ConfigureAwait(false)
                : null;

            var report = new ModUpdatePlanReport(
                plan.ModFolder,
                plan.InstalledVersion,
                plan.NewVersion,
                plan.File.IdRow,
                plan.File.File,
                [
                    .. plan.Changes.Select(change => new ModUpdateChangeReport(
                        change.RelativePath, CliOutput.Camel(change.Kind.ToString()), change.MayBeEdited)),
                ],
                plan.UnchangedCount,
                result is not null,
                result?.Previous.TrashedPath,
                plan.KeepIniChanges,
                Carried(result?.Carried));

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(report);

                return 0;
            }

            WriteUpdatePlan(report);

            return 0;
        });
    }

    private static void WriteUpdatePlan(ModUpdatePlanReport report)
    {
        Console.Out.WriteLine(
            $"{PathDisplay.Show(report.ModFolder)}: {report.InstalledVersion ?? "(no version)"} -> {report.NewVersion ?? "(no version)"}"
            + $"  from {report.FileName} ({report.FileId?.ToString(CultureInfo.InvariantCulture)})");

        foreach (var change in report.Changes)
        {
            Console.Out.WriteLine(
                $"  {change.Kind,-9} {PathDisplay.Show(change.Path)}{(change.MayBeEdited ? "   (changed since it was added — edited?)" : string.Empty)}");
        }

        Console.Out.WriteLine($"  {EnglishCount.Plural(report.Unchanged, "file", "files")} unchanged.");

        foreach (var carried in report.CarriedIniChanges)
        {
            Console.Out.WriteLine(carried.Outcome switch
            {
                "clashed" => $"  Kept yours  {carried.File} [{carried.Section}] {carried.Name} = {carried.Yours} (the new version has {carried.NewAuthor})",
                "missing" => $"  Not carried {carried.File} [{carried.Section}] {carried.Name} = {carried.Yours} (the new version has no such line)",
                _ => $"  Carried     {carried.File} [{carried.Section}] {carried.Name} = {carried.Yours}",
            });
        }

        Console.Out.WriteLine(report.Applied
            ? $"Updated. The previous version is in the trash: {report.TrashedTo}"
            : "Nothing was changed. Add --apply to update it.");
    }

    private static List<ModIniCarriedReport> Carried(IniCarryReport? carried) =>
        carried is null
            ? []
            :
            [
                .. carried.Applied.Select(item => Carried(item, "applied")),
                .. carried.Clashed.Select(item => Carried(item, "clashed")),
                .. carried.Missing.Select(item => Carried(item, "missing")),
            ];

    private static ModIniCarriedReport Carried(IniCarried item, string outcome) =>
        new(item.File, item.Change.Section, item.Change.Name, item.Change.Current, item.NewAuthorValue, outcome);

    /// <summary><c>xxsm mod updates</c>: what has a newer version; no network without <c>--check</c>.</summary>
    private static Command CreateUpdates()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();

        var check = CliOptions.Option<bool>("--check",
            "Ask GameBanana about every mod that is due. Without it, only what is already known is shown.");

        var force = CliOptions.Option<bool>("--force",
            "With --check, ask about every linked mod however recently it was asked about.");

        var accept = CliOptions.Option<string?>("--accept",
            "Take one mod off the list by agreeing that what is installed is current. "
                + "Takes the mod's folder.");

        var pretend = CliOptions.Option<string?>("--pretend",
            "Mark one mod as having an update without asking GameBanana, to see what the mark "
                + "looks like. Takes the mod's folder; the mod must be linked to a page. Needs "
                + "\"developerTools\": true in the gameBanana block of settings.json.");

        var pretendVersion = CliOptions.Option<string?>("--pretend-version",
            "With --pretend, the version to show as the newer one. Default: test.");

        return new Command(
            "updates", "Show which mods have a newer version on GameBanana. Never downloads anything.")
        {
            mods, game, check, force, accept, pretend, pretendVersion,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var checker = provider.GetRequiredService<IModUpdateChecker>();

            if (parse.GetValue(accept) is { Length: > 0 } accepted)
            {
                var cleared = await checker.AcceptAsync(accepted, cancellationToken).ConfigureAwait(false);

                if (parse.GetValue(GlobalOptions.Json))
                {
                    CliJson.Write(new ModUpdateAcceptReport(accepted, cleared));

                    return 0;
                }

                Console.Out.WriteLine(cleared
                    ? $"'{accepted}' is no longer listed as having an update."
                    : $"'{accepted}' was not listed as having an update.");

                return 0;
            }

            if (parse.GetValue(pretend) is { Length: > 0 } pretended)
            {
                var marked = await checker
                    .PretendAsync(pretended, parse.GetValue(pretendVersion) ?? "test", cancellationToken)
                    .ConfigureAwait(false);

                if (parse.GetValue(GlobalOptions.Json))
                {
                    CliJson.Write(new ModUpdatePretendReport(pretended, marked));

                    return marked ? 0 : 1;
                }

                if (!marked)
                {
                    CliOutput.WriteError(
                        $"'{pretended}' is not linked to a GameBanana page, so there is no update to pretend. "
                        + "Link it first with 'xxsm mod link <folder> <address>'.");

                    return 1;
                }

                Console.Out.WriteLine(
                    $"'{pretended}' is now marked as having an update. Nothing was asked of GameBanana. "
                    + "--accept clears it.");

                return 0;
            }

            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            ModUpdatesReport report;

            if (parse.GetValue(check))
            {
                var run = await checker
                    .CheckAsync(modsDirectory, parse.GetValue(force), cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                report = new ModUpdatesReport(
                    modsDirectory,
                    true,
                    run.Linked,
                    run.NotDue,
                    [.. run.Updates.Select(Describe)],
                    [.. run.Checked.Select(Describe)]);
            }
            else
            {
                var known = await checker.ReadAsync(modsDirectory, cancellationToken).ConfigureAwait(false);

                report = new ModUpdatesReport(
                    modsDirectory,
                    false,
                    known.Count,
                    0,
                    [.. known.Where(status => status.HasUpdate).Select(Describe)],
                    [.. known.Select(Describe)]);
            }

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(report);

                return 0;
            }

            WriteUpdates(report);

            return 0;
        });
    }

    private static void WriteUpdates(ModUpdatesReport report)
    {
        CliOutput.WriteRows(
        [
            ("Mods", PathDisplay.Show(report.ModsDirectory)),
            ("Linked to GameBanana", report.Linked.ToString(CultureInfo.InvariantCulture)),
        ]);

        Console.Out.WriteLine();

        if (report.Linked == 0)
        {
            Console.Out.WriteLine(
                "No mod here records a GameBanana page. 'xxsm mod fetch <folder> --url …' links one.");

            return;
        }

        if (report.Updates.Count == 0)
        {
            Console.Out.WriteLine(report.Checked
                ? "Everything is current."
                : "Nothing is marked as having an update. Add --check to ask GameBanana.");
        }
        else
        {
            Console.Out.WriteLine(
                $"{EnglishCount.Plural(report.Updates.Count, "mod", "mods")} with a newer version:");
            Console.Out.WriteLine();

            foreach (var status in report.Updates)
            {
                var change = (status.InstalledVersion, status.LatestVersion) switch
                {
                    ({ Length: > 0 } from, { Length: > 0 } to) => $"  {from} -> {to}",
                    ({ Length: > 0 } from, _) => $"  {from} -> ?",
                    _ => string.Empty,
                };

                Console.Out.WriteLine($"  {status.Name}{change}");
                Console.Out.WriteLine($"    {status.PageUrl}");
                Console.Out.WriteLine($"    {PathDisplay.Show(status.ModFolder)}");
            }

            Console.Out.WriteLine();
            Console.Out.WriteLine(
                "Nothing was downloaded. Fetch the archive yourself and install it over the old one, "
                + "or 'xxsm mod updates --accept <folder>' to stop being told.");
        }

        if (report.NotDue > 0)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine(
                $"{report.NotDue.ToString(CultureInfo.InvariantCulture)} not due to be asked about yet "
                + "(--force asks anyway).");
        }

        var failures = report.Statuses.Where(status => status.Error is { Length: > 0 }).ToList();

        if (failures.Count > 0)
        {
            Console.Out.WriteLine();
            CliOutput.WriteError($"{EnglishCount.Plural(failures.Count, "mod", "mods")} could not be asked about:");

            foreach (var failure in failures)
            {
                CliOutput.WriteError($"  {failure.Name}: {failure.Error}");
            }
        }
    }

    private static string? Short(string? value)
    {
        if (value is not { Length: > 0 })
        {
            return null;
        }

        var oneLine = value.ReplaceLineEndings(" ").Trim();

        return oneLine.Length <= 60 ? oneLine : oneLine[..59] + "…";
    }
}
