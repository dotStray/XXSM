namespace Xxsm.Packs.Studio;

/// <summary>Stable codes for the checks <see cref="PackValidator"/> adds to the loader's own.</summary>
public static class PackValidationCodes
{
    /// <summary>The game id cannot name a folder.</summary>
    public const string GameIdInvalid = "pack.game-id.invalid";

    /// <summary>The game has no name.</summary>
    public const string GameWithoutName = "pack.game.no-name";

    /// <summary>The manifest has no pack version.</summary>
    public const string PackVersionMissing = "pack.manifest.no-version";

    /// <summary>An attribute id, or one of its value ids, cannot be an id.</summary>
    public const string AttributeIdInvalid = "pack.attribute.invalid-id";

    /// <summary>An enumerated attribute lists the same value twice.</summary>
    public const string AttributeValueDuplicate = "pack.attribute.duplicate-value";

    /// <summary>A variant has no display name.</summary>
    public const string VariantWithoutDisplayName = "pack.variant.no-display-name";

    /// <summary>The folder a variant's mods would be filed in cannot exist.</summary>
    public const string FolderNameUnusable = "pack.variant.folder-name-unusable";

    /// <summary>Two variants would file their mods in the same folder.</summary>
    public const string FolderNameShared = "pack.variant.folder-name-shared";

    /// <summary>A variant's folder is the one unsorted mods go to.</summary>
    public const string FolderIsOthers = "pack.variant.folder-is-others";

    /// <summary>Two variants look the same to name matching.</summary>
    public const string NamesIndistinct = "pack.variant.names-indistinct";

    /// <summary>A variant sets an attribute the game does not declare.</summary>
    public const string AttributeUndeclared = "pack.variant.attribute-undeclared";

    /// <summary>A variant sets an attribute to a value the game does not declare.</summary>
    public const string AttributeValueUndeclared = "pack.variant.attribute-value-undeclared";

    /// <summary>A numeric attribute holds something other than a number.</summary>
    public const string AttributeNotNumber = "pack.variant.attribute-not-number";

    /// <summary>A variant has no portrait. A warning, never an error.</summary>
    public const string PortraitMissing = "pack.variant.no-portrait";

    /// <summary>A variant names a picture that is not in the pack.</summary>
    public const string PortraitFileMissing = "pack.variant.portrait-file-missing";

    /// <summary>A variant's picture is larger than a pack should carry.</summary>
    public const string PortraitTooLarge = "pack.variant.portrait-too-large";

    /// <summary>A variant's picture is a file on this computer, which a pack cannot carry.</summary>
    public const string PortraitOutsidePack = "pack.variant.portrait-outside-pack";

    /// <summary>A variant is an outfit of something that is itself an outfit.</summary>
    public const string OutfitOfOutfit = "pack.family.outfit-of-outfit";

    /// <summary>A hash entry is not 8 or 16 hex digits.</summary>
    public const string HashMalformed = "pack.hashes.malformed";

    /// <summary>A deny-listed hash is not 8 or 16 hex digits.</summary>
    public const string IgnoredHashMalformed = "pack.hashes.ignored-malformed";

    /// <summary>A hash is on so many characters the sorter will ignore it.</summary>
    public const string HashFansOut = "pack.hashes.fan-out";

    /// <summary>The pack ignores a hash no character carries, so the entry does nothing.</summary>
    public const string IgnoredHashUnused = "pack.hashes.ignored-unused";

    /// <summary>Hashes are claimed by more than one family.</summary>
    public const string HashSharedBetweenFamilies = "pack.hashes.shared-between-families";
}

/// <summary>Everything wrong with a draft, worst first.</summary>
/// <param name="Problems">Errors before warnings, then by subject; each names the variant, hash or
/// file.</param>
public sealed record PackValidationResult(IReadOnlyList<PackDiagnostic> Problems)
{
    /// <summary>How many problems block export.</summary>
    public int ErrorCount => Problems.Count(p => p.Severity == DiagnosticSeverity.Error);

    /// <summary>How many problems are worth knowing about but block nothing.</summary>
    public int WarningCount => Problems.Count(p => p.Severity == DiagnosticSeverity.Warning);

    /// <summary>Whether the draft may be exported: no errors. Warnings never block it.</summary>
    public bool CanExport => ErrorCount == 0;
}

/// <summary>What <see cref="PackValidator.ClassifyHashes"/> found.</summary>
/// <param name="FanOuts">Hashes too many characters carry to identify anyone, with every carrier.</param>
/// <param name="Shared">Hashes shared by exactly one set of families, grouped by that set.</param>
/// <param name="Carriers">Every well-formed hash, with the characters that carry it.</param>
/// <param name="Ignored">The hashes the pack already ignores.</param>
internal sealed record HashClassification(
    IReadOnlyList<(string Hash, IReadOnlyList<string> Variants)> FanOuts,
    IReadOnlyList<SharedHashGroup> Shared,
    IReadOnlyDictionary<string, IReadOnlyList<string>> Carriers,
    IReadOnlySet<string> Ignored);

