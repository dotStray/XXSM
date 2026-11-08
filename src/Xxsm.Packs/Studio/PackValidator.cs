namespace Xxsm.Packs.Studio;

/// <summary>The checks a pack must pass before export, the same the presets builder runs. Pure.</summary>
/// <remarks>An error means the pack would work wrongly and blocks export; a warning blocks nothing.</remarks>
public static partial class PackValidator
{
    /// <summary>A stand-in pack folder: whether a path stays inside a pack does not depend on where it is.</summary>
    private static readonly string PortableRoot = Path.Combine(Path.GetTempPath(), "xxsm-pack");

    /// <summary>The size above which a picture is warned about: everyone installing downloads it.</summary>
    public const long LargePictureBytes = 200L * 1024;

    /// <summary>Checks a draft.</summary>
    /// <param name="draft">The draft to check.</param>
    /// <param name="settings">The sorter's thresholds, for the fan-out check. Defaults to
    /// <see cref="SortSettings.Default"/>.</param>
    /// <param name="imageBytes">A pack-relative picture path's size in bytes, or null when missing; itself null
    /// to skip the picture-file checks.</param>
    /// <returns>Every problem found.</returns>
    public static PackValidationResult Validate(
        PackDraft draft,
        SortSettings? settings = null,
        Func<string, long?>? imageBytes = null)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var problems = new List<PackDiagnostic>();

        ValidateGame(draft, problems);

        var kept = ValidateIds(draft, problems);
        ValidateVariants(draft, kept, imageBytes, problems);
        ValidateFamilies(kept, problems);
        ValidateHashes(draft, kept, settings ?? SortSettings.Default, problems);

        return new PackValidationResult(
        [
            .. problems
                .OrderByDescending(p => p.Severity)
                .ThenBy(p => p.Subject ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.Code, StringComparer.Ordinal),
        ]);
    }

    private static void ValidateGame(PackDraft draft, List<PackDiagnostic> problems)
    {
        var game = draft.Game;

        if (!PackDrafts.IsValidId(draft.GameId))
        {
            problems.Add(Error(
                PackValidationCodes.GameIdInvalid,
                $"'{draft.GameId}' cannot be a game id — only letters, digits, underscores and hyphens are allowed.",
                PackSchema.ManifestFile,
                target: On(PackDiagnosticFields.GameId)));
        }

        if (!string.IsNullOrWhiteSpace(game.GameId)
            && !string.Equals(game.GameId, draft.GameId, StringComparison.OrdinalIgnoreCase))
        {
            problems.Add(Error(
                PackDiagnosticCodes.GameIdMismatch,
                $"The game is called '{game.GameId}' in one place and '{draft.GameId}' in another. " +
                "They have to match.",
                PackSchema.GameFile,
                target: On(PackDiagnosticFields.GameId)));
        }

        if (string.IsNullOrWhiteSpace(game.DisplayName))
        {
            problems.Add(Error(
                PackValidationCodes.GameWithoutName, "The game has no name.", PackSchema.GameFile, target: On(PackDiagnosticFields.GameName)));
        }

        if (string.IsNullOrWhiteSpace(draft.Manifest.PackVersion))
        {
            problems.Add(Error(
                PackValidationCodes.PackVersionMissing,
                "The pack has no version, so nobody could tell an update from the copy they have.",
                PackSchema.ManifestFile,
                target: On(PackDiagnosticFields.PackVersion)));
        }

        foreach (var (id, attribute) in game.Attributes ?? new Dictionary<string, AttributeDefinition>())
        {
            if (!PackDrafts.IsValidId(id))
            {
                problems.Add(Error(
                    PackValidationCodes.AttributeIdInvalid,
                    $"'{id}' cannot be an attribute id — only letters, digits, underscores and hyphens are allowed.",
                    PackSchema.GameFile,
                    id,
                    new PackDiagnosticTarget { Field = PackDiagnosticFields.AttributeDefinition, Attribute = id }));
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var value in attribute.Values ?? [])
            {
                if (!PackDrafts.IsValidId(value.Id))
                {
                    problems.Add(Error(
                        PackValidationCodes.AttributeIdInvalid,
                        $"'{value.Id}' cannot be a value of {Label(attribute.DisplayName, id)} — only letters, " +
                        "digits, underscores and hyphens are allowed.",
                        PackSchema.GameFile,
                        id,
                        new PackDiagnosticTarget { Field = PackDiagnosticFields.AttributeDefinition, Attribute = id, Value = value.Id }));
                }
                else if (!seen.Add(value.Id))
                {
                    problems.Add(Error(
                        PackValidationCodes.AttributeValueDuplicate,
                        $"{Label(attribute.DisplayName, id)} lists the value '{value.Id}' twice.",
                        PackSchema.GameFile,
                        id,
                        new PackDiagnosticTarget { Field = PackDiagnosticFields.AttributeDefinition, Attribute = id, Value = value.Id }));
                }
            }
        }
    }

    /// <summary>Reports unusable ids; returns one valid variant per internal name for later checks.</summary>
    private static Dictionary<string, PackVariant> ValidateIds(PackDraft draft, List<PackDiagnostic> problems)
    {
        var kept = new Dictionary<string, PackVariant>(StringComparer.OrdinalIgnoreCase);

        foreach (var variant in draft.Variants)
        {
            if (string.IsNullOrWhiteSpace(variant.InternalName))
            {
                problems.Add(Error(
                    PackDiagnosticCodes.MissingInternalName,
                    $"{(string.IsNullOrWhiteSpace(variant.DisplayName) ? "A character" : $"'{variant.DisplayName}'")} " +
                    "has no internal name, so nothing can refer to it.",
                    PackSchema.VariantsFile));
                continue;
            }

            if (!PackDrafts.IsValidId(variant.InternalName))
            {
                problems.Add(Error(
                    PackDiagnosticCodes.InvalidInternalName,
                    $"'{variant.InternalName}' cannot be an internal name — only letters, digits, underscores and " +
                    "hyphens are allowed, because it becomes a folder name.",
                    PackSchema.VariantsFile,
                    variant.InternalName,
                    On(PackDiagnosticFields.InternalName, variant.InternalName)));
                continue;
            }

            if (kept.TryGetValue(variant.InternalName, out var existing))
            {
                problems.Add(Error(
                    PackDiagnosticCodes.DuplicateInternalName,
                    $"'{existing.InternalName}' and '{variant.InternalName}' are the same internal name — ids ignore " +
                    "capitals. Rename one of them.",
                    PackSchema.VariantsFile,
                    variant.InternalName,
                    On(PackDiagnosticFields.InternalName, variant.InternalName, existing.InternalName)));
                continue;
            }

            kept[variant.InternalName] = variant;
        }

        return kept;
    }

    private static string Kilobytes(long bytes) =>
        ((bytes + 1023) / 1024).ToString(CultureInfo.InvariantCulture);

    private static PackDiagnostic Error(
        string code, string message, string file, string? subject = null, PackDiagnosticTarget? target = null) =>
        new(DiagnosticSeverity.Error, code, message, file, subject) { Target = target };

    private static PackDiagnostic Warning(
        string code, string message, string file, string? subject = null, PackDiagnosticTarget? target = null) =>
        new(DiagnosticSeverity.Warning, code, message, file, subject) { Target = target };

    /// <summary>What a problem about a field of one or more characters points at.</summary>
    private static PackDiagnosticTarget On(string field, params IEnumerable<string> characters) =>
        new() { Field = field, Characters = [.. characters] };
}
