namespace Xxsm.Cli.Commands;

internal static partial class PackRegistryCommands
{

    private static void WriteCatalog(PackCatalogResult catalog)
    {
        if (catalog.Entries.Count == 0)
        {
            Console.Out.WriteLine("No Game Packs are installed and none are on offer.");
        }

        foreach (var entry in catalog.Entries)
        {
            var state = entry.ActiveVersion is { Length: > 0 } active
                ? $"installed {active}"
                : "not installed";

            if (entry.Preference.PinnedVersion is { Length: > 0 } pinned)
            {
                state += $", pinned to {pinned}";
            }

            // Held on an older version: say what it is held back from, and how to stop.
            if (entry.NewerThanHeld is { } newer)
            {
                state += $", staying on it though {newer} is newer — xxsm pack pin {entry.GameId} --clear follows updates";
            }

            if (entry.UpdateAvailable && entry.TargetVersion is { } target)
            {
                state += $", {target.PackVersion} available";
            }

            Console.Out.WriteLine($"{entry.GameId}  —  {entry.DisplayName}  ({state})");

            if (entry.Registry is { Length: > 0 } registry)
            {
                Console.Out.WriteLine($"    from {registry}");
            }

            foreach (var version in entry.Versions)
            {
                var marks = new List<string>();

                if (entry.InstalledVersions.Contains(version.PackVersion, StringComparer.OrdinalIgnoreCase))
                {
                    marks.Add(string.Equals(version.PackVersion, entry.ActiveVersion, StringComparison.OrdinalIgnoreCase)
                        ? "active"
                        : "installed");
                }

                if (!version.IsInstallable)
                {
                    marks.Add("cannot be used");
                }

                var suffix = marks.Count > 0 ? $"  [{string.Join(", ", marks)}]" : string.Empty;

                Console.Out.WriteLine($"    {version.PackVersion}{suffix}");

                if (version.RefusalReason is { Length: > 0 } reason)
                {
                    Console.Out.WriteLine($"        {reason}");
                }
            }

            Console.Out.WriteLine();
        }

        if (catalog.Failures.Count == 0)
        {
            return;
        }

        Console.Out.WriteLine("Could not reach:");

        foreach (var failure in catalog.Failures)
        {
            Console.Out.WriteLine($"  {failure.Registry}");
            Console.Out.WriteLine($"      {failure.Message}");
        }

        Console.Out.WriteLine();
        Console.Out.WriteLine("Installed packs still work. This only affects downloading new ones.");
    }

    /// <summary>What's new, in the words the window uses.</summary>
    internal static void WriteChanges(PackChanges changes)
    {
        Console.Out.WriteLine($"What's new in {changes.GameId} {changes.ToVersion} (from {changes.FromVersion})");

        if (changes.IsEmpty)
        {
            Console.Out.WriteLine("  No characters, outfits, names, hashes or portraits changed.");
            return;
        }

        Section("New characters", changes.Added);
        Section("New outfits", changes.AddedOutfits);
        Section("Removed", changes.Removed);
        Section("Renamed", [.. changes.Renamed.Select(r => $"{r.From} → {r.To}")]);
        Section("Hashes for the first time", changes.FirstHashes);
        Section("Hashes changed", [.. changes.HashesChanged.Select(Describe)]);
        Section("New portraits", changes.NewPortraits);
        Section("Changed portraits", changes.ChangedPortraits);

        static string Describe(PackHashChange change) =>
            $"{change.Name} ({string.Join(", ", new[] { change.AddedCount > 0 ? $"{change.AddedCount} added" : null, change.RemovedCount > 0 ? $"{change.RemovedCount} removed" : null }.OfType<string>())})";

        static void Section(string heading, IReadOnlyList<string> names)
        {
            if (names.Count > 0)
            {
                Console.Out.WriteLine($"  {heading} ({names.Count}): {string.Join(", ", names)}");
            }
        }
    }

    private static void WriteOperation(PackOperationResult result)
    {
        Console.Out.WriteLine(result.Message);

        if (result.Directory is { Length: > 0 } directory)
        {
            Console.Out.WriteLine($"    {PathDisplay.Show(directory)}");
        }

        WriteAfterInstall(result);
    }

    /// <summary>What an install changed, withheld from edited characters, and caught up with.</summary>
    internal static void WriteAfterInstall(PackOperationResult result)
    {
        if (result.Changes is { } changes)
        {
            Console.Out.WriteLine();
            WriteChanges(changes);
        }

        if (result.SkippedUpdates.Count > 0)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine("Skipped updates");
            Console.Out.WriteLine(
                "  You have edited these, so the pack's changes were not applied. " +
                "Your versions are untouched.");

            foreach (var skipped in result.SkippedUpdates)
            {
                Console.Out.WriteLine($"  {skipped.InternalName}");

                foreach (var change in skipped.Changes)
                {
                    // Both values: what the user turned down, and what they are keeping.
                    Console.Out.WriteLine(
                        $"      {change.Field}: the pack now says {Quote(change.PackNew)}, " +
                        $"yours stays {Quote(change.UserValue)}");
                }
            }
        }

        if (result.AdoptionCandidates.Count > 0)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine("The pack has caught up with characters you created:");

            foreach (var candidate in result.AdoptionCandidates)
            {
                Console.Out.WriteLine($"  {candidate}");
            }
        }
    }

    private static PackCatalogEntryReport Map(PackCatalogEntry entry) => new(
        entry.GameId,
        entry.DisplayName,
        entry.Registry,
        entry.ActiveVersion,
        entry.Preference.PinnedVersion,
        entry.NewerThanHeld,
        entry.UpdateAvailable,
        [.. entry.Versions.Select(version => new PackCatalogVersionReport(
            version.PackVersion,
            version.Version.PackSchemaVersion,
            CliOutput.Camel(version.Availability.ToString()),
            version.RefusalReason,
            entry.InstalledVersions.Contains(version.PackVersion, StringComparer.OrdinalIgnoreCase),
            string.Equals(version.PackVersion, entry.ActiveVersion, StringComparison.OrdinalIgnoreCase),
            version.Version.SizeBytes,
            version.Version.Changelog))]);

    private static PackOperationReport Map(PackOperationResult result) => new(
        result.GameId,
        CliOutput.Camel(result.Outcome.ToString()),
        result.PackVersion,
        result.PreviousVersion,
        result.Directory,
        result.Message,
        [.. result.SkippedUpdates.Select(Map)],
        result.AdoptionCandidates,
        result.Changes);

    private static SkippedUpdateReport Map(SkippedUpdate skipped) => new(
        skipped.InternalName,
        skipped.DisplayName,
        [.. skipped.Changes.Select(change =>
            new SkippedFieldReport(change.Field, change.PackNew, change.UserValue))]);

    /// <summary>Quotes a value, or says it is unset, so an empty line is never ambiguous.</summary>
    private static string Quote(string? value) =>
        value is { Length: > 0 } ? $"\"{value}\"" : "nothing";
}
