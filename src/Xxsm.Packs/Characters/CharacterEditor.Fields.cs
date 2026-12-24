namespace Xxsm.Packs.Characters;

public sealed partial class CharacterEditor
{

    /// <inheritdoc />
    public async Task<CharacterEditResult> ResetAsync(
        GameData data,
        string internalName,
        IReadOnlyList<string>? fields,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);

        var variant = Require(data, internalName);

        if (fields is null or { Count: 0 } && variant.Origin == VariantOrigin.Custom)
        {
            throw new ModOperationException(
                $"'{variant.DisplayName}' was created by you, so there is no pack version to reset " +
                "to. Delete it instead — which asks where its mods should go first.",
                internalName);
        }

        // Checked before the overlay is read: the change may be repeated and must not throw.
        var named = new List<string>();

        foreach (var field in fields ?? [])
        {
            if (PathComparer.AreNamesEqual(field, OverlayFields.Hashes))
            {
                named.Add(OverlayFields.Hashes);
                continue;
            }

            named.Add(OverlayFields.All.FirstOrDefault(name => PathComparer.AreNamesEqual(name, field))
                      ?? throw new ModOperationException(
                          $"'{field}' is not a field a character has. " +
                          $"The fields are: {string.Join(", ", OverlayFields.All)}.",
                          internalName));
        }

        OverlayUpdate<(List<string>? Reset, bool StillOverrides, int Count)> Save(
            PackOverlay updated, List<string> reset, bool stillOverrides) =>
            OverlayUpdate.Write(updated, ((List<string>?)reset, stillOverrides, GameDataService.HashCount(data.Pack, internalName, updated)));

        var outcome = await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var variants = Variants(overlay);

                if (!variants.TryGetValue(internalName, out var entry))
                {
                    // A hash edit or mode can be left without an entry, and still changes the pack's hashes.
                    var resetsHashes = named.Count == 0 || named.Contains(OverlayFields.Hashes);

                    return resetsHashes && HasHashOverride(overlay, internalName)
                        ? Save(
                            ClearHashes(overlay with { GameId = data.GameId }, internalName),
                            named.Count == 0 ? [] : [OverlayFields.Hashes], false)
                        : OverlayUpdate.Keep((Reset: (List<string>?)null, StillOverrides: true, Count: variant.Hashes.Count));
                }

                if (named.Count == 0)
                {
                    variants.Remove(internalName);

                    return Save(
                        ClearHashes(overlay with { GameId = data.GameId, Variants = variants }, internalName),
                        [], false);
                }

                var specified = Specified(entry);
                var reset = new List<string>();
                var updatedOverlay = overlay with { GameId = data.GameId };

                foreach (var canonical in named)
                {
                    if (canonical == OverlayFields.Hashes)
                    {
                        updatedOverlay = ClearHashes(updatedOverlay, internalName);
                        entry = entry with { PinnedHashes = null, RestoreMerge = null };
                        reset.Add(OverlayFields.Hashes);
                    }
                    else if (specified.Remove(canonical))
                    {
                        entry = Clear(entry, canonical);
                        reset.Add(canonical);
                    }
                }

                if (reset.Count == 0)
                {
                    return OverlayUpdate.Keep((Reset: (List<string>?)null, StillOverrides: true, Count: variant.Hashes.Count));
                }

                // An entry that no longer overrides anything is removed, so origin goes back to pack.
                entry = ForgetPins(entry, reset.Contains);
                var stillOverrides = HasCorrections(updatedOverlay, internalName, entry, specified);

                if (stillOverrides)
                {
                    variants[internalName] = entry with { SpecifiedFields = specified };
                }
                else
                {
                    variants.Remove(internalName);
                    updatedOverlay = ReleaseHashes(updatedOverlay, internalName, entry);
                }

                return Save(updatedOverlay with { Variants = variants }, reset, stillOverrides);
            },
            cancellationToken).ConfigureAwait(false);

        if (outcome.Reset is not { } resetFields)
        {
            return Unchanged(variant);
        }

        if (resetFields.Count == 0)
        {
            _logger.Information(
                "Reset {InternalName} for {GameId} to the pack's version", internalName, data.GameId);

            return new CharacterEditResult
            {
                InternalName = internalName,
                DisplayName = data.Pack?.Variants
                    .FirstOrDefault(v => PathComparer.AreNamesEqual(v.InternalName, internalName))
                    ?.DisplayName ?? internalName,
                Origin = VariantOrigin.Pack,
                HashCount = outcome.Count,
                Changed = true,
            };
        }

        _logger.Information(
            "Reset {Fields} on {InternalName} for {GameId}",
            string.Join(", ", resetFields),
            internalName,
            data.GameId);

        return new CharacterEditResult
        {
            InternalName = internalName,
            DisplayName = variant.DisplayName,
            Origin = outcome.StillOverrides ? variant.Origin : VariantOrigin.Pack,
            HashCount = outcome.Count,
            Changed = true,
        };
    }

    /// <inheritdoc />
    public async Task<CharacterEditResult> UnlockAsync(
        GameData data,
        string internalName,
        IReadOnlyList<string>? fields,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);

        var variant = Require(data, internalName);

        if (variant.Origin == VariantOrigin.Custom)
        {
            throw new ModOperationException(
                $"'{variant.DisplayName}' was created by you, so there is nothing upstream for a " +
                "pack update to bring in. Unlocking it would change nothing.",
                internalName);
        }

        var keep = (fields ?? [])
            .Where(field => !string.IsNullOrWhiteSpace(field))
            .Select(field => OverlayFields.All.FirstOrDefault(name => PathComparer.AreNamesEqual(name, field))
                             ?? throw new ModOperationException(
                                 $"'{field}' is not a field a character has. " +
                                 $"The fields are: {string.Join(", ", OverlayFields.All)}.",
                                 internalName))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var unlocked = await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var variants = Variants(overlay);

                if (!variants.TryGetValue(internalName, out var entry))
                {
                    return OverlayUpdate.Keep((PackOverlay?)null);
                }

                var specified = Specified(entry);
                foreach (var field in specified.Where(field => !keep.Contains(field) && IsPinned(entry, field)).ToList())
                {
                    specified.Remove(field);
                    entry = Clear(entry, field);
                }

                entry = ForgetPins(entry, field => !keep.Contains(field));
                if (!keep.Contains(OverlayFields.Hashes) && entry.PinnedHashes is not null)
                {
                    overlay = ReleaseHashes(overlay, internalName, entry);
                    entry = entry with { PinnedHashes = null, RestoreMerge = null };
                }

                variants[internalName] = entry with
                {
                    Locked = false,
                    LockedFields = keep.Count == 0 ? null : keep,
                    SpecifiedFields = specified,
                };

                var saved = overlay with { GameId = data.GameId, Variants = variants };
                return OverlayUpdate.Write(saved, (PackOverlay?)saved);
            },
            cancellationToken).ConfigureAwait(false);

        if (unlocked is null)
        {
            return Unchanged(variant);
        }

        _logger.Information(
            "Unlocked {InternalName} for {GameId}; still protected: {Fields}",
            internalName,
            data.GameId,
            keep.Count == 0 ? "nothing" : string.Join(", ", keep));

        return new CharacterEditResult
        {
            InternalName = internalName,
            DisplayName = variant.DisplayName,
            Origin = variant.Origin,
            Changed = true,
            HashCount = GameDataService.HashCount(data.Pack, internalName, unlocked),
        };
    }

    /// <summary>A hand edit or an older writer can change the value without removing its marker.</summary>
    private static bool IsPinned(OverlayVariant entry, string field) =>
        entry.PinnedFields?.TryGetValue(field, out var pinned) == true
        && JsonElement.DeepEquals(pinned, PackUpdatePlanner.FieldSnapshot(entry, field));

    private static OverlayVariant ForgetPins(OverlayVariant entry, Func<string, bool> remove)
    {
        var kept = entry.PinnedFields?.Where(pair => !OverlayFields.IsKnown(pair.Key) || !remove(pair.Key))
            .ToDictionary(pair => pair.Key, pair => pair.Value);
        return entry with { PinnedFields = kept is { Count: > 0 } ? kept : null };
    }

    private static bool HasCorrections(PackOverlay overlay, string name, OverlayVariant entry, HashSet<string> fields) =>
        entry.Origin == VariantOrigin.Custom || entry.AdditionalData is { Count: > 0 }
        || fields.Any(field => !IsPinned(entry, field))
        || (overlay.Hashes?.Add ?? []).Any(row => PathComparer.AreNamesEqual(row.Variant, name) && !IsPinned(entry, row))
        || (overlay.Hashes?.Remove ?? []).Any(row => PathComparer.AreNamesEqual(row.Variant, name));

    /// <summary>Whether the installed pack itself hides a variant. False when it has no such variant.</summary>
    private static bool PackHidden(GameData data, string internalName) =>
        data.Pack?.Variants
            .FirstOrDefault(variant => PathComparer.AreNamesEqual(variant.InternalName, internalName))
            ?.Hidden ?? false;

    /// <summary>The overridable fields an entry is authoritative for, as a set that can be added to.</summary>
    private static HashSet<string> Specified(OverlayVariant entry)
    {
        if (entry.SpecifiedFields is { } known)
        {
            return new HashSet<string>(
                known.Where(OverlayFields.IsKnown), StringComparer.OrdinalIgnoreCase);
        }

        var fields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (field, value) in OverlayFields.ValuesOf(entry))
        {
            if (value is not null)
            {
                fields.Add(field);
            }
        }

        return fields;
    }

    private static OverlayVariant Set(
        OverlayVariant entry, HashSet<string> fields, string field, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return entry;
        }

        fields.Add(field);
        return Write(entry, field, value.Trim());
    }

    private static OverlayVariant Apply(
        OverlayVariant entry,
        HashSet<string> fields,
        string field,
        EditField<string> edit,
        Func<string, string>? normalise = null)
    {
        if (!edit.IsSet)
        {
            return entry;
        }

        fields.Add(field);

        var value = edit.Value is { Length: > 0 } text
            ? normalise?.Invoke(text) ?? text
            : null;

        return Write(entry, field, value);
    }

    private static OverlayVariant Clear(OverlayVariant entry, string field) => Write(entry, field, null);

    private static OverlayVariant Write(OverlayVariant entry, string field, string? value) => field switch
    {
        OverlayFields.DisplayName => entry with { DisplayName = value },
        OverlayFields.BaseCharacterId => entry with { BaseCharacterId = value },
        OverlayFields.IsDefaultVariant => entry with
        {
            IsDefaultVariant = bool.TryParse(value, out var flag) ? flag : null,
        },
        OverlayFields.Aliases => value is null ? entry with { Aliases = null } : entry,
        OverlayFields.ModFilesName => entry with { ModFilesName = value },
        OverlayFields.Image => entry with { Image = value },
        OverlayFields.ReleaseDate => entry with { ReleaseDate = value },
        OverlayFields.Attributes => value is null ? entry with { Attributes = null } : entry,
        OverlayFields.Hidden => entry with { Hidden = bool.TryParse(value, out var hidden) ? hidden : null },
        OverlayFields.Notes => entry with { Notes = value },
        _ => entry,
    };

    /// <summary>Marks a variant as edited, so a hash change locks it as any other change does.</summary>
    private static PackOverlay MarkEdited(PackOverlay overlay, string internalName)
    {
        var variants = Variants(overlay);
        var entry = Existing(variants, internalName);

        variants[internalName] = entry with
        {
            SpecifiedFields = Specified(entry),
            Origin = entry.Origin ?? VariantOrigin.Modified,
            Locked = entry.Locked ?? true,
        };

        return overlay with { Variants = variants };
    }
}
