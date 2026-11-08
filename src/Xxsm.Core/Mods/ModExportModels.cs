namespace Xxsm.Core.Mods;

/// <summary>Whether the copies are switched on or off.</summary>
public enum ModExportSwitching
{
    /// <summary>Each copy is on or off as its mod is now.</summary>
    AsTheyAre,

    /// <summary>Every copy is switched on: its <c>DISABLED_</c> prefix is left off.</summary>
    AllOn,

    /// <summary>Every copy is switched off: its folder name starts <c>DISABLED_</c>.</summary>
    AllOff,
}

/// <summary>What an export copies.</summary>
/// <param name="EnabledOnly">Copy only the mods that are switched on.</param>
/// <param name="SkipMetadata">Leave out each mod's <c>.xxsm/</c> folder: its details, picture and sort record.</param>
/// <param name="OneFolder">Put every mod straight into the export folder, without its character folder.</param>
/// <param name="Switching">Whether the copies are switched on or off. Only the copies' names change.</param>
/// <param name="UseOriginals">Copy each INI XXSM changed as its author shipped it, from the copy kept before the first change.</param>
public sealed record ModExportOptions(
    bool EnabledOnly = false,
    bool SkipMetadata = false,
    bool OneFolder = false,
    ModExportSwitching Switching = ModExportSwitching.AsTheyAre,
    bool UseOriginals = false);

/// <summary>What an export would copy.</summary>
public sealed record ModExportPlan
{
    /// <summary>The Mods folder.</summary>
    public required string ModsDirectory { get; init; }

    /// <summary>The options it was planned with.</summary>
    public required ModExportOptions Options { get; init; }

    /// <summary>The mods to copy, in the scan's order.</summary>
    public required IReadOnlyList<InstalledMod> Mods { get; init; }

    /// <summary>Where each of <see cref="Mods"/> goes, relative to the export folder, in the same order.</summary>
    public required IReadOnlyList<string> Targets { get; init; }

    /// <summary>How many copies had a number added, <c>Name (2)</c>, to keep names in one folder apart.</summary>
    public required int RenamedCount { get; init; }

    /// <summary>How many switched-off mods are left out.</summary>
    public required int SkippedDisabledCount { get; init; }

    /// <summary>How many files would be copied.</summary>
    public required int FileCount { get; init; }

    /// <summary>How many bytes would be copied.</summary>
    public required long TotalBytes { get; init; }

    /// <summary>How many of the mods have an INI that differs from the copy XXSM kept before changing it.</summary>
    public required int ChangedIniModCount { get; init; }

    /// <summary>Whether the copy would keep XXSM's changes to INIs but not the authors' originals to undo them with.</summary>
    public bool LosesOriginals => Options.SkipMetadata && !Options.UseOriginals && ChangedIniModCount > 0;
}

/// <summary>How far an export has got.</summary>
/// <param name="ModsDone">Mods copied so far.</param>
/// <param name="ModCount">Mods to copy in all.</param>
/// <param name="BytesDone">Bytes copied so far.</param>
/// <param name="TotalBytes">Bytes to copy in all.</param>
/// <param name="CurrentMod">The mod being copied, or <c>null</c> once it is finished.</param>
public sealed record ModExportProgress(int ModsDone, int ModCount, long BytesDone, long TotalBytes, string? CurrentMod);

/// <summary>What an export made.</summary>
/// <param name="Folder">The new folder holding the copy.</param>
/// <param name="ModCount">How many mods it holds.</param>
/// <param name="FileCount">How many files were copied.</param>
/// <param name="Bytes">How many bytes were copied.</param>
public sealed record ModExportResult(string Folder, int ModCount, int FileCount, long Bytes);

