namespace Xxsm.Packs.Sorting;

public sealed partial class SortRunner
{

    /// <summary>One mod and where the sorter thinks it belongs.</summary>
    private readonly record struct DecidedMod(InstalledMod Mod, SortDecision Decision);

    private async Task<DecidedMod> DecideAsync(
        InstalledMod mod,
        SortIndex index,
        List<Diagnostic> diagnostics,
        CancellationToken cancellationToken)
    {
        var signals = await _signals.ExtractAsync(mod.Path, null, cancellationToken).ConfigureAwait(false);
        diagnostics.AddRange(signals.Diagnostics);

        return new DecidedMod(
            mod,
            sorter.Sort(index, signals, new SortRequest(mod.VariantOverride, mod.Name)));
    }

    /// <summary>The character folder a top-level folder should move into whole, or null if it should not.</summary>
    /// <remarks>A folder that is not a character and whose mods agree moves whole; one nobody identifies goes to
    /// <c>Others</c>.</remarks>
    private static string? WrapperDestination(
        VariantFolder folder,
        IReadOnlyList<DecidedMod> decided,
        GameData gameData)
    {
        if (gameData.Find(folder.Name) is not null ||
            UnsortedMods.CharacterFor(folder.Name, gameData) is not null ||
            PathComparer.AreNamesEqual(folder.Name, ModsFolderLayout.UnsortedFolderName))
        {
            return null;
        }

        if (decided.Count == 0)
        {
            return null;
        }

        // A person's own filing is never overridden, nor dragged along by a folder move.
        if (decided.Any(entry => entry.Decision.DecidedBy == SortDecidedBy.Manual))
        {
            return null;
        }

        string? destination = null;

        foreach (var (_, decision) in decided)
        {
            if (!decision.IsResolved || decision.VariantId is not { Length: > 0 } variantId)
            {
                continue;
            }

            var candidate = ResolveFolderName(variantId, gameData);

            if (destination is null)
            {
                destination = candidate;
            }
            else if (!PathComparer.AreNamesEqual(destination, candidate))
            {
                // Two characters in one folder: splitting it is the lesser evil.
                return null;
            }
        }

        if (destination is not null && IsTheSameCharacterUnderAnotherName(folder.Name, destination, gameData))
        {
            return null;
        }

        return destination ?? ModsFolderLayout.UnsortedFolderName;
    }

    /// <summary>Whether a folder is the destination character's folder under another spelling.</summary>
    private static bool IsTheSameCharacterUnderAnotherName(
        string folderName, string destination, GameData gameData)
    {
        if (SortName.Normalize(folderName) is not { Length: > 0 } normalised)
        {
            return false;
        }

        var variant = gameData.Variants.FirstOrDefault(
            candidate => PathComparer.AreNamesEqual(
                ResolveFolderName(candidate.InternalName, gameData), destination));

        if (variant is null)
        {
            return false;
        }

        foreach (var name in VariantNames.All(variant))
        {
            if (string.Equals(SortName.Normalize(name), normalised, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static SortRunRow BuildWrapperRow(
        InstalledMod wrapper,
        IReadOnlyList<DecidedMod> decided,
        string destination)
    {
        var identified = decided.Count(entry => entry.Decision.IsResolved);

        var best = decided
            .OrderByDescending(entry => entry.Decision.IsResolved)
            .ThenByDescending(entry => entry.Decision.Confidence)
            .First()
            .Decision;

        var reason = identified switch
        {
            0 => $"Nothing in this folder could be identified, and it is not a character. " +
                 $"The whole folder goes to {destination}, contents intact.",

            _ when identified == decided.Count =>
                $"Everything in this folder is {destination}. The folder moves whole, so its " +
                "readme and preview images stay with the mods they describe.",

            _ => $"{identified} of the {decided.Count} mods in this folder are {destination}, and " +
                 "nothing in it points anywhere else. The folder moves whole, so its readme and " +
                 "preview images stay with the mods they describe.",
        };

        return new SortRunRow
        {
            Mod = wrapper with { VariantFolderName = null },
            Decision = best,
            DestinationFolderName = destination,
            Action = SortRowAction.Move,
            Reason = reason,
        };
    }

    private static SortRunRow BuildRow(InstalledMod mod, SortDecision decision, GameData gameData)
    {
        var destination = decision.VariantId is { Length: > 0 } variantId
            ? ResolveFolderName(variantId, gameData)
            : ModsFolderLayout.UnsortedFolderName;

        var alreadyThere = mod.VariantFolderName is { Length: > 0 } current &&
                           PathComparer.AreNamesEqual(current, destination);

        var (action, reason) = decision switch
        {
            { DecidedBy: SortDecidedBy.Manual } when alreadyThere =>
                (SortRowAction.ManuallyFiled, "You filed this mod here."),

            { DecidedBy: SortDecidedBy.Manual } =>
                (SortRowAction.Move, $"You filed this mod under {destination}."),

            _ when alreadyThere =>
                (SortRowAction.AlreadyFiled, "Already filed correctly."),

            // A person who asked auto-sort to decide no longer files it by the folder it is in.
            { IsResolved: false } when mod.VariantFolderName is { Length: > 0 } && mod.Config?.AutoSortDecides != true =>
                (SortRowAction.UnidentifiedButFiled,
                    $"Could not be identified: {decision.Explanation} It is already under '{mod.VariantFolderName}', " +
                    "so it stays where it is."),

            _ => (SortRowAction.Move, decision.Explanation),
        };

        return new SortRunRow
        {
            Mod = mod,
            Decision = decision,
            DestinationFolderName = action == SortRowAction.UnidentifiedButFiled
                ? mod.VariantFolderName!
                : destination,
            Action = action,
            Reason = reason,
        };
    }

    /// <summary>Maps a variant to its folder: its <see cref="MergedVariant.ModFilesName"/>.</summary>
    private static string ResolveFolderName(string variantId, GameData gameData) =>
        gameData.Find(variantId)?.ModFilesName ?? variantId;
}
