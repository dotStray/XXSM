namespace Xxsm.Core.Profiles;

public sealed partial class ProfileService
{

    /// <inheritdoc />
    public async Task<IReadOnlyList<ProfileContents>> ReadContentsAsync(
        string modsDirectory, ModsInventory? inventory = null, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        var list = await ListAsync(root, cancellationToken).ConfigureAwait(false);
        inventory ??= await repository.ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var mods = inventory.AllMods.ToList();

        return
        [
            .. list.Profiles.Select(profile =>
            {
                var chosen = Match(root, profile.Enabled, mods).Chosen;

                return new ProfileContents(
                    profile,
                    [
                        .. profile.Enabled.Select((entry, index) => new ProfileMember(
                            entry,
                            chosen[index] ?? profile.Enabled.Take(index)
                                .Select((earlier, at) => (earlier, at))
                                .Where(pair => SameEntry(pair.earlier, entry))
                                .Select(pair => chosen[pair.at])
                                .FirstOrDefault(mod => mod is not null))),
                    ]);
            }),
        ];
    }

    /// <inheritdoc />
    public async Task<ProfileEditResult> AddModsAsync(
        string modsDirectory, string profileId, IReadOnlyList<string> modFolders, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modFolders);

        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "changed");

        var inventory = await repository.ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var mods = inventory.AllMods.ToList();
        var already = Match(root, profile.Enabled, mods).Wanted;
        var added = new List<ModProfileEntry>();
        var byFolder = new List<string>();
        var alreadyThere = 0;

        foreach (var folder in modFolders.Distinct(PathComparer.Instance))
        {
            var mod = mods.FirstOrDefault(candidate => PathComparer.AreEqual(candidate.Path, folder))
                      ?? throw new ProfileException($"There is no mod at '{PathDisplay.Show(folder)}' in this Mods folder.");

            if (already.Contains(mod.Path))
            {
                alreadyThere++;
                continue;
            }

            var (entry, recordedByFolder) = await IdentifyAsync(root, mod, cancellationToken).ConfigureAwait(false);
            added.Add(entry with { AddedAt = time.GetUtcNow() });
            already.Add(mod.Path);

            if (recordedByFolder)
            {
                byFolder.Add(mod.Path);
            }
        }

        if (added.Count == 0)
        {
            return new ProfileEditResult(profile, [], byFolder, alreadyThere);
        }

        var updated = profile with
        {
            SchemaVersion = ModProfile.CurrentSchemaVersion,
            UpdatedAt = time.GetUtcNow(),
            Enabled = [.. profile.Enabled, .. added],
        };

        await WriteAsync(root, updated, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Added {Count} mods to profile {Name} ({Id}): {Mods}",
            added.Count,
            profile.Name,
            profile.Id,
            added.Select(entry => entry.Path));

        return new ProfileEditResult(updated, added, byFolder, alreadyThere);
    }

    /// <inheritdoc />
    public async Task<ProfileEditResult> AddEntriesAsync(
        string modsDirectory, string profileId, IReadOnlyList<ModProfileEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "changed");

        var added = entries.Where(entry => !profile.Enabled.Any(existing => SameEntry(existing, entry))).ToList();

        if (added.Count == 0)
        {
            return new ProfileEditResult(profile, [], [], entries.Count);
        }

        var updated = profile with
        {
            SchemaVersion = ModProfile.CurrentSchemaVersion,
            UpdatedAt = time.GetUtcNow(),
            Enabled = [.. profile.Enabled, .. added],
        };

        await WriteAsync(root, updated, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Put {Count} entries back in profile {Name} ({Id}): {Mods}",
            added.Count,
            profile.Name,
            profile.Id,
            added.Select(entry => entry.Path));

        return new ProfileEditResult(updated, added, [], entries.Count - added.Count);
    }

    /// <inheritdoc />
    public async Task<ProfileEditResult> RemoveEntriesAsync(
        string modsDirectory, string profileId, IReadOnlyList<ModProfileEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "changed");

        var removed = profile.Enabled.Where(existing => entries.Any(entry => SameEntry(existing, entry))).ToList();

        if (removed.Count == 0)
        {
            return new ProfileEditResult(profile, [], [], 0);
        }

        var updated = profile with
        {
            SchemaVersion = ModProfile.CurrentSchemaVersion,
            UpdatedAt = time.GetUtcNow(),
            Enabled = [.. profile.Enabled.Where(existing => !removed.Contains(existing))],
        };

        await WriteAsync(root, updated, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Removed {Count} mods from profile {Name} ({Id}): {Mods}",
            removed.Count,
            profile.Name,
            profile.Id,
            removed.Select(entry => entry.Path));

        return new ProfileEditResult(updated, removed, [], 0);
    }

    /// <inheritdoc />
    public async Task<ProfileEditResult> ReplaceEntryAsync(
        string modsDirectory, string profileId, ModProfileEntry entry, string modFolder, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolder);

        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "changed");

        var inventory = await repository.ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var mods = inventory.AllMods.ToList();
        var mod = mods.FirstOrDefault(candidate => PathComparer.AreEqual(candidate.Path, modFolder))
                  ?? throw new ProfileException($"There is no mod at '{PathDisplay.Show(modFolder)}' in this Mods folder.");

        if (Match(root, profile.Enabled, mods).Wanted.Contains(mod.Path))
        {
            throw new ProfileException($"'{profile.Name}' has {mod.DisplayName} already.");
        }

        var (replacement, recordedByFolder) = await IdentifyAsync(root, mod, cancellationToken).ConfigureAwait(false);
        replacement = replacement with { AddedAt = time.GetUtcNow() };

        var updated = await SwapAsync(root, profile, entry, replacement, cancellationToken).ConfigureAwait(false);

        return new ProfileEditResult(updated, [replacement], recordedByFolder ? [mod.Path] : [], 0);
    }

    /// <inheritdoc />
    public async Task<ProfileEditResult> SwapEntryAsync(
        string modsDirectory, string profileId, ModProfileEntry current, ModProfileEntry previous, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(previous);

        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "changed");

        var updated = await SwapAsync(root, profile, current, previous, cancellationToken).ConfigureAwait(false);

        return new ProfileEditResult(updated, [previous], [], 0);
    }

    /// <summary>Writes the profile with one entry in another's place, where it was.</summary>
    private async Task<ModProfile> SwapAsync(
        string root, ModProfile profile, ModProfileEntry old, ModProfileEntry replacement, CancellationToken cancellationToken)
    {
        var index = profile.Enabled.ToList().FindIndex(existing => SameEntry(existing, old));

        if (index < 0)
        {
            throw new ProfileException($"'{profile.Name}' has no entry for {old.Name ?? old.Path} any more.");
        }

        var entries = profile.Enabled.ToList();
        entries[index] = replacement;

        var updated = profile with
        {
            SchemaVersion = ModProfile.CurrentSchemaVersion,
            UpdatedAt = time.GetUtcNow(),
            Enabled = entries,
        };

        await WriteAsync(root, updated, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Replaced {Old} with {New} in profile {Name} ({Id})",
            old.Path,
            replacement.Path,
            profile.Name,
            profile.Id);

        return updated;
    }

    /// <summary>Whether two entries are one: the same id, or both without one and at the same path.</summary>
    private static bool SameEntry(ModProfileEntry a, ModProfileEntry b) =>
        a.Id is { Length: > 0 } || b.Id is { Length: > 0 }
            ? string.Equals(a.Id, b.Id, StringComparison.Ordinal) && PathComparer.AreEqual(a.Path, b.Path)
            : PathComparer.AreEqual(a.Path, b.Path);

    /// <summary>The switched-on copy first, then the first by path, whatever the disk order.</summary>
    private static InstalledMod? Preferred(IEnumerable<InstalledMod> candidates) =>
        candidates
            .OrderByDescending(mod => mod.IsEnabled)
            .ThenBy(mod => mod.Path, StringComparer.Ordinal)
            .FirstOrDefault();
}
