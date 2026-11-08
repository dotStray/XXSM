namespace Xxsm.Packs.Sorting;

public sealed partial class ModSorter
{

    // Tier 2: file-name prefix.

    private static SortDecision? TryFilename(
        SortIndex index,
        ModSignals signals,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches,
        List<SortCandidate> candidates)
    {
        if (signals.AssetNames.Count == 0)
        {
            return null;
        }

        var best = new List<MergedVariant>();
        var bestLength = 0;

        foreach (var variant in index.Game.Variants)
        {
            var prefix = variant.ModFilesName;
            if (string.IsNullOrEmpty(prefix) || prefix.Length < bestLength)
            {
                continue;
            }

            var hit = signals.AssetNames.Any(
                asset => asset.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            if (!hit)
            {
                continue;
            }

            if (prefix.Length > bestLength)
            {
                bestLength = prefix.Length;
                best.Clear();
            }

            best.Add(variant);
        }

        if (best.Count == 0)
        {
            return null;
        }

        if (best.Count > 1)
        {
            return Ambiguous(
                signals,
                extracted,
                prunedMatches,
                candidates,
                $"Asset filenames matched {string.Join(", ", best.Select(v => v.InternalName))} " +
                "equally well, so nothing is guessed.");
        }

        var winner = best[0];
        return Resolved(
            signals,
            winner,
            SortDecidedBy.Filename,
            confidence: 0.6,
            isDefaultVariantFallback: false,
            memberDecidedByName: false,
            runnerUp: null,
            candidates,
            extracted,
            prunedMatches,
            $"No usable hashes, but an asset file starts with '{winner.ModFilesName}'.");
    }

    // Tier 3: name matching.

    /// <summary>Everything about a mod that carries a name: the folder, the archive, then INI sections.</summary>
    private static List<string> NameSources(ModSignals signals, SortRequest request)
    {
        var sources = new List<string>();

        var folder = request.FolderName ?? Path.GetFileName(signals.Root.TrimEnd('/'));
        if (!string.IsNullOrWhiteSpace(folder))
        {
            sources.Add(folder);
        }

        if (!string.IsNullOrWhiteSpace(request.ArchiveName))
        {
            sources.Add(request.ArchiveName);
        }

        sources.AddRange(signals.OverrideSections.Select(s => s.Name));
        return sources;
    }

    private static SortDecision? TryName(
        SortIndex index,
        ModSignals signals,
        SortRequest request,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches,
        List<SortCandidate> candidates)
    {
        var sources = NameSources(signals, request);
        if (sources.Count == 0)
        {
            return null;
        }

        var keys = BuildNameKeys(index.Game.Variants);

        // An exact whole-name match, across every source, before any containment match.
        foreach (var source in sources)
        {
            var normalized = SortName.Normalize(source);
            if (normalized.Length > 0 && keys.TryGetValue(normalized, out var exact) && exact.Count == 1)
            {
                var winner = exact.Single();
                return Resolved(
                    signals,
                    winner,
                    SortDecidedBy.Name,
                    confidence: 0.75,
                    isDefaultVariantFallback: false,
                    memberDecidedByName: false,
                    runnerUp: null,
                    candidates,
                    extracted,
                    prunedMatches,
                    $"'{source}' is exactly {winner.InternalName}'s name.");
            }
        }

        // Whole chunks first, then their camel-case pieces: "JeanCN_v3" is JeanCN, not Jean.
        var hits = new Dictionary<string, (MergedVariant Variant, string Token, string Source)>(
            StringComparer.OrdinalIgnoreCase);

        foreach (var level in new[] { SortName.ChunkLevel, SortName.PartLevel })
        {
            foreach (var source in sources)
            {
                foreach (var token in SortName.Tokenize(source))
                {
                    if (token.Level != level
                        || token.Text.Length < SortName.MinimumTokenLength
                        || !keys.TryGetValue(token.Key, out var found)
                        || found.Count != 1)
                    {
                        continue;
                    }

                    var variant = found.Single();
                    hits[variant.InternalName] = (variant, token.Text, source);
                }
            }

            if (hits.Count > 0)
            {
                break;
            }
        }

        if (hits.Count == 0)
        {
            return null;
        }

        if (hits.Count > 1)
        {
            if (TieBrokenByHashes(hits.Values.Select(hit => hit.Variant), candidates) is { } chosen)
            {
                var others = hits.Keys.Where(name => !IdEquals(name, chosen.Variant.InternalName)).Order(StringComparer.OrdinalIgnoreCase).ToList();

                return Resolved(
                    signals,
                    chosen.Variant,
                    SortDecidedBy.Name,
                    confidence: 0.6,
                    isDefaultVariantFallback: false,
                    memberDecidedByName: false,
                    runnerUp: others[0],
                    candidates,
                    extracted,
                    prunedMatches,
                    $"The name matched {string.Join(", ", hits.Keys.Order(StringComparer.OrdinalIgnoreCase))}; of those, " +
                    $"only {chosen.Variant.InternalName} has hashes in the mod ({chosen.Hashes.ToString(CultureInfo.InvariantCulture)} " +
                    "matched, too few to decide alone), so it is the one.");
            }

            // A wrong confident answer is worse than Others.
            return Ambiguous(
                signals,
                extracted,
                prunedMatches,
                candidates,
                $"The name matched {string.Join(", ", hits.Keys.Order(StringComparer.OrdinalIgnoreCase))} " +
                "and there is no way to choose between them.");
        }

        var (matchedVariant, matchedToken, matchedSource) = hits.Values.Single();
        return Resolved(
            signals,
            matchedVariant,
            SortDecidedBy.Name,
            confidence: 0.65,
            isDefaultVariantFallback: false,
            memberDecidedByName: false,
            runnerUp: null,
            candidates,
            extracted,
            prunedMatches,
            $"'{matchedSource}' contains the whole word '{matchedToken}', which only " +
            $"{matchedVariant.InternalName} answers to.");
    }

    /// <summary>
    /// The one named variant whose family every hash match belongs to, with how many hashes matched it; null when the
    /// hashes match nothing, more than one family, or a family none or several of the names belong to.
    /// </summary>
    private static (MergedVariant Variant, int Hashes)? TieBrokenByHashes(
        IEnumerable<MergedVariant> named, IReadOnlyList<SortCandidate> candidates)
    {
        var families = candidates.Select(candidate => candidate.FamilyId).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

        if (families.Count != 1)
        {
            return null;
        }

        var inFamily = named.Where(variant => IdEquals(variant.FamilyId, families[0])).ToList();

        if (inFamily.Count != 1)
        {
            return null;
        }

        var hashes = candidates.SelectMany(candidate => candidate.MatchedHashes).Distinct(StringComparer.Ordinal).Count();
        return (inFamily[0], hashes);
    }

    /// <summary>Every normalised name a variant answers to; a key more than one claims is never matched.</summary>
    private static Dictionary<string, List<MergedVariant>> BuildNameKeys(
        IEnumerable<MergedVariant> variants)
    {
        var keys = new Dictionary<string, List<MergedVariant>>(StringComparer.Ordinal);

        void Add(string? name, MergedVariant variant)
        {
            var key = SortName.Normalize(name);
            if (key.Length == 0)
            {
                return;
            }

            if (!keys.TryGetValue(key, out var owners))
            {
                owners = [];
                keys[key] = owners;
            }

            if (!owners.Any(o => IdEquals(o.InternalName, variant.InternalName)))
            {
                owners.Add(variant);
            }
        }

        foreach (var variant in variants)
        {
            Add(variant.InternalName, variant);
            Add(variant.DisplayName, variant);
            foreach (var alias in variant.Aliases)
            {
                Add(alias, variant);
            }
        }

        return keys;
    }
}
