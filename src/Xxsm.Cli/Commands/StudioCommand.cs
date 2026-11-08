using Xxsm.Core.Diagnostics;

namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm studio</c>: Pack Studio, headless, through the same services.</summary>
internal static partial class StudioCommand
{
    /// <summary>Builds the command.</summary>
    public static Command Create() =>
        new("studio", "Make a Game Pack: start a game, bring its characters in, check it, try it and export it.")
        {
            CreateList(),
            CreateNew(),
            CreateOpen(),
            CreateShow(),
            CreateDelete(),
            CreateRestore(),
            CreateCheck(),
            StudioImportCommands.Create(),
            StudioEditCommands.CreateCharacter(),
            StudioEditCommands.CreateAttribute(),
            StudioHashCommands.Create(),
            StudioEditCommands.CreateGame(),
            CreateTry(),
            CreateExport(),
            CreateInstall(),
            CreatePromote(),
            CreateCaughtUp(),
        };

    internal static Argument<string> GameArgument() => new("game") { Description = "The draft's game id." };

    internal static Task<PackDraft> LoadAsync(ServiceProvider provider, string gameId, CancellationToken cancellationToken) =>
        provider.GetRequiredService<IStudioDraftStore>().ReadAsync(gameId, cancellationToken);

    internal static Task<StudioSaveResult> SaveAsync(ServiceProvider provider, PackDraft draft, CancellationToken cancellationToken) =>
        provider.GetRequiredService<IStudioDraftStore>().WriteAsync(draft, cancellationToken);

    internal static DateTimeOffset Now(ServiceProvider provider) => provider.GetRequiredService<TimeProvider>().GetUtcNow();

    internal static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A draft's pictures by pack-relative path, for the validator's picture checks.</summary>
    internal static Func<string, long?> ImageSizes(ServiceProvider provider, string gameId)
    {
        var store = provider.GetRequiredService<IStudioDraftStore>();
        return relative => store.GetImageSize(gameId, relative);
    }

    private static Command CreateShow()
    {
        var game = GameArgument();
        return new Command("show", "Show what a draft holds and how many problems it has.") { game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var draft = await LoadAsync(provider, parse.GetValue(game)!, cancellationToken).ConfigureAwait(false);
            var directory = provider.GetRequiredService<IStudioDraftStore>().GetDraftDirectory(draft.GameId);
            var validation = PackValidator.Validate(draft, imageBytes: ImageSizes(provider, draft.GameId));

            var report = new StudioShowReport(
                draft.GameId,
                draft.Game.DisplayName,
                draft.Manifest.PackVersion,
                directory,
                draft.Variants.Count,
                draft.Variants.Count(v => v.BaseCharacterId is not null),
                draft.Hashes.Entries?.Count ?? 0,
                [.. (draft.Game.Attributes ?? new Dictionary<string, Xxsm.Packs.Model.AttributeDefinition>()).Keys],
                draft.Info.ModsDirectory,
                validation.ErrorCount,
                validation.WarningCount);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Game", report.DisplayName),
                    ("Game id", report.GameId),
                    ("Version", report.PackVersion),
                    ("Variants", $"{Count(report.Variants)} ({EnglishCount.Plural(report.Outfits, "outfit", "outfits")})"),
                    ("Hash entries", Count(report.HashEntries)),
                    ("Attributes", report.Attributes.Count == 0 ? "—" : string.Join(", ", report.Attributes)),
                    ("Mods folder", report.ModsDirectory is { } shown ? PathDisplay.Show(shown) : "—"),
                    ("Problems", $"{EnglishCount.Plural(report.Errors, "error", "errors")}, {EnglishCount.Plural(report.Warnings, "warning", "warnings")}"),
                    ("Folder", PathDisplay.Show(report.Directory)),
                ]);

                return 0;
            });
        });
    }

    private static Command CreateCheck()
    {
        var game = GameArgument();
        var errorsOnly = CliOptions.Option<bool>("--errors",
            "Only list the problems that stop the pack being exported.");
        var kinds = CliOptions.Option<string[]>("--kind",
            $"Only list problems of this kind, as the Problems panel's filter does: {string.Join(", ", PackProblemKinds.All)}. May be given more than once.", multiple: true);
        var character = CliOptions.Option<string>("--character",
            "Only list the problems about one character, as pressing its Problems cell in the table does.");

        var command = new Command(
            "check",
            "List a draft's problems, the way the Problems panel does. Exits with 1 when any would stop it being exported.")
        {
            game, errorsOnly, kinds, character,
        };

        command.SetAction(async (parse, cancellationToken) =>
        {
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var kind in parse.GetValue(kinds) ?? [])
            {
                wanted.Add(PackProblemKinds.Find(kind) ?? throw new Xxsm.Core.ModOperationException(
                    $"'{kind}' is not a kind of problem. The kinds are: {string.Join(", ", PackProblemKinds.All)}."));
            }

            await using var provider = CliHost.Build(parse);
            var draft = await LoadAsync(provider, parse.GetValue(game)!, cancellationToken).ConfigureAwait(false);
            var directory = provider.GetRequiredService<IStudioDraftStore>().GetDraftDirectory(draft.GameId);
            var result = PackValidator.Validate(draft, imageBytes: ImageSizes(provider, draft.GameId));

            var only = parse.GetValue(character);

            if (only is { Length: > 0 }
                && !draft.Variants.Any(v => string.Equals(v.InternalName, only, StringComparison.OrdinalIgnoreCase)))
            {
                throw new Xxsm.Core.ModOperationException($"'{only}' is not a character in this draft.");
            }

            var problems = result.Problems
                .Where(p => !parse.GetValue(errorsOnly) || p.Severity == DiagnosticSeverity.Error)
                .Where(p => wanted.Count == 0 || wanted.Contains(PackProblemKinds.Of(p.Code)))
                // By subject, as the table counts a character's problems.
                .Where(p => only is not { Length: > 0 } || string.Equals(p.Subject, only, StringComparison.OrdinalIgnoreCase))
                .Select(p => new StudioProblemReport(
                    CliOutput.Camel(p.Severity.ToString()), p.Code, PackProblemKinds.Of(p.Code), p.Message, p.File, p.Subject))
                .ToList();

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new StudioCheckReport(draft.GameId, result.ErrorCount, result.WarningCount, result.CanExport, problems), result.CanExport ? 0 : 1);
            }

            foreach (var problem in problems)
            {
                Console.Out.WriteLine($"[{problem.Severity}] {problem.Message}");
            }

            if (problems.Count > 0)
            {
                Console.Out.WriteLine();
            }

            if (result.Problems.Count > 0)
            {
                Console.Out.WriteLine("By kind: " + string.Join(", ", result.Problems
                    .GroupBy(p => PackProblemKinds.Of(p.Code))
                    .OrderBy(g => PackProblemKinds.All.ToList().IndexOf(g.Key))
                    .Select(g => $"{g.Key} {Count(g.Count())}")));
            }

            Console.Out.WriteLine(
                $"{EnglishCount.Plural(result.ErrorCount, "error", "errors")}, {EnglishCount.Plural(result.WarningCount, "warning", "warnings")}. " +
                (result.CanExport ? "It can be exported." : "Fix the errors before exporting."));

            return result.CanExport ? 0 : 1;
        });

        return command;
    }

    // Trying, exporting, promoting

    private static Command CreateTry()
    {
        var game = GameArgument();
        var mods = CliOptions.Option<string?>("--mods",
            "The folder of mods to try it against. Defaults to the Mods folder the draft was given.");
        var all = CliOptions.Option<bool>("--all", "List every mod, not only the ones that would move.");

        return new Command("try", "See where every mod in a folder would go with this draft installed. Moves nothing.")
        {
            game, mods, all,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var draft = await LoadAsync(provider, parse.GetValue(game)!, cancellationToken).ConfigureAwait(false);

            if ((parse.GetValue(mods) ?? draft.Info.ModsDirectory) is not { Length: > 0 } folder)
            {
                CliOutput.WriteError("Say which folder of mods to try it against, with --mods.");
                return 1;
            }

            var plan = await provider.GetRequiredService<IPackTrial>()
                .PlanAsync(draft, Path.GetFullPath(folder), cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            var rows = (parse.GetValue(all) ? plan.Rows : plan.Moves)
                .Select(r => new StudioTryRowReport(
                    r.Mod.Path, r.DestinationFolderName, CliOutput.Camel(r.Action.ToString()), r.Decision.VariantId, r.Reason))
                .ToList();

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new StudioTryReport(draft.GameId, plan.ModsDirectory, plan.Rows.Count, plan.Moves.Count, rows));
            }

            foreach (var row in rows)
            {
                Console.Out.WriteLine($"{Path.GetFileName(row.Mod)}  →  {PathDisplay.Show(row.Destination)}");
                Console.Out.WriteLine($"    {row.Reason}");
            }

            if (rows.Count > 0)
            {
                Console.Out.WriteLine();
            }

            Console.Out.WriteLine(
                $"{EnglishCount.Plural(plan.Rows.Count, "mod", "mods")} looked at; " +
                $"{EnglishCount.Plural(plan.Moves.Count, "would move", "would move")}. Nothing was moved.");

            return 0;
        });
    }
}
