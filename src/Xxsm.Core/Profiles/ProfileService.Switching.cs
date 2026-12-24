namespace Xxsm.Core.Profiles;

public sealed partial class ProfileService
{

    /// <inheritdoc />
    public async Task<ProfileApplyPlan> PlanApplyAsync(
        string modsDirectory, string profileId, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        var profile = await FindAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var inventory = await repository.ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var mods = inventory.AllMods.ToList();
        var (_, wanted, missing, copies) = Match(root, profile.Enabled, mods);

        var switches = mods
            .Where(mod => wanted.Contains(mod.Path) != mod.IsEnabled)
            .OrderBy(mod => mod.Path, StringComparer.Ordinal)
            .Select(mod => new ProfileSwitch(mod, wanted.Contains(mod.Path)))
            .ToList();

        return new ProfileApplyPlan
        {
            ModsDirectory = root,
            Profile = profile,
            Switches = switches,
            Missing = missing,
            Copies = copies,
            UnchangedCount = mods.Count - switches.Count,
        };
    }

    private sealed record MatchIndex(Dictionary<string, List<InstalledMod>> ById, Dictionary<string, List<InstalledMod>> ByPath);

    private static MatchIndex IndexMods(string root, IReadOnlyList<InstalledMod> mods)
    {
        var byId = mods
            .Where(mod => mod.Config?.Id is { Length: > 0 })
            .GroupBy(mod => mod.Config!.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        var byPath = mods
            .GroupBy(mod => IdentityPath(root, mod), PathComparer.Instance)
            .ToDictionary(group => group.Key, group => group.ToList(), PathComparer.Instance);
        return new MatchIndex(byId, byPath);
    }

    /// <summary>Which mod each entry means: by id, then by path; among copies, the one at its path first.</summary>
    /// <returns>Each entry's mod or null, the mods wanted on, the entries naming nothing, and those with
    /// copies.</returns>
    private static (InstalledMod?[] Chosen, HashSet<string> Wanted, List<ModProfileEntry> Missing, List<ProfileCopy> Copies) Match(
        string root, IReadOnlyList<ModProfileEntry> entries, IReadOnlyList<InstalledMod> mods, MatchIndex? shared = null)
    {
        var (byId, byPath) = shared ?? IndexMods(root, mods);

        // Exact on purpose: ext4 keeps Klee/Red and klee/Red apart, and wanting one must not keep the other on.
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        var missing = new List<ModProfileEntry>();
        var copies = new List<ProfileCopy>();

        var candidatesOf = entries
            .Select(entry =>
                entry.Id is { Length: > 0 } id && byId.TryGetValue(id, out var withId) ? withId
                : byPath.TryGetValue(entry.Path, out var atPath) ? atPath
                : [])
            .ToList();

        // The switched-on copy first: choosing X and DISABLED_X the other way round plans two clashing renames.
        var chosenOf = new InstalledMod?[entries.Count];

        // Entries still at their recorded path first, so a moved copy cannot take another entry's mod.
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            chosenOf[index] = Preferred(candidatesOf[index]
                .Where(mod => !wanted.Contains(mod.Path) &&
                              PathComparer.AreEqual(IdentityPath(root, mod), entry.Path)));

            if (chosenOf[index] is { } chosen)
            {
                wanted.Add(chosen.Path);
            }
        }

        for (var index = 0; index < entries.Count; index++)
        {
            if (chosenOf[index] is not null)
            {
                continue;
            }

            var entry = entries[index];
            var candidates = candidatesOf[index];

            if (candidates.Count == 0)
            {
                missing.Add(entry);
                continue;
            }

            if (Preferred(candidates.Where(mod => !wanted.Contains(mod.Path))) is not { } chosen)
            {
                continue;
            }

            wanted.Add(chosen.Path);
            chosenOf[index] = chosen;

            if (candidates.Count > 1)
            {
                copies.Add(new ProfileCopy(entry, chosen, [.. candidates.Where(mod => !ReferenceEquals(mod, chosen))]));
            }
        }

        return (chosenOf, wanted, missing, copies);
    }

    /// <inheritdoc />
    public Task<ModSwitchRunResult> ApplyAsync(ProfileApplyPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);

        return switcher.ApplyAsync(
            plan.ModsDirectory,
            [.. plan.Switches.Select(change => new ModSwitch(change.Mod.Path, change.Enable))],
            plan.IsAllOff ? ModSwitchSource.AllOff : ModSwitchSource.Profile,
            plan.IsAllOff ? null : plan.Profile.Name,
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<ProfileApplyPlan> PlanAllOffAsync(string modsDirectory, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        var inventory = await repository.ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var mods = inventory.AllMods.ToList();

        var switches = mods
            .Where(mod => mod.IsEnabled)
            .OrderBy(mod => mod.Path, StringComparer.Ordinal)
            .Select(mod => new ProfileSwitch(mod, false))
            .ToList();

        return new ProfileApplyPlan
        {
            ModsDirectory = root,
            Profile = new ModProfile(),
            Switches = switches,
            Missing = [],
            Copies = [],
            UnchangedCount = mods.Count - switches.Count,
            IsAllOff = true,
        };
    }

    private async Task<(IReadOnlyList<ModProfileEntry> Entries, IReadOnlyList<string> ByFolder)> CaptureAsync(
        string root, CancellationToken cancellationToken)
    {
        var inventory = await repository.ScanAsync(root, cancellationToken).ConfigureAwait(false);
        var entries = new List<ModProfileEntry>();
        var byFolder = new List<string>();

        foreach (var mod in inventory.AllMods.Where(mod => mod.IsEnabled).OrderBy(mod => mod.Path, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (entry, recordedByFolder) = await IdentifyAsync(root, mod, cancellationToken).ConfigureAwait(false);
            entries.Add(entry);

            if (recordedByFolder)
            {
                byFolder.Add(mod.Path);
            }
        }

        return (entries, byFolder);
    }

    /// <summary>A profile entry for a mod, giving the mod an id first if it has none.</summary>
    private async Task<(ModProfileEntry Entry, bool RecordedByFolder)> IdentifyAsync(
        string root, InstalledMod mod, CancellationToken cancellationToken)
    {
        var id = mod.Config?.Id is { Length: > 0 } known ? known : null;

        if (id is null && mod.ConfigError is null)
        {
            try
            {
                // Minting the id writes the mod's .xxsm/mod.json, so a rename or move keeps it in the profile.
                id = (await configs.UpdateAsync(mod.Path, config => config, cancellationToken)
                    .ConfigureAwait(false)).Id;
            }
            catch (ModOperationException ex)
            {
                _logger.Warning(ex, "Could not give {Mod} an id; the profile records its folder", mod.Path);
            }
        }

        var entry = new ModProfileEntry
        {
            Id = id,
            Path = IdentityPath(root, mod),
            Name = mod.DisplayName,
        };

        return (entry, id is null);
    }

    /// <summary>A mod's path relative to the Mods folder, without its disabled prefix.</summary>
    private static string IdentityPath(string root, InstalledMod mod)
    {
        var parent = Path.GetDirectoryName(mod.Path) ?? root;
        var enabledPath = Path.Combine(parent, mod.Name);

        return PathComparer.TryGetRelativePath(root, enabledPath) ?? PathComparer.Normalize(enabledPath);
    }
}
