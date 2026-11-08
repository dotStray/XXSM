namespace Xxsm.Packs.Sorting;

/// <summary>The default <see cref="IModSorter"/>: manual filing, hashes, file names, names, else Others.</summary>
/// <remarks>The first tier with a result wins; an ambiguous hash result stops the chain.</remarks>
public sealed partial class ModSorter(ILogger logger) : IModSorter
{
    private readonly ILogger _logger = logger.ForContext<ModSorter>();

    /// <inheritdoc />
    public SortDecision Sort(SortIndex index, ModSignals signals, SortRequest request = default)
    {
        ArgumentNullException.ThrowIfNull(index);
        ArgumentNullException.ThrowIfNull(signals);

        var extracted = signals.Hashes;
        var prunedMatches = extracted
            .Select(index.PruningOf)
            .OfType<PrunedHash>()
            .OrderBy(p => p.Hash, StringComparer.Ordinal)
            .ToList();

        // Weak evidence is carried through, so a mod in Others still offers "did you mean" candidates.
        var decision =
            TryManual(index, signals, request, extracted, prunedMatches)
            ?? TryHash(index, signals, request, extracted, prunedMatches, out var candidates)
            ?? TryFilename(index, signals, extracted, prunedMatches, candidates)
            ?? TryName(index, signals, request, extracted, prunedMatches, candidates)
            ?? Unsorted(
                signals,
                extracted,
                prunedMatches,
                candidates,
                candidates.Count > 0
                    ? "Some hashes matched, but not strongly enough to name a character."
                    : "Nothing in the mod identified a variant.");

        _logger.Debug(
            "Sorted {Root} to {Variant} by {DecidedBy} at {Confidence:F2}",
            signals.Root,
            decision.VariantId ?? "Others",
            decision.DecidedBy,
            decision.Confidence);

        return decision;
    }

    // Tier 0: a person already decided.

    private static SortDecision? TryManual(
        SortIndex index,
        ModSignals signals,
        SortRequest request,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches)
    {
        if (string.IsNullOrWhiteSpace(request.VariantOverride))
        {
            return null;
        }

        var variant = index.Game.Find(request.VariantOverride);

        // Others is a place a person can file a mod in too.
        if (variant is null &&
            PathComparer.AreNamesEqual(request.VariantOverride, ModsFolderLayout.UnsortedFolderName))
        {
            var others = Unsorted(
                signals,
                extracted,
                prunedMatches,
                [],
                $"Filed by hand in {ModsFolderLayout.UnsortedFolderName}; auto-sort does not override a person.");

            return others with { DecidedBy = SortDecidedBy.Manual, Confidence = 1.0 };
        }

        if (variant is null)
        {
            // The override names a variant this pack no longer has: fall through, and say so.
            return null;
        }

        return Resolved(
            signals,
            variant,
            SortDecidedBy.Manual,
            confidence: 1.0,
            isDefaultVariantFallback: false,
            memberDecidedByName: false,
            runnerUp: null,
            candidates: [],
            extracted,
            prunedMatches,
            $"Filed by hand to {variant.InternalName}; auto-sort does not override a person.");
    }

    // Building the record.

    private static SortDecision Resolved(
        ModSignals signals,
        MergedVariant variant,
        SortDecidedBy decidedBy,
        double confidence,
        bool isDefaultVariantFallback,
        bool memberDecidedByName,
        string? runnerUp,
        IReadOnlyList<SortCandidate> candidates,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches,
        string explanation) => new()
        {
            Root = signals.Root,
            VariantId = variant.InternalName,
            FamilyId = variant.FamilyId,
            DecidedBy = decidedBy,
            Confidence = Math.Round(confidence, 4, MidpointRounding.AwayFromZero),
            IsAmbiguous = false,
            IsDefaultVariantFallback = isDefaultVariantFallback,
            MemberDecidedByName = memberDecidedByName,
            MatchedVariantHasNoHashes = !variant.HasHashes,
            RunnerUpVariantId = runnerUp,
            Candidates = candidates,
            ExtractedHashes = extracted,
            PrunedMatches = prunedMatches,
            Explanation = variant.HasHashes
                ? explanation
                : explanation + $" {variant.InternalName} has no hashes yet, so only its name could find it.",
        };

    private static SortDecision Ambiguous(
        ModSignals signals,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches,
        IReadOnlyList<SortCandidate> candidates,
        string explanation) => new()
        {
            Root = signals.Root,
            VariantId = null,
            FamilyId = null,
            DecidedBy = SortDecidedBy.Unsorted,
            Confidence = 0,
            IsAmbiguous = true,
            IsDefaultVariantFallback = false,
            MemberDecidedByName = false,
            MatchedVariantHasNoHashes = false,
            RunnerUpVariantId = null,
            Candidates = candidates,
            ExtractedHashes = extracted,
            PrunedMatches = prunedMatches,
            Explanation = explanation,
        };

    private static SortDecision Unsorted(
        ModSignals signals,
        IReadOnlyList<string> extracted,
        List<PrunedHash> prunedMatches,
        IReadOnlyList<SortCandidate> candidates,
        string explanation) => new()
        {
            Root = signals.Root,
            VariantId = null,
            FamilyId = null,
            DecidedBy = SortDecidedBy.Unsorted,
            Confidence = 0,
            IsAmbiguous = false,
            IsDefaultVariantFallback = false,
            MemberDecidedByName = false,
            MatchedVariantHasNoHashes = false,
            RunnerUpVariantId = null,
            Candidates = candidates,
            ExtractedHashes = extracted,
            PrunedMatches = prunedMatches,
            Explanation = prunedMatches.Count > 0
                ? explanation + (prunedMatches.Count == 1
                    ? " Its one hash is shared too widely to identify anything."
                    : $" {prunedMatches.Count} of its hashes are shared too widely to identify anything.")
                : explanation,
        };

    private static double Confidence(int score, int runnerUp)
    {
        var total = score + runnerUp;
        var raw = total == 0 ? 1.0 : (double)score / total;
        return Math.Clamp(raw, 0.5, 1.0);
    }

    /// <summary>Compares two variant ids ignoring case; ids, not paths, so not <c>PathComparer</c>.</summary>
    private static bool IdEquals(string? left, string? right) =>
        string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
}
