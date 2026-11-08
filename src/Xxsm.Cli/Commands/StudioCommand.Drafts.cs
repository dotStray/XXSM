using Xxsm.Packs.Loading;

namespace Xxsm.Cli.Commands;

internal static partial class StudioCommand
{

    // Drafts

    private static Command CreateList()
    {
        return new Command("list", "List Pack Studio drafts.")
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var drafts = await provider.GetRequiredService<IStudioDraftStore>().ListAsync(cancellationToken).ConfigureAwait(false);
            var rows = drafts
                .Select(d => new StudioDraftReport(d.GameId, d.DisplayName, d.PackVersion, d.Directory, d.VariantCount, d.LastSavedAt, d.Error))
                .ToList();

            return CliOutput.WriteReport(parse, rows, () =>
            {
                if (rows.Count == 0)
                {
                    Console.Out.WriteLine("No Pack Studio drafts yet.");
                    Console.Out.WriteLine("Start one with: xxsm studio new \"Game name\"");
                    return 0;
                }

                foreach (var row in rows)
                {
                    Console.Out.WriteLine(row.Error is null
                        ? $"{row.DisplayName}  ({row.GameId})  {row.PackVersion}  {EnglishCount.Plural(row.Variants, "variant", "variants")}"
                        : $"{row.GameId}  cannot be read: {row.Error}");
                }

                return 0;
            });
        });
    }

    private static Command CreateNew()
    {
        var name = CliOptions.Argument<string>("name", "The game's name. The only thing that is required.");
        var id = CliOptions.Option<string?>("--id", "The game id to use instead of one made from the name.");
        var shortName = CliOptions.Option<string?>("--short-name",
            "A short form of the name, such as an abbreviation.");
        var importer = CliOptions.Option<string?>("--importer", "The folder name XXMI uses for this game.");
        var mods = CliOptions.Option<string?>("--mods", "The game's Mods folder, which 'xxsm studio try' uses.");

        return new Command("new", "Start a draft for a game XXSM has never heard of. Only a name is required.")
        {
            name, id, shortName, importer, mods,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<IStudioDraftStore>();

            var installed = await provider.GetRequiredService<IPackInstaller>().ListInstalledAsync(cancellationToken).ConfigureAwait(false);
            var drafts = await store.ListAsync(cancellationToken).ConfigureAwait(false);

            var draft = PackDrafts.Create(
                new NewGame
                {
                    DisplayName = parse.GetValue(name)!,
                    GameId = parse.GetValue(id),
                    ShortName = parse.GetValue(shortName),
                    Importer = parse.GetValue(importer),
                    ModsDirectory = parse.GetValue(mods) is { Length: > 0 } folder ? Path.GetFullPath(folder) : null,
                },
                [.. installed.Select(p => p.GameId), .. drafts.Select(d => d.GameId)],
                Now(provider));

            var saved = await store.CreateAsync(draft, cancellationToken).ConfigureAwait(false);

            return WriteDraft(parse, draft, saved.Directory, "Started");
        });
    }

    private static Command CreateOpen()
    {
        var game = GameArgument();

        return new Command("open", "Open an installed pack as a draft, to edit it and export it again.") { game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var gameId = parse.GetValue(game)!;

            var directory = await provider.GetRequiredService<IPackInstaller>()
                .FindActivePackDirectoryAsync(gameId, cancellationToken)
                .ConfigureAwait(false);

            if (directory is null)
            {
                CliOutput.WriteError($"There is no pack installed for '{gameId}'. Install one first, or start a new game with: xxsm studio new");
                return 1;
            }

            var pack = await provider.GetRequiredService<IGamePackLoader>().LoadAsync(directory, cancellationToken).ConfigureAwait(false);
            var store = provider.GetRequiredService<IStudioDraftStore>();
            var draft = await store.CreateFromPackAsync(pack, cancellationToken).ConfigureAwait(false);

            return WriteDraft(parse, draft, store.GetDraftDirectory(draft.GameId), "Opened");
        });
    }

    private static Command CreateDelete()
    {
        var game = GameArgument();

        return new Command(
            "delete", "Move a draft to the trash, pictures and all. 'xxsm studio restore' puts it back.")
        {
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var gameId = parse.GetValue(game)!;

            var trashed = await provider.GetRequiredService<IStudioDraftStore>()
                .DeleteAsync(gameId, cancellationToken)
                .ConfigureAwait(false);

            var report = new StudioDeleteReport(
                gameId, trashed.OriginalPath, trashed.TrashedPath, CliOutput.Camel(trashed.Method.ToString()), trashed.InfoFilePath);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Deleted", gameId),
                    ("Was at", PathDisplay.Show(report.Directory)),
                    ("Now at", PathDisplay.Show(report.TrashedPath)),
                    ("Undo with", $"xxsm studio restore \"{report.TrashRecord}\""),
                ]);

                return 0;
            });
        });
    }

    private static Command CreateRestore()
    {
        var record = CliOptions.Argument<string>("record", "The .trashinfo record that 'xxsm studio delete' reported.");

        return new Command(
            "restore", "Put a deleted draft back. Never replaces a draft started since for the same game.")
        {
            record,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<IStudioDraftStore>();

            var trashed = await provider.GetRequiredService<ITrashService>()
                .ReadRecordAsync(parse.GetValue(record)!, cancellationToken)
                .ConfigureAwait(false);

            var gameId = await store.RestoreAsync(trashed, cancellationToken).ConfigureAwait(false);
            var draft = await store.ReadAsync(gameId, cancellationToken).ConfigureAwait(false);

            return WriteDraft(parse, draft, store.GetDraftDirectory(gameId), "Restored");
        });
    }

    private static int WriteDraft(ParseResult parse, PackDraft draft, string directory, string verb)
    {
        if (parse.GetValue(GlobalOptions.Json))
        {
            return CliJson.Write(new StudioDraftReport(
                draft.GameId, draft.Game.DisplayName, draft.Manifest.PackVersion, directory, draft.Variants.Count, null, null));
        }

        CliOutput.WriteRows(
        [
            (verb, draft.Game.DisplayName),
            ("Game id", draft.GameId),
            ("Variants", Count(draft.Variants.Count)),
            ("Folder", directory),
        ]);

        Console.Out.WriteLine();
        Console.Out.WriteLine(draft.Variants.Count == 0
            ? $"Next, bring characters in: xxsm studio import assets {draft.GameId} <assets repository folder or zip>"
            : $"Check it with: xxsm studio check {draft.GameId}");

        return 0;
    }
}
