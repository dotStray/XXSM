namespace Xxsm.Core.Mods;

/// <summary>What a leftover in a Mods folder is now.</summary>
public enum LeftoverKind
{
    /// <summary>Nothing only here: an update's copy beside its mod, or an empty working folder.</summary>
    Spare,

    /// <summary>A mod's only copy, under a working name after an interrupted update or move. Can be put back.</summary>
    OnlyCopy,

    /// <summary>A move's working folder holding something XXSM did not put there. Left to be looked at.</summary>
    Unrecognised,
}

/// <summary>A folder an interrupted update or move left in a Mods folder, and what it is now.</summary>
/// <param name="Path">The leftover folder, normalised.</param>
/// <param name="Kind">What it is now.</param>
/// <param name="Destination">For <see cref="LeftoverKind.OnlyCopy"/>, where putting it back moves the mod; otherwise
/// null.</param>
/// <param name="Description">One sentence for a person, naming the folder and the mod.</param>
public sealed record ModsFolderLeftover(string Path, LeftoverKind Kind, string? Destination, string Description);

/// <summary>A leftover moved back to the mod's own name.</summary>
/// <param name="From">The mod folder under its working name.</param>
/// <param name="To">Where it is now.</param>
public sealed record LeftoverPutBack(string From, string To);

/// <summary>A leftover that was left where it was, and why.</summary>
/// <param name="Path">The folder asked about.</param>
/// <param name="Reason">Why, in words to show as they are, including the system's own where there are any.</param>
public sealed record LeftoverProblem(string Path, string Reason);

/// <summary>What tidying some leftovers did.</summary>
/// <param name="Trashed">What went to the trash, each with the record that puts it back.</param>
/// <param name="PutBack">What was given its mod's name again.</param>
/// <param name="Problems">What was left alone, and why.</param>
public sealed record LeftoverTidyResult(
    IReadOnlyList<TrashResult> Trashed, IReadOnlyList<LeftoverPutBack> PutBack, IReadOnlyList<LeftoverProblem> Problems);

