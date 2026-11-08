namespace Xxsm.Cli.Commands;

internal static partial class ModOperationCommands
{

    /// <summary>Creates the mod trash commands; <c>xxsm mod delete-empty</c> is the Notices page's Delete for an empty character folder.</summary>
    private static Command CreateDelete(
        string name,
        string description,
        string folderDescription,
        Func<IModFileOperations, string, string, CancellationToken, Task<ModOperationResult>> delete)
    {
        var folder = CliOptions.Argument<string>("folder", folderDescription);
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();

        return new Command(name, description)
        {
            folder,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var result = await delete(
                    provider.GetRequiredService<IModFileOperations>(),
                    parse.GetValue(folder)!, modsDirectory, cancellationToken)
                .ConfigureAwait(false);

            Report(parse, result);
            return 0;
        });
    }

    /// <summary><c>xxsm mod move-trash-out</c>: moves an old trash folder out of Mods to beside it.</summary>
    private static Command CreateMoveTrashOut()
    {
        var folder = CliOptions.Argument<string>("folder",
            "The .xxsm-trash folder inside the Mods folder, as 'xxsm mod list' reported it.");
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();

        return new Command(
            "move-trash-out",
            "Move a trash folder that is inside the Mods folder to beside it, where the game does not load " +
            "the mods in it. Nothing is emptied.")
        {
            folder,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var result = await provider
                .GetRequiredService<IModFileOperations>()
                .MoveTrashOutAsync(parse.GetValue(folder)!, modsDirectory, cancellationToken)
                .ConfigureAwait(false);

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(result);
            }
            else
            {
                Console.Out.WriteLine(
                    $"{EnglishCount.Plural(result.Moved, "item", "items")} moved to {result.Destination}.");

                foreach (var problem in result.Problems)
                {
                    Console.Out.WriteLine($"  not moved: {problem}");
                }
            }

            return result.Problems.Count == 0 ? 0 : 1;
        });
    }

    /// <summary><c>xxsm mod tidy-leftovers</c>: spares to the trash, a mod under a working name put back.</summary>
    private static Command CreateTidyLeftovers()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();

        return new Command(
            "tidy-leftovers",
            "Tidy what an interrupted update or move left in the Mods folder: spare copies go to the trash, a mod " +
            "left under a working name gets its own name back. Anything XXSM cannot place is left alone and listed.")
        {
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var inventory = await provider
                .GetRequiredService<IModRepository>()
                .ScanAsync(modsDirectory, cancellationToken)
                .ConfigureAwait(false);

            List<string> Found(string code) =>
                [.. inventory.Diagnostics.Where(d => d.Code == code && d.Paths.Count > 0).Select(d => d.Paths[0])];

            var leftovers = provider.GetRequiredService<IModsFolderLeftovers>();
            var trashed = await leftovers
                .TrashSpareCopiesAsync(Found(ModDiagnosticCodes.LeftoverSpareCopy), modsDirectory, cancellationToken)
                .ConfigureAwait(false);
            var putBack = await leftovers
                .PutBackAsync(Found(ModDiagnosticCodes.LeftoverOnlyCopy), modsDirectory, cancellationToken)
                .ConfigureAwait(false);

            // One XXSM cannot place is reported, not touched.
            var unplaced = inventory.Diagnostics
                .Where(d => d.Code == ModDiagnosticCodes.LeftoverUnrecognised && d.Paths.Count > 0)
                .Select(d => new LeftoverProblem(d.Paths[0], d.Message));
            var result = new LeftoverTidyResult(
                trashed.Trashed, putBack.PutBack, [.. trashed.Problems, .. putBack.Problems, .. unplaced]);

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(result);
            }
            else if (result.Trashed.Count + result.PutBack.Count + result.Problems.Count == 0)
            {
                Console.Out.WriteLine($"Nothing was left behind in {PathDisplay.Show(modsDirectory)}.");
            }
            else
            {
                foreach (var item in result.Trashed)
                {
                    Console.Out.WriteLine($"Moved to the trash: {PathDisplay.Show(item.OriginalPath)}");
                    Console.Out.WriteLine($"  undo with: xxsm mod restore '{PathDisplay.Show(item.InfoFilePath)}'");
                }

                foreach (var item in result.PutBack)
                {
                    Console.Out.WriteLine($"Put back: {item.From} -> {item.To}");
                }

                foreach (var problem in result.Problems)
                {
                    Console.Out.WriteLine($"Left alone: {problem.Reason}");
                }
            }

            return result.Problems.Count == 0 ? 0 : 1;
        });
    }

    private static Command CreateRestore()
    {
        var record = CliOptions.Argument<string>("record", "The .trashinfo record that 'xxsm mod delete' reported.");

        return new Command(
            "restore", "Put a deleted mod back where it was. Never overwrites anything in the way.")
        {
            record,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var trashed = await provider
                .GetRequiredService<ITrashService>()
                .ReadRecordAsync(parse.GetValue(record)!, cancellationToken)
                .ConfigureAwait(false);

            var result = await provider
                .GetRequiredService<IModFileOperations>()
                .RestoreAsync(trashed, cancellationToken)
                .ConfigureAwait(false);

            Report(parse, result);
            return 0;
        });
    }
}
