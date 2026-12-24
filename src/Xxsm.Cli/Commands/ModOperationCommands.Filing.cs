using Xxsm.Packs.Sorting;

namespace Xxsm.Cli.Commands;

internal static partial class ModOperationCommands
{

    private static string CharacterDestination(string modsDirectory, string target)
    {
        if (ModsFolderLayout.DescribeUnusableFolderName(target) is { } problem)
        {
            throw new ModOperationException(problem);
        }

        var destination = PathComparer.Resolve(Path.Combine(modsDirectory, target));
        if (new DirectoryInfo(destination).LinkTarget is not null)
        {
            throw new ModOperationException($"The character folder '{destination}' is a symbolic link.", destination);
        }

        return destination;
    }

    private static Command CreateMove()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder to move.");
        var variant = CliOptions.Argument<string>("variant", "The character folder to move it into, by name.");

        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        return new Command(
            "move",
            "Move a mod under a different character, and remember you filed it there so auto-sort leaves it alone.")
        {
            folder,
            variant,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var target = parse.GetValue(variant)!;
            var destination = CharacterDestination(modsDirectory, target);

            var variantId = await ResolveVariantIdAsync(provider, parse.GetValue(game), target, cancellationToken)
                .ConfigureAwait(false);

            var filed = await provider
                .GetRequiredService<IModFiling>()
                .MoveAsync(parse.GetValue(folder)!, destination, variantId, cancellationToken)
                .ConfigureAwait(false);

            Report(
                parse,
                filed.Move,
                filed.RememberError is null ? variantId : null,
                filed.RememberError,
                movedByHand: true,
                previousFiling: filed.PreviousFiling);

            return filed.RememberError is null ? 0 : 1;
        });
    }

    private static Command CreateMoveBack()
    {
        var folder = CliOptions.Argument<string>("folder", "Where the mod is now.");
        var original = CliOptions.Argument<string>("original", "Where it was before, as `xxsm mod move` printed it.");

        var filedUnder = CliOptions.Option<string?>("--filed-under",
            "The character it was filed under before the move. Without it, the filing is forgotten.");

        return new Command(
            "move-back",
            "Undo a `mod move`: put the mod back where it was and restore what it was filed under. " +
            "Never renames on the way back.")
        {
            folder,
            original,
            filedUnder,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var result = await provider
                .GetRequiredService<IModFiling>()
                .UndoMoveAsync(
                    parse.GetValue(folder)!,
                    Path.GetFullPath(parse.GetValue(original)!),
                    parse.GetValue(filedUnder),
                    cancellationToken)
                .ConfigureAwait(false);

            Report(parse, result, parse.GetValue(filedUnder));
            return 0;
        });
    }

    private static Command CreateForgetFiling()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder.");

        return new Command(
            "forget-filing",
            "Forget that you filed a mod by hand, so the next auto-sort decides where it belongs — the character folder it " +
            "is in no longer counts as filing it either. Moves nothing.")
        {
            folder,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var path = parse.GetValue(folder)!;

            var forgot = await provider
                .GetRequiredService<IModFiling>()
                .LetAutoSortDecideAsync(path, cancellationToken)
                .ConfigureAwait(false);

            var report = new ModFilingForgetReport(path, forgot);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Mod", PathDisplay.Show(report.Folder)),
                    ("Forgot", forgot
                        ? "yes — the next auto-sort decides where it belongs"
                        : "nobody had filed it by hand; the next auto-sort still decides, its folder included"),
                ]);

                return 0;
            });
        });
    }

    /// <summary>The internal name to remember a filing under, for the character folder the user named.</summary>
    /// <remarks>Without a game or a pack, the folder name as given.</remarks>
    private static async Task<string> ResolveVariantIdAsync(
        ServiceProvider provider, string? gameId, string folderName, CancellationToken cancellationToken)
    {
        if (gameId is not { Length: > 0 })
        {
            return folderName;
        }

        GameData data;

        try
        {
            data = await SortCommand.LoadGameDataAsync(provider, gameId, null, cancellationToken).ConfigureAwait(false);
        }
        catch (PackLoadException)
        {
            return folderName;
        }

        return (UnsortedMods.CharacterFor(folderName, data) ?? data.Find(folderName))?.InternalName ?? folderName;
    }

    private static Command CreateInstall()
    {
        var source = CliOptions.Argument<string>("folder", "The folder to install. Left untouched.");
        var variant = CliOptions.Argument<string>("variant", "The character folder to install it under, by name.");

        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var name = CliOptions.Option<string?>("--name",
            "The name to give the installed mod. Defaults to the source folder's own name.");

        return new Command(
            "install",
            "Copy a folder into the Mods folder as a new mod, filed under the character you name and remembered there.")
        {
            source,
            variant,
            mods,
            game,
            name,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var target = parse.GetValue(variant)!;
            var variantId = await ResolveVariantIdAsync(provider, parse.GetValue(game), target, cancellationToken)
                .ConfigureAwait(false);

            var result = await provider
                .GetRequiredService<IModFileOperations>()
                .InstallAsync(
                    parse.GetValue(source)!,
                    CharacterDestination(modsDirectory, target),
                    parse.GetValue(name),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            // Naming the character is choosing it; a choice that could not be saved is said, not thrown.
            string? filingError = null;

            try
            {
                await provider.GetRequiredService<IModFiling>()
                    .RememberAsync(result.ToPath, variantId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ModOperationException ex)
            {
                filingError = ex.Message;
            }

            Report(parse, result, filingError is null ? variantId : null, filingError);
            return filingError is null ? 0 : 1;
        });
    }
}
