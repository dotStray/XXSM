namespace Xxsm.Packs.Studio;

public static partial class DraftEdits
{

    /// <summary>Adds hashes to a character; ones it has, and anything not a hash, are skipped.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="internalName">The character.</param>
    /// <param name="hashes">The hashes, normally from <see cref="Hashes.HashPaste"/>. Their variant is ignored.</param>
    /// <exception cref="ModOperationException">There is no such character.</exception>
    public static DraftHashChange AddHashes(PackDraft draft, string internalName, IReadOnlyList<PackHashEntry> hashes)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(hashes);

        var id = Require(draft, internalName).InternalName;
        var entries = (draft.Hashes.Entries ?? []).ToList();
        var have = entries.Where(e => Same(e.Variant, id)).Select(e => (e.Hash.ToLowerInvariant(), e.Kind)).ToHashSet();
        var added = 0;

        foreach (var entry in hashes)
        {
            if (HashText.Normalize(entry.Hash) is { } hash && have.Add((hash, entry.Kind)))
            {
                entries.Add(entry with { Variant = id, Hash = hash });
                added++;
            }
        }

        return new DraftHashChange(added == 0 ? draft : draft with { Hashes = draft.Hashes with { Entries = entries } }, added);
    }

    /// <summary>Removes hashes from a character, in any capitalisation and of any kind.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="internalName">The character.</param>
    /// <param name="hashes">The hash values to remove.</param>
    /// <exception cref="ModOperationException">There is no such character.</exception>
    public static DraftHashChange RemoveHashes(PackDraft draft, string internalName, IReadOnlyCollection<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(hashes);

        var id = Require(draft, internalName).InternalName;
        var targets = hashes.Select(h => h.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var entries = (draft.Hashes.Entries ?? []).ToList();
        var removed = entries.RemoveAll(e => Same(e.Variant, id) && targets.Contains(e.Hash));

        return new DraftHashChange(removed == 0 ? draft : draft with { Hashes = draft.Hashes with { Entries = entries } }, removed);
    }

    /// <summary>Makes a character's hashes exactly these; one it already has keeps its kind.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="internalName">The character.</param>
    /// <param name="hashes">The hashes to keep, normally from <see cref="Hashes.HashPaste"/>. Their variant is
    /// ignored.</param>
    /// <exception cref="ModOperationException">There is no such character.</exception>
    public static DraftHashReplacement ReplaceHashes(PackDraft draft, string internalName, IReadOnlyList<PackHashEntry> hashes)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(hashes);

        var id = Require(draft, internalName).InternalName;
        var wanted = hashes
            .Select(e => HashText.Normalize(e.Hash))
            .OfType<string>()
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var have = (draft.Hashes.Entries ?? [])
            .Where(e => Same(e.Variant, id))
            .Select(e => e.Hash)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var removed = RemoveHashes(draft, id, [.. have.Where(h => !wanted.Contains(h))]);
        var added = AddHashes(
            removed.Draft,
            id,
            [.. hashes.Where(e => HashText.Normalize(e.Hash) is { } hash && !have.Contains(hash))]);

        return new DraftHashReplacement(added.Draft, added.Count, removed.Count);
    }

    /// <summary>Keeps hashes on one family: every character outside it loses them; its outfits keep theirs.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="family">The family to keep them on, by any of its characters' internal names.</param>
    /// <param name="hashes">The hashes, in any capitals.</param>
    /// <exception cref="ModOperationException">There is no such character, or its family carries none of the
    /// hashes.</exception>
    public static DraftHashChange KeepHashesOn(PackDraft draft, string family, IReadOnlyCollection<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(hashes);

        var keeper = Require(draft, family);
        var kept = PackValidator.KeptVariants(draft);
        var head = kept.TryGetValue(keeper.InternalName, out var known) ? PackValidator.FamilyOf(known, kept) : keeper.InternalName;
        var targets = hashes.Select(HashText.Normalize).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var entries = (draft.Hashes.Entries ?? []).ToList();

        bool InFamily(string? variant) =>
            kept.TryGetValue(variant ?? string.Empty, out var found) && Same(PackValidator.FamilyOf(found, kept), head);

        bool Targeted(PackHashEntry entry) => HashText.Normalize(entry.Hash) is { } hash && targets.Contains(hash);

        if (!entries.Any(e => Targeted(e) && InFamily(e.Variant)))
        {
            throw new ModOperationException(
                $"'{keeper.DisplayName ?? keeper.InternalName}' does not carry {(targets.Count == 1 ? "that hash" : "those hashes")}, " +
                "so keeping them there would leave nobody with them.");
        }

        var removed = entries.RemoveAll(e => Targeted(e) && !InFamily(e.Variant));

        return new DraftHashChange(removed == 0 ? draft : draft with { Hashes = draft.Hashes with { Entries = entries } }, removed);
    }

    /// <summary>Puts hashes on the pack's ignore list, so the sorter never scores them; characters keep them.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="hashes">The hashes, in any capitals. Ones already listed are skipped.</param>
    /// <exception cref="ModOperationException">One of them is not a hash.</exception>
    public static DraftHashChange IgnoreHashes(PackDraft draft, IReadOnlyCollection<string> hashes)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(hashes);

        var list = (draft.Hashes.IgnoredHashes ?? []).ToList();
        var have = list.Select(HashText.Normalize).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var added = 0;

        foreach (var raw in hashes)
        {
            var hash = HashText.Normalize(raw)
                       ?? throw new ModOperationException($"'{raw}' is not a hash — a hash is 8 or 16 of the characters 0–9 and a–f.");

            if (have.Add(hash))
            {
                list.Add(hash);
                added++;
            }
        }

        return new DraftHashChange(added == 0 ? draft : draft with { Hashes = draft.Hashes with { IgnoredHashes = list } }, added);
    }

    /// <summary>Takes entries off the pack's ignore list, exactly as written there, well-formed or not.</summary>
    public static DraftHashChange UnignoreHashes(PackDraft draft, IReadOnlyCollection<string> entries)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(entries);

        var targets = entries.Select(e => e.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = (draft.Hashes.IgnoredHashes ?? []).ToList();
        var removed = list.RemoveAll(e => targets.Contains(e.Trim()));

        return new DraftHashChange(removed == 0 ? draft : draft with { Hashes = draft.Hashes with { IgnoredHashes = list } }, removed);
    }

    /// <summary>Deletes the hashes filed under an internal name no character has.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="internalName">The name the hashes are filed under.</param>
    /// <exception cref="ModOperationException">A character has that name.</exception>
    public static DraftHashChange RemoveUnclaimedHashes(PackDraft draft, string internalName)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(internalName);

        if (draft.Variants.Any(v => Same(v.InternalName, internalName)))
        {
            throw new ModOperationException(
                $"'{internalName}' is a character; remove hashes from it rather than deleting them all.");
        }

        var entries = (draft.Hashes.Entries ?? []).ToList();
        var removed = entries.RemoveAll(e => Same(e.Variant, internalName));

        return new DraftHashChange(removed == 0 ? draft : draft with { Hashes = draft.Hashes with { Entries = entries } }, removed);
    }
}
