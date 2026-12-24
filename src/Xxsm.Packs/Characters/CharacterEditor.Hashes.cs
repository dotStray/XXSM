namespace Xxsm.Packs.Characters;

public sealed partial class CharacterEditor
{

    /// <inheritdoc />
    public async Task<CharacterEditResult> AddHashesAsync(
        GameData data,
        string internalName,
        IReadOnlyList<PackHashEntry> hashes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(hashes);

        var variant = Require(data, internalName);

        var incoming = Normalise(hashes, variant.InternalName);
        var diagnostics = Inspect(data, variant.InternalName, incoming, variant.Hashes);

        var fresh = incoming
            .Where(entry => !variant.Hashes.Any(existing => Same(existing, entry)))
            .ToList();

        if (fresh.Count == 0)
        {
            return Unchanged(variant) with { Diagnostics = diagnostics };
        }

        await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var updated = WithAddedHashes(overlay with { GameId = data.GameId }, fresh);

                return OverlayUpdate.Write(MarkEdited(updated, variant.InternalName), true);
            },
            cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Added {Count} hashes to {InternalName} for {GameId}",
            fresh.Count,
            variant.InternalName,
            data.GameId);

        return new CharacterEditResult
        {
            InternalName = variant.InternalName,
            DisplayName = variant.DisplayName,
            Origin = variant.Origin == VariantOrigin.Pack ? VariantOrigin.Modified : variant.Origin,
            Changed = true,
            Diagnostics = diagnostics,
            HashCount = variant.Hashes.Count + fresh.Count,
        };
    }

    /// <inheritdoc />
    public async Task<CharacterEditResult> RemoveHashesAsync(
        GameData data,
        string internalName,
        IReadOnlyList<string> hashes,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(hashes);

        var variant = Require(data, internalName);

        var wanted = hashes
            .Select(Core.Hashes.HashText.Normalize)
            .Where(hash => hash is not null)
            .Select(hash => hash!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var diagnostics = new List<Diagnostic>();
        var present = new List<PackHashEntry>();

        foreach (var hash in wanted)
        {
            var matches = variant.Hashes.Where(entry =>
                string.Equals(entry.Hash, hash, StringComparison.OrdinalIgnoreCase)).ToList();

            if (matches.Count == 0)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Info,
                    CharacterDiagnosticCodes.HashNotPresent,
                    $"{variant.DisplayName} does not have the hash {hash}, so nothing was removed for it."));

                continue;
            }

            present.AddRange(matches);
        }

        if (present.Count == 0)
        {
            return Unchanged(variant) with { Diagnostics = diagnostics };
        }

        var packHashes = PackUpdatePlanner.GroupHashes(data.Pack).GetValueOrDefault(variant.InternalName) ?? [];

        var saved = await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var existing = overlay.Hashes ?? new OverlayHashes();
                var variants = Variants(overlay);
                var correction = Existing(variants, variant.InternalName);

                // Both lists kept: out of add undoes the user's paste; into remove hides the pack's hash.
                var add = (existing.Add ?? [])
                    .Where(entry => !present.Any(target => Same(entry, target)))
                    .ToList();

                var remove = new List<PackHashEntry>(existing.Remove ?? []);

                foreach (var entry in present)
                {
                    var wasOurs = (existing.Add ?? []).Any(candidate => Same(candidate, entry) && !IsPinned(correction, candidate));
                    var isInPack = packHashes.Any(candidate => Same(candidate with { Hash = candidate.Hash.Trim() }, entry));

                    // A pinned hash can be in both: only taken out of add, it would return with the pack's set.
                    if ((!wasOurs || isInPack) && !remove.Any(candidate => Same(candidate, entry)))
                    {
                        remove.Add(entry);
                    }
                }

                var updated = overlay with
                {
                    GameId = data.GameId,
                    Hashes = existing with { Add = add, Remove = remove },
                };

                if (correction.PinnedHashes is { } pins)
                {
                    correction = correction with { PinnedHashes = [.. pins.Where(pin => !present.Any(target => Same(pin, target)))] };
                    variants[variant.InternalName] = correction;
                    updated = updated with { Variants = variants };
                }

                if (!HasCorrections(updated, variant.InternalName, correction, Specified(correction)))
                {
                    variants.Remove(variant.InternalName);
                    updated = ReleaseHashes(updated with { Variants = variants }, variant.InternalName, correction);
                    return OverlayUpdate.Write(updated, (Origin: VariantOrigin.Pack, Overlay: updated));
                }

                updated = MarkEdited(updated, variant.InternalName);
                return OverlayUpdate.Write(updated, (Origin: correction.Origin ?? VariantOrigin.Modified, Overlay: updated));
            },
            cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Removed {Count} hashes from {InternalName} for {GameId}",
            present.Count,
            variant.InternalName,
            data.GameId);

        return new CharacterEditResult
        {
            InternalName = variant.InternalName,
            DisplayName = variant.DisplayName,
            Origin = saved.Origin,
            Changed = true,
            Diagnostics = diagnostics,
            HashCount = GameDataService.HashCount(data.Pack, variant.InternalName, saved.Overlay),
        };
    }

    private static List<PackHashEntry> Normalise(IReadOnlyList<PackHashEntry>? hashes, string internalName)
    {
        var normalised = new List<PackHashEntry>();

        foreach (var entry in hashes ?? [])
        {
            if (Core.Hashes.HashText.Normalize(entry.Hash) is not { } hash)
            {
                continue;
            }

            var candidate = entry with { Variant = internalName, Hash = hash };

            if (!normalised.Any(existing => Same(existing, candidate)))
            {
                normalised.Add(candidate);
            }
        }

        return normalised;
    }

    private static bool Same(PackHashEntry left, PackHashEntry right) =>
        string.Equals(left.Variant, right.Variant, StringComparison.OrdinalIgnoreCase)
        && string.Equals(left.Hash, right.Hash, StringComparison.OrdinalIgnoreCase)
        && left.Kind == right.Kind;

    /// <summary>Reports duplicates and cross-variant conflicts; they are named, never blocked.</summary>
    private static List<Diagnostic> Inspect(
        GameData data,
        string internalName,
        IReadOnlyList<PackHashEntry> incoming,
        IReadOnlyList<PackHashEntry> existing)
    {
        var diagnostics = new List<Diagnostic>();

        foreach (var entry in incoming)
        {
            if (existing.Any(candidate => string.Equals(candidate.Hash, entry.Hash, StringComparison.OrdinalIgnoreCase)))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Info,
                    CharacterDiagnosticCodes.DuplicateHash,
                    $"{entry.Hash} is already recorded here, so it was not added twice."));

                continue;
            }

            if (entry.Kind == HashKind.RootVs)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    CharacterDiagnosticCodes.SharedShaderHash,
                    $"{entry.Hash} is a shader hash shared by many characters, so it was kept but " +
                    "will not help identify this one."));
            }

            var claimant = data.Variants.FirstOrDefault(variant =>
                !PathComparer.AreNamesEqual(variant.InternalName, internalName)
                && variant.Hashes.Any(hash =>
                    string.Equals(hash.Hash, entry.Hash, StringComparison.OrdinalIgnoreCase)));

            if (claimant is not null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    CharacterDiagnosticCodes.HashClaimedElsewhere,
                    $"{entry.Hash} is also recorded against {claimant.DisplayName}. It was kept — " +
                    "you may be correcting the pack — but the two will now compete when sorting."));
            }
        }

        return diagnostics;
    }

    private static PackOverlay WithAddedHashes(PackOverlay overlay, IReadOnlyList<PackHashEntry> hashes)
    {
        var existing = overlay.Hashes ?? new OverlayHashes();
        var add = new List<PackHashEntry>(existing.Add ?? []);

        // A hash added back must stop being removed, or the merge would subtract it again.
        var remove = (existing.Remove ?? [])
            .Where(entry => !hashes.Any(candidate => Same(entry, candidate)))
            .ToList();

        foreach (var entry in hashes)
        {
            if (!add.Any(candidate => Same(candidate, entry)))
            {
                add.Add(entry);
            }
        }

        return overlay with { Hashes = existing with { Add = add, Remove = remove } };
    }

    /// <summary>Drops every overlay hash edit and replace mode for one variant, bringing the pack's back.</summary>
    internal static PackOverlay ClearHashes(PackOverlay overlay, string internalName)
    {
        if (overlay.Hashes is not { } hashes)
        {
            return overlay;
        }

        var modes = hashes.VariantModes is { Count: > 0 } existing
            ? existing
                .Where(pair => !PathComparer.AreNamesEqual(pair.Key, internalName))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase)
            : null;

        return overlay with
        {
            Hashes = hashes with
            {
                Add = Without(hashes.Add, internalName),
                Remove = Without(hashes.Remove, internalName),
                VariantModes = modes is { Count: > 0 } ? modes : null,
            },
        };
    }

    /// <summary>Releases planner additions and replace mode on unlock or when no corrections remain.
    /// A legacy mode without markers is dropped only when the variant has no corrections left.</summary>
    private static PackOverlay ReleaseHashes(PackOverlay overlay, string internalName, OverlayVariant entry)
    {
        if (overlay.Hashes is not { } hashes || entry.PinnedHashes is null)
        {
            return overlay.Hashes?.ModeFor(internalName) == HashMergeMode.Replace
                ? ClearHashes(overlay, internalName)
                : overlay;
        }

        var modes = new Dictionary<string, HashMergeMode>(hashes.VariantModes ?? new Dictionary<string, HashMergeMode>(),
            StringComparer.OrdinalIgnoreCase);
        if (modes.TryGetValue(internalName, out var mode) && mode == HashMergeMode.Replace)
        {
            modes.Remove(internalName);
            if (entry.RestoreMerge == true)
            {
                modes[internalName] = HashMergeMode.Merge;
            }
        }

        var add = hashes.Add?.Where(row => !PathComparer.AreNamesEqual(row.Variant, internalName) || !IsPinned(entry, row)).ToList();
        return overlay with { Hashes = hashes with { Add = add, VariantModes = modes.Count == 0 ? null : modes } };
    }

    private static bool IsPinned(OverlayVariant entry, PackHashEntry row) =>
        entry.PinnedHashes?.Any(pin => pin == row || (pin?.AdditionalData is not null && row.AdditionalData is not null
            && Same(pin, row)
            && JsonElement.DeepEquals(JsonSerializer.SerializeToElement(pin, PackJsonContext.Default.PackHashEntry),
                JsonSerializer.SerializeToElement(row, PackJsonContext.Default.PackHashEntry)))) == true;

    private static List<PackHashEntry>? Without(IReadOnlyList<PackHashEntry>? entries, string internalName)
    {
        if (entries is not { Count: > 0 })
        {
            return null;
        }

        var kept = entries
            .Where(entry => !PathComparer.AreNamesEqual(entry.Variant, internalName))
            .ToList();

        return kept.Count == 0 ? null : kept;
    }

    private static bool HasOwnHashes(PackOverlay overlay, string internalName) =>
        (overlay.Hashes?.Add ?? []).Any(entry => PathComparer.AreNamesEqual(entry.Variant, internalName))
        || (overlay.Hashes?.Remove ?? []).Any(entry => PathComparer.AreNamesEqual(entry.Variant, internalName));

    /// <summary>Whether the overlay changes a variant's hashes at all: its own edits, or a mode of its own.</summary>
    private static bool HasHashOverride(PackOverlay overlay, string internalName) =>
        HasOwnHashes(overlay, internalName)
        || (overlay.Hashes?.VariantModes?.Keys ?? []).Any(key => PathComparer.AreNamesEqual(key, internalName));
}
