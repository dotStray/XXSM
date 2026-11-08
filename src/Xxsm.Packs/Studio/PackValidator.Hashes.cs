namespace Xxsm.Packs.Studio;

public static partial class PackValidator
{

    private static void ValidateHashes(
        PackDraft draft,
        Dictionary<string, PackVariant> kept,
        SortSettings settings,
        List<PackDiagnostic> problems)
    {
        var sharing = ClassifyHashes(draft, kept, settings, problems);

        foreach (var (hash, variants) in sharing.FanOuts)
        {
            problems.Add(Warning(
                PackValidationCodes.HashFansOut,
                $"The hash {hash} appears on {EnglishCount.Plural(variants.Count, "character", "characters")}, so it " +
                "can't identify anyone; it will be ignored.",
                PackSchema.HashesFile,
                hash,
                new PackDiagnosticTarget { Field = PackDiagnosticFields.Hashes, Hash = hash, Characters = variants }));
        }

        foreach (var group in sharing.Shared)
        {
            var names = group.Families.Select(f => Name(kept[f])).ToList();
            var count = group.Hashes.Count;

            problems.Add(Warning(
                PackValidationCodes.HashSharedBetweenFamilies,
                $"{JoinNames(names)} share {EnglishCount.Plural(count, "hash", "hashes")}, so a mod carrying only " +
                (count == 1 ? "that one" : "those") + " can't be told apart by hash.",
                PackSchema.HashesFile,
                group.Families[0],
                On(PackDiagnosticFields.Hashes, group.Families)));
        }
    }

    /// <summary>Which hashes too many characters carry, and which exactly one set of families shares.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="kept">The characters later checks can rely on, from <see cref="ValidateIds"/>.</param>
    /// <param name="settings">The sorter's thresholds.</param>
    /// <param name="problems">Where to report malformed hashes and characters without any, or null not to.</param>
    internal static HashClassification ClassifyHashes(
        PackDraft draft,
        Dictionary<string, PackVariant> kept,
        SortSettings settings,
        List<PackDiagnostic>? problems)
    {
        var ignored = new HashSet<string>(StringComparer.Ordinal);

        foreach (var raw in draft.Hashes.IgnoredHashes ?? [])
        {
            if (HashText.Normalize(raw) is { } hash)
            {
                ignored.Add(hash);
            }
            else
            {
                problems?.Add(Warning(
                    PackValidationCodes.IgnoredHashMalformed,
                    $"'{raw}' is on the list of hashes to ignore, but it is not a hash — a hash is 8 or 16 of the " +
                    "characters 0–9 and a–f.",
                    PackSchema.HashesFile,
                    raw,
                    new PackDiagnosticTarget { Field = PackDiagnosticFields.IgnoredHashes, Hash = raw }));
            }
        }

        var withHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var unknown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var claims = new Dictionary<string, (HashSet<string> Variants, HashSet<string> Families, bool OnlyShader)>(
            StringComparer.Ordinal);

        foreach (var entry in draft.Hashes.Entries ?? [])
        {
            if (!kept.TryGetValue(entry.Variant ?? string.Empty, out var variant))
            {
                if (unknown.Add(entry.Variant ?? string.Empty))
                {
                    problems?.Add(Warning(
                        PackDiagnosticCodes.HashForUnknownVariant,
                        $"There are hashes for '{entry.Variant}', but no character has that internal name. " +
                        "They will be ignored.",
                        PackSchema.HashesFile,
                        entry.Variant,
                        On(PackDiagnosticFields.Hashes, entry.Variant ?? string.Empty)));
                }

                continue;
            }

            if (HashText.Normalize(entry.Hash) is not { } hash)
            {
                // A warning, not an error: nothing indexes it, and real upstream data has a few.
                problems?.Add(Warning(
                    PackValidationCodes.HashMalformed,
                    $"{Name(variant)} has '{entry.Hash}' as a hash, but a hash is 8 or 16 of the characters " +
                    "0–9 and a–f. It will be ignored.",
                    PackSchema.HashesFile,
                    variant.InternalName,
                    new PackDiagnosticTarget
                    {
                        Field = PackDiagnosticFields.Hashes,
                        Hash = entry.Hash,
                        Characters = [variant.InternalName],
                    }));
                continue;
            }

            withHashes.Add(variant.InternalName);

            if (!claims.TryGetValue(hash, out var claim))
            {
                claim = (new(StringComparer.OrdinalIgnoreCase), new(StringComparer.OrdinalIgnoreCase), true);
            }

            claim.Variants.Add(variant.InternalName);
            claim.Families.Add(FamilyOf(variant, kept));
            claims[hash] = claim with { OnlyShader = claim.OnlyShader && entry.Kind == HashKind.RootVs };
        }

        foreach (var variant in kept.Values.Where(v => !withHashes.Contains(v.InternalName)))
        {
            problems?.Add(Warning(
                PackDiagnosticCodes.VariantWithoutHashes,
                $"{Name(variant)} has no hashes yet, so mods will be filed to it by name rather than by hash.",
                PackSchema.HashesFile,
                variant.InternalName,
                On(PackDiagnosticFields.Hashes, variant.InternalName)));
        }

        var fanOuts = new List<(string Hash, IReadOnlyList<string> Variants)>();
        var shared = new Dictionary<string, (List<string> Families, List<string> Hashes)>(StringComparer.OrdinalIgnoreCase);

        foreach (var (hash, claim) in claims.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            // A shader hash identifies nobody, and one the pack ignores is dealt with.
            if (claim.OnlyShader || ignored.Contains(hash))
            {
                continue;
            }

            if (claim.Variants.Count > settings.AmbiguityThreshold)
            {
                fanOuts.Add((hash, [.. claim.Variants.Order(StringComparer.OrdinalIgnoreCase)]));
                continue;
            }

            if (claim.Families.Count > 1)
            {
                var families = claim.Families.Order(StringComparer.OrdinalIgnoreCase).ToList();
                var key = string.Join('\u0001', families);

                if (!shared.TryGetValue(key, out var group))
                {
                    group = (families, []);
                    shared[key] = group;
                }

                group.Hashes.Add(hash);
            }
        }

        var carriers = claims.ToDictionary(
            c => c.Key,
            c => (IReadOnlyList<string>)[.. c.Value.Variants.Order(StringComparer.OrdinalIgnoreCase)],
            StringComparer.Ordinal);

        // An ignore entry no character's hash matches is dead weight.
        foreach (var hash in ignored.Where(hash => !carriers.ContainsKey(hash)).Order(StringComparer.Ordinal))
        {
            problems?.Add(Warning(
                PackValidationCodes.IgnoredHashUnused,
                $"The pack ignores '{hash}', but no character carries it, so the entry does nothing.",
                PackSchema.HashesFile,
                hash,
                new PackDiagnosticTarget { Field = PackDiagnosticFields.IgnoredHashes, Hash = hash }));
        }

        return new HashClassification(
            fanOuts,
            [.. shared.Values.Select(g => new SharedHashGroup(g.Families, g.Hashes))],
            carriers,
            ignored);
    }

    /// <summary>The characters later checks can rely on: one per internal name, each a valid id.</summary>
    internal static Dictionary<string, PackVariant> KeptVariants(PackDraft draft) => ValidateIds(draft, []);

    /// <summary>The family a character belongs to: its base's internal name, or its own.</summary>
    internal static string FamilyOf(PackVariant variant, Dictionary<string, PackVariant> kept) =>
        variant.BaseCharacterId is { Length: > 0 } parent
        && kept.TryGetValue(parent, out var found)
        && !string.Equals(found.InternalName, variant.InternalName, StringComparison.OrdinalIgnoreCase)
            ? found.InternalName
            : variant.InternalName;

    private static void Group(Dictionary<string, List<PackVariant>> groups, string key, PackVariant variant)
    {
        if (!groups.TryGetValue(key, out var list))
        {
            list = [];
            groups[key] = list;
        }

        list.Add(variant);
    }

    /// <summary>A variant as a sentence names it: its display name, and its id when that differs.</summary>
    private static string Name(PackVariant variant) =>
        string.IsNullOrWhiteSpace(variant.DisplayName)
        || string.Equals(variant.DisplayName, variant.InternalName, StringComparison.Ordinal)
            ? $"'{variant.InternalName}'"
            : $"'{variant.DisplayName}' ({variant.InternalName})";

    private static string Names(IEnumerable<PackVariant> variants) => JoinNames([.. variants.Select(Name)]);

    private static string JoinNames(List<string> names) =>
        names.Count switch
        {
            0 => string.Empty,
            1 => names[0],
            2 => $"{names[0]} and {names[1]}",
            _ => string.Join(", ", names.Take(names.Count - 1)) + " and " + names[^1],
        };

    private static string Label(string? displayName, string id) =>
        string.IsNullOrWhiteSpace(displayName) ? $"'{id}'" : displayName;
}
