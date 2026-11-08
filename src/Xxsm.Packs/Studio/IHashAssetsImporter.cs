namespace Xxsm.Packs.Studio;
/// <summary>Imports a model-importer assets repository, the primary way a new game gets its characters.</summary>
public interface IHashAssetsImporter
{
    /// <summary>Reads every <c>hash.json</c> in a folder or an archive and works out what importing does.</summary>
    /// <param name="draft">The draft it would be imported into.</param>
    /// <param name="source">A folder at or above the repository's data folders, or an archive of one; nothing
    /// is unpacked to disk.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">There is nothing at <paramref name="source"/>, or it cannot be
    /// opened as an archive.</exception>
    Task<CharacterImportPlan> PlanAsync(PackDraft draft, string source, CancellationToken cancellationToken = default);

    /// <summary>Applies the rows a person chose. Pure: returns a new draft and writes nothing.</summary>
    /// <param name="draft">The draft to apply it to — normally the one the plan was made against.</param>
    /// <param name="plan">The preview.</param>
    /// <param name="choices">What was decided per row; a row with no choice takes its defaults.</param>
    /// <param name="now">When, for the draft's import history.</param>
    StudioImportOutcome Apply(
        PackDraft draft,
        CharacterImportPlan plan,
        IReadOnlyList<CharacterImportChoice>? choices,
        DateTimeOffset now);
}

