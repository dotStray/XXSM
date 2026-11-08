namespace Xxsm.Packs.Sorting;

public sealed partial class ModSorter
{

    // Tier 1: hash scoring.

    private SortDecision? TryHash(
        SortIndex index,
        ModSignals signals,
        SortRequest request,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches,
        out List<SortCandidate> candidates)
    {
        candidates = [];
        var settings = index.Settings;
        var scores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var matched = new Dictionary<string, SortedSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var hash in extracted)
        {
            var refs = index.Lookup(hash);
            if (refs.Count == 0)
            {
                continue;
            }

            // Each distinct hash counts once per variant, at its best weight there.
            var best = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var reference in refs)
            {
                var weight = settings.Weight(reference.Kind);
                best[reference.VariantId] = Math.Max(best.GetValueOrDefault(reference.VariantId), weight);
            }

            foreach (var (variantId, weight) in best)
            {
                scores[variantId] = scores.GetValueOrDefault(variantId) + weight;
                if (!matched.TryGetValue(variantId, out var hashes))
                {
                    hashes = new SortedSet<string>(StringComparer.Ordinal);
                    matched[variantId] = hashes;
                }

                hashes.Add(hash);
            }
        }

        if (scores.Count == 0)
        {
            return null;
        }

        var familyOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var familyScores = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (variantId, score) in scores)
        {
            var family = index.Game.Find(variantId)?.FamilyId ?? variantId;
            familyOf[variantId] = family;

            // Stage one compares families as wholes, so a base and its outfit are not split.
            familyScores[family] = familyScores.GetValueOrDefault(family) + score;
        }

        candidates = BuildCandidates(index, scores, familyOf, familyScores, matched);

        var rankedFamilies = familyScores
            .OrderByDescending(f => f.Value)
            .ThenBy(f => f.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var (bestFamily, bestScore) = rankedFamilies[0];
        var runnerUpScore = rankedFamilies.Count > 1 ? rankedFamilies[1].Value : 0;

        if (bestScore < settings.MinScore)
        {
            _logger.Debug(
                "Hash evidence for {Root} peaked at {Score}, below the minimum of {MinScore}",
                signals.Root,
                bestScore,
                settings.MinScore);

            return null;
        }

        if (runnerUpScore > 0 && bestScore < runnerUpScore * settings.MarginRatio)
        {
            var tied = rankedFamilies
                .Where(f => f.Value * settings.MarginRatio > bestScore)
                .Select(f => f.Key)
                .ToList();

            return Ambiguous(
                signals,
                extracted,
                prunedMatches,
                candidates,
                $"{string.Join(", ", tied)} scored too closely to tell apart " +
                $"({string.Join(", ", rankedFamilies.Take(tied.Count).Select(f => $"{f.Key} {f.Value}"))}). " +
                "Two unrelated families matching means the mod, the pack or the archive is wrong, " +
                "so nothing is guessed.");
        }

        var confidence = Confidence(bestScore, runnerUpScore);
        var member = ResolveWithinFamily(
            index, bestFamily, scores, matched, NameSources(signals, request));

        var winner = member.Winner;

        // Neither a default fallback nor a name-broken tie identifies the outfit: both are capped.
        if (member.IsFallback || member.ByName)
        {
            confidence = Math.Min(confidence, settings.DefaultVariantConfidenceCeiling);
        }

        var runnerUp = candidates.FirstOrDefault(c => !IdEquals(c.VariantId, winner.InternalName));

        var explanation =
            member.IsFallback
                ? $"{bestFamily} is certain (score {bestScore}), but no outfit had a hash of its own, " +
                  "so this is the family's default variant and a guess."
            : member.ByName
                ? $"{bestFamily} is certain (score {bestScore}), but its members share the hashes that " +
                  $"matched, so the mod's own name picked {winner.InternalName} from within the family."
                : $"{winner.InternalName} matched {EnglishCount.Plural(member.UniqueMatches, "hash", "hashes")} that no " +
                  $"other member of {bestFamily} claims, out of " +
                  $"{(matched.GetValueOrDefault(winner.InternalName)?.Count ?? 0)
                      .ToString(CultureInfo.InvariantCulture)} matched.";

        return Resolved(
            signals,
            winner,
            SortDecidedBy.Hash,
            confidence,
            member.IsFallback,
            member.ByName,
            runnerUp?.VariantId,
            candidates,
            extracted,
            prunedMatches,
            explanation);
    }


    /// <summary>Formats a count with a singular or plural noun, for the explanation.</summary>
    private static List<SortCandidate> BuildCandidates(
        SortIndex index,
        Dictionary<string, int> scores,
        Dictionary<string, string> familyOf,
        Dictionary<string, int> familyScores,
        Dictionary<string, SortedSet<string>> matched)
    {
        var candidates = new List<SortCandidate>(scores.Count);
        foreach (var (variantId, score) in scores)
        {
            var family = familyOf[variantId];
            var hashes = matched.GetValueOrDefault(variantId);
            candidates.Add(new SortCandidate(
                index.Game.Find(variantId)?.InternalName ?? variantId,
                family,
                score,
                familyScores[family],
                hashes is null ? [] : [.. hashes],
                CountFamilyUnique(index, family, variantId, hashes)));
        }

        return
        [
            .. candidates
                .OrderByDescending(c => c.FamilyScore)
                .ThenByDescending(c => c.Score)
                .ThenByDescending(c => c.FamilyUniqueMatches)
                .ThenBy(c => c.VariantId, StringComparer.OrdinalIgnoreCase),
        ];
    }

    /// <summary>Stage two: the family member with the most hashes no sibling claims; on a tie, the default.</summary>
    private static MemberResolution ResolveWithinFamily(
        SortIndex index,
        string familyId,
        Dictionary<string, int> scores,
        Dictionary<string, SortedSet<string>> matched,
        List<string> nameSources)
    {
        var family = index.Game.GetFamily(familyId);
        var scored = family.Where(m => scores.GetValueOrDefault(m.InternalName) > 0).ToList();

        var unique = scored.ToDictionary(
            m => m.InternalName,
            m => CountFamilyUnique(index, familyId, m.InternalName, matched.GetValueOrDefault(m.InternalName)),
            StringComparer.OrdinalIgnoreCase);

        var top = unique.Count == 0 ? 0 : unique.Values.Max();
        var leaders = scored.Where(m => unique[m.InternalName] == top).ToList();

        if (top > 0 && leaders.Count == 1)
        {
            return new MemberResolution(leaders[0], top, false, false);
        }

        // The hashes settled the family but not the member: ask the name, within this family only.
        var byName = MatchNameWithinFamily(leaders.Count > 1 ? leaders : scored, nameSources);
        if (byName is not null)
        {
            return new MemberResolution(byName, unique.GetValueOrDefault(byName.InternalName), false, true);
        }

        var fallback =
            family.FirstOrDefault(m => m.IsDefaultVariant)
            ?? family.FirstOrDefault(m => IdEquals(m.InternalName, familyId))
            ?? scored.OrderByDescending(m => scores[m.InternalName])
                .ThenBy(m => m.InternalName, StringComparer.OrdinalIgnoreCase)
                .First();

        return new MemberResolution(fallback, unique.GetValueOrDefault(fallback.InternalName), true, false);
    }

    /// <summary>The one family member the mod's names point at, or null for none or several.</summary>
    private static MergedVariant? MatchNameWithinFamily(
        List<MergedVariant> members, List<string> nameSources)
    {
        if (members.Count < 2 || nameSources.Count == 0)
        {
            return null;
        }

        var keys = BuildNameKeys(members);

        foreach (var source in nameSources)
        {
            var normalized = SortName.Normalize(source);
            if (normalized.Length > 0 && keys.TryGetValue(normalized, out var exact) && exact.Count == 1)
            {
                return exact[0];
            }
        }

        foreach (var level in new[] { SortName.ChunkLevel, SortName.PartLevel })
        {
            var hits = new List<MergedVariant>();
            foreach (var source in nameSources)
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

                    if (!hits.Any(h => IdEquals(h.InternalName, found[0].InternalName)))
                    {
                        hits.Add(found[0]);
                    }
                }
            }

            if (hits.Count == 1)
            {
                return hits[0];
            }

            if (hits.Count > 1)
            {
                return null;
            }
        }

        return null;
    }

    /// <summary>Which member of a family won stage two, and on what evidence.</summary>
    private readonly record struct MemberResolution(
        MergedVariant Winner, int UniqueMatches, bool IsFallback, bool ByName);

    /// <summary>How many of a variant's matched hashes exactly one member of its family claims.</summary>
    private static int CountFamilyUnique(
        SortIndex index, string familyId, string variantId, SortedSet<string>? matched)
    {
        if (matched is null)
        {
            return 0;
        }

        var count = 0;
        foreach (var hash in matched)
        {
            var claimants = index.Lookup(hash)
                .Where(r => IdEquals(index.Game.Find(r.VariantId)?.FamilyId ?? r.VariantId, familyId))
                .Select(r => r.VariantId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (claimants.Count == 1 && IdEquals(claimants[0], variantId))
            {
                count++;
            }
        }

        return count;
    }
}
