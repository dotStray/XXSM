namespace Xxsm.Core.Ini;

/// <summary>Which kind of line XXSM changed in a mod's INI.</summary>
public enum IniChangeKind
{
    /// <summary>A key binding's <c>key</c>, <c>back</c> or <c>$variable</c> line.</summary>
    Key,

    /// <summary>A saved setting's default, on its <c>global persist</c> line.</summary>
    Default,
}

/// <summary>One line of a mod's INI that differs from the author's, beside the author's value.</summary>
/// <param name="Kind">A key binding's line or a saved setting's default.</param>
/// <param name="Section">The section without brackets: <c>KeyHat</c>, or <c>Constants</c> for a default.</param>
/// <param name="Name">The line's name: <c>key</c>, <c>back</c> or a <c>$variable</c>.</param>
/// <param name="Original">The author's value; for a default, <c>0</c> when the author gave none.</param>
/// <param name="Current">The value now; for a default, <c>0</c> when the line gives none.</param>
public sealed record IniChange(IniChangeKind Kind, string Section, string Name, string Original, string Current);

/// <summary>One of a mod's INIs that differs from the copy XXSM kept before its first edit.</summary>
/// <param name="File">The INI, relative to the mod folder, with <c>/</c> separators.</param>
/// <param name="Changes">The key and default lines that differ, in file order.</param>
/// <param name="HasOtherChanges">Whether anything else differs too: lines added, removed or edited by hand.</param>
public sealed record ChangedIni(string File, IReadOnlyList<IniChange> Changes, bool HasOtherChanges);

/// <summary>What differs from the kept originals in one mod, and what could not be read.</summary>
/// <param name="ModFolder">The mod folder.</param>
/// <param name="Files">Each INI that differs from its kept original, in name order.</param>
/// <param name="Problems">What could not be read, each as a sentence.</param>
public sealed record ModIniChanges(string ModFolder, IReadOnlyList<ChangedIni> Files, IReadOnlyList<string> Problems)
{
    /// <summary>Whether any INI differs from its kept original.</summary>
    public bool HasChanges => Files.Count > 0;

    /// <summary>Whether a key binding differs from the author's.</summary>
    public bool HasKeyChanges => Files.Any(file => file.Changes.Any(change => change.Kind == IniChangeKind.Key));

    /// <summary>Whether a saved setting's default differs from the author's.</summary>
    public bool HasDefaultChanges => Files.Any(file => file.Changes.Any(change => change.Kind == IniChangeKind.Default));

    /// <summary>How many key and default lines differ, in every INI.</summary>
    public int LineCount => Files.Sum(file => file.Changes.Count);
}

/// <summary>A mod in the Mods folder with an INI that differs from its kept original.</summary>
/// <param name="Mod">The mod as the scan found it.</param>
/// <param name="Changes">What differs.</param>
public sealed record ChangedMod(InstalledMod Mod, ModIniChanges Changes);

/// <summary>How much of an INI a revert puts back.</summary>
public enum IniRevertScope
{
    /// <summary>Only the saved settings' defaults.</summary>
    Defaults,

    /// <summary>Only the key bindings.</summary>
    Keys,

    /// <summary>The whole file, exactly as the author shipped it.</summary>
    Everything,
}

/// <summary>One INI a rewrite changed, with its contents before and after, for an undo.</summary>
/// <param name="Path">The INI's full path.</param>
/// <param name="File">The INI, relative to the mod folder, with <c>/</c> separators.</param>
/// <param name="Before">What it held before.</param>
/// <param name="After">What was written.</param>
/// <param name="Lines">How many key or default lines changed; a whole-file revert counts those it put back.</param>
public sealed record IniRewriteFile(string Path, string File, byte[] Before, byte[] After, int Lines);

/// <summary>What a revert, or a change of defaults, wrote to one mod's INIs.</summary>
/// <param name="ModFolder">The mod folder.</param>
/// <param name="Files">Each INI written, in name order; empty when there was nothing to change.</param>
/// <param name="Trashed">A copy of each INI as it was before a revert, in the trash; empty for a change of defaults.</param>
public sealed record IniRewrite(string ModFolder, IReadOnlyList<IniRewriteFile> Files, IReadOnlyList<TrashResult> Trashed)
{
    /// <summary>The mod's identity at the time of the write, if it had one.</summary>
    internal string? FolderId { get; init; }

    /// <summary>Identifies the kept originals when the mod has no ID of its own.</summary>
    internal Guid? OriginalsId { get; init; }

    /// <summary>Whether nothing was written.</summary>
    public bool IsEmpty => Files.Count == 0;

    /// <summary>How many key and default lines changed, in every INI.</summary>
    public int LineCount => Files.Sum(file => file.Lines);
}

/// <summary>One of the user's changes, and what became of it in a new version of the mod.</summary>
/// <param name="File">The INI, relative to the mod folder.</param>
/// <param name="Change">The change: the old version's author value and the user's.</param>
/// <param name="NewAuthorValue">The new version's own value for the line; null when the line is not there.</param>
public sealed record IniCarried(string File, IniChange Change, string? NewAuthorValue);

/// <summary>What became of the user's key and default changes when a mod was replaced by a new version.</summary>
/// <param name="Applied">Carried to the new version, whose author had kept the old value.</param>
/// <param name="Clashed">Carried to the new version, over a value its author changed.</param>
/// <param name="Replaced">Of those carried, each line whose value in the new version differs from the user's: what the
/// new version's INI gives up for theirs.</param>
/// <param name="Missing">Not carried: the new version has no such INI, section or setting.</param>
/// <param name="OtherChangesLeft">INIs with other changes, made by hand, which were not carried.</param>
/// <param name="Problems">What could not be read or written, each as a sentence.</param>
public sealed record IniCarryReport(
    IReadOnlyList<IniCarried> Applied,
    IReadOnlyList<IniCarried> Clashed,
    IReadOnlyList<IniCarried> Replaced,
    IReadOnlyList<IniCarried> Missing,
    IReadOnlyList<string> OtherChangesLeft,
    IReadOnlyList<string> Problems)
{
    /// <summary>A report of nothing: the old version had no changes.</summary>
    public static IniCarryReport None { get; } = new([], [], [], [], [], []);

    /// <summary>Whether there was nothing to carry and nothing went wrong.</summary>
    public bool IsEmpty => Applied.Count == 0 && Clashed.Count == 0 && Missing.Count == 0 && OtherChangesLeft.Count == 0 && Problems.Count == 0;
}
