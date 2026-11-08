namespace Xxsm.Packs.Merge;

/// <summary>Enumerates the names a character variant answers to.</summary>
internal static class VariantNames
{
    /// <summary>Every name a variant answers to: the internal name, display name, folder name and aliases, in that order.</summary>
    public static IEnumerable<string> All(MergedVariant variant)
    {
        yield return variant.InternalName;
        yield return variant.DisplayName;
        yield return variant.ModFilesName;

        foreach (var alias in variant.Aliases)
        {
            yield return alias;
        }
    }
}
