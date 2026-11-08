using Xxsm.Packs.Overlays;

namespace Xxsm.Cli.Commands;

internal static partial class StudioCommand
{

    private static Command CreateInstall()
    {
        var game = GameArgument();
        var version = CliOptions.Option<string?>("--version",
            "The version to install as: 26.9.27 or 2026.09.27. Defaults to a new one: today's date, or the next after the last export.");

        return new Command(
            "install",
            "Install the draft into this copy of XXSM, without writing a pack file to keep. Refused while it has errors.")
        {
            game, version,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var draft = await LoadAsync(provider, parse.GetValue(game)!, cancellationToken).ConfigureAwait(false);
            var packVersion = parse.GetValue(version) is { Length: > 0 } chosen ? PackVersionText.ToStored(chosen) : PackDrafts.ProposeVersion(draft, Now(provider));

            var result = await provider.GetRequiredService<IPackPublisher>()
                .InstallHereAsync(draft, packVersion, cancellationToken)
                .ConfigureAwait(false);

            await SaveAsync(provider, PackDrafts.AfterExport(draft, result.PackVersion), cancellationToken)
                .ConfigureAwait(false);

            var report = new StudioInstallReport(
                draft.GameId,
                result.PackVersion,
                result.Install.Directory,
                result.SizeBytes,
                result.Validation.WarningCount,
                result.Install.SkippedUpdates.Count);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Installed", $"{report.GameId} {report.PackVersion}"),
                    ("Where", report.Directory is { } shown ? PathDisplay.Show(shown) : "(unknown)"),
                    ("Size", CliOutput.Bytes(report.SizeBytes)),
                    ("Warnings", Count(report.Warnings)),
                ]);

                PackRegistryCommands.WriteAfterInstall(result.Install);
                return 0;
            });
        });
    }

    private static Command CreateExport()
    {
        var game = GameArgument();
        var output = CliOptions.Option<string>("--out", "The folder to write the pack zip to.", required: true);
        var version = CliOptions.Option<string?>("--version",
            "The version to export as: 26.9.27 or 2026.09.27. Defaults to a new one: today's date, or the next after the last export.");
        var overwrite = CliOptions.Option<bool>("--overwrite", "Replace a pack zip of the same name already there.");
        var registry = CliOptions.Option<string?>("--registry",
            "Also add the pack to this registry folder and its index.json.");
        var changelog = CliOptions.Option<string?>("--changelog", "What changed in this version, for the registry.");
        var contribution = CliOptions.Option<string?>("--contribution",
            "Also write, in this folder, a folder for offering the pack to XXSM's default registry.");

        return new Command("export", "Write the draft out as a pack zip anyone can install. Refused while it has errors.")
        {
            game, output, version, overwrite, registry, changelog, contribution,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var draft = await LoadAsync(provider, parse.GetValue(game)!, cancellationToken).ConfigureAwait(false);
            var packVersion = parse.GetValue(version) is { Length: > 0 } chosen ? PackVersionText.ToStored(chosen) : PackDrafts.ProposeVersion(draft, Now(provider));

            var result = await provider.GetRequiredService<IPackExporter>()
                .ExportAsync(draft, Path.GetFullPath(parse.GetValue(output)!), packVersion, parse.GetValue(overwrite), cancellationToken)
                .ConfigureAwait(false);

            draft = PackDrafts.AfterExport(draft, result.PackVersion);
            await SaveAsync(provider, draft, cancellationToken).ConfigureAwait(false);

            var publisher = provider.GetRequiredService<IPackPublisher>();
            string? indexPath = null;
            string? contributionDirectory = null;

            if (parse.GetValue(registry) is { Length: > 0 } registryFolder)
            {
                indexPath = (await publisher.AddToRegistryAsync(draft, result, Path.GetFullPath(registryFolder), parse.GetValue(changelog), cancellationToken)
                    .ConfigureAwait(false)).IndexPath;
            }

            if (parse.GetValue(contribution) is { Length: > 0 } contributionFolder)
            {
                contributionDirectory = (await publisher.WriteContributionAsync(draft, result, Path.GetFullPath(contributionFolder), cancellationToken)
                    .ConfigureAwait(false)).Directory;
            }

            var report = new StudioExportReport(
                result.GameId,
                result.PackVersion,
                result.PackFile,
                result.Sha256,
                result.SizeBytes,
                result.VariantCount,
                result.HashEntryCount,
                result.ImageCount,
                result.Validation.WarningCount,
                indexPath,
                contributionDirectory);

            return CliOutput.WriteReport(parse, report, () =>
            {
                var rows = new List<(string, string)>
                {
                    ("Exported", $"{report.GameId} {report.PackVersion}"),
                    ("Pack", PathDisplay.Show(report.PackFile)),
                    ("Size", CliOutput.Bytes(report.SizeBytes)),
                    ("SHA-256", report.Sha256),
                    ("Variants", Count(report.Variants)),
                    ("Hash entries", Count(report.HashEntries)),
                    ("Pictures", Count(report.Pictures)),
                    ("Warnings", Count(report.Warnings)),
                };

                if (indexPath is not null)
                {
                    rows.Add(("Registry index", PathDisplay.Show(indexPath)));
                }

                if (contributionDirectory is not null)
                {
                    rows.Add(("Contribution", PathDisplay.Show(contributionDirectory)));
                }

                CliOutput.WriteRows(rows);
                Console.Out.WriteLine();
                Console.Out.WriteLine($"Anyone can install it with: xxsm pack import \"{PathDisplay.Show(report.PackFile)}\"");

                return 0;
            });
        });
    }

    private static Command CreatePromote()
    {
        var game = GameArgument();
        var dryRun = CliOptions.Option<bool>("--dry-run", "Show what would change without changing the draft.");

        return new Command(
            "promote",
            "Bring the corrections you made in the Character Manager for this game into the draft. Your corrections stay as they are.")
        {
            game, dryRun,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var draft = await LoadAsync(provider, parse.GetValue(game)!, cancellationToken).ConfigureAwait(false);
            var promotion = provider.GetRequiredService<IOverlayPromotion>();
            var plan = await promotion.PlanAsync(draft, cancellationToken).ConfigureAwait(false);

            var rows = plan.Rows
                .Select(r => new StudioImportRowReport(
                    r.InternalName, r.DisplayName, r.InternalName, CliOutput.Camel(r.Action.ToString()), true,
                    null, null, string.Join(", ", r.Fields), r.Hashes?.Count, r.Notes))
                .ToList();

            var outcome = parse.GetValue(dryRun)
                ? null
                : await promotion.ApplyAsync(draft, plan, null, Now(provider), cancellationToken).ConfigureAwait(false);

            if (outcome is { Changed: true })
            {
                await SaveAsync(provider, outcome.Draft, cancellationToken).ConfigureAwait(false);
            }

            var report = new StudioImportReport(
                draft.GameId,
                plan.OverlayPath,
                outcome is not null,
                outcome?.Created ?? [],
                outcome?.Updated ?? [],
                outcome?.Skipped ?? [],
                rows,
                [.. plan.Diagnostics.Select(d => d.Message)]);

            return CliOutput.WriteReport(parse, report, () =>
            {
                foreach (var row in plan.Rows)
                {
                    Console.Out.WriteLine($"{(row.Action == PromotionAction.Add ? "Add" : "Update")}  {row.DisplayName} ({row.InternalName}): {string.Join(", ", row.Fields)}");

                    foreach (var note in row.Notes)
                    {
                        Console.Out.WriteLine($"    {note}");
                    }
                }

                if (plan.IgnoredHashes.Count > 0)
                {
                    Console.Out.WriteLine($"Ignore {EnglishCount.Plural(plan.IgnoredHashes.Count, "hash", "hashes")}: {string.Join(", ", plan.IgnoredHashes)}");
                }

                foreach (var diagnostic in plan.Diagnostics)
                {
                    Console.Out.WriteLine(diagnostic.Message);
                }

                StudioImportCommands.WriteOutcome(outcome);
                return 0;
            });
        });
    }

    private static Command CreateCaughtUp()
    {
        var game = GameArgument();
        var clear = CliOptions.Option<bool>("--clear", "Remove the corrections the installed pack now makes itself.");

        return new Command(
            "caught-up",
            "List the corrections the installed pack for a game now makes itself, and clear them if asked.")
        {
            game, clear,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var gameId = parse.GetValue(game)!;

            var directory = await provider.GetRequiredService<IPackInstaller>()
                .FindActivePackDirectoryAsync(gameId, cancellationToken)
                .ConfigureAwait(false);

            if (directory is null)
            {
                CliOutput.WriteError($"There is no pack installed for '{gameId}'.");
                return 1;
            }

            var redundancy = provider.GetRequiredService<IOverlayRedundancy>();
            var found = await redundancy.FindAsync(gameId, directory, cancellationToken).ConfigureAwait(false);
            var names = found.Redundant.Select(r => r.InternalName).ToList();

            var cleared = parse.GetValue(clear) && names.Count > 0
                ? await redundancy.ClearAsync(gameId, directory, names, cancellationToken).ConfigureAwait(false)
                : null;

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new StudioCaughtUpReport(
                    gameId, found.PackVersion, names, cleared?.Cleared ?? [], cleared?.Kept ?? []));
            }

            if (names.Count == 0)
            {
                Console.Out.WriteLine($"None of your corrections for {gameId} are in pack {found.PackVersion} yet.");
                return 0;
            }

            foreach (var correction in found.Redundant)
            {
                Console.Out.WriteLine($"{correction.DisplayName} ({correction.InternalName}): {string.Join(", ", correction.Fields)}");
            }

            Console.Out.WriteLine();

            Console.Out.WriteLine(cleared is null
                ? $"Pack {found.PackVersion} already makes {EnglishCount.Plural(names.Count, "correction", "corrections")}. Clear them with --clear."
                : $"Cleared {EnglishCount.Plural(cleared.Cleared.Count, "correction", "corrections")}. The previous file is at {cleared.BackupPath}.");

            return 0;
        });
    }
}
