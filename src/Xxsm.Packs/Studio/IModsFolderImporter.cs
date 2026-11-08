namespace Xxsm.Packs.Studio;
/// <summary>Imports a populated Mods folder: one character per character folder, with its mods' hashes.</summary>
public interface IModsFolderImporter
{
    /// <summary>Reads every character folder and its mods, and works out what importing them would do.</summary>
    /// <param name="draft">The draft it would be imported into.</param>
    /// <param name="modsDirectory">The Mods folder. Nothing in it is modified.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">The folder does not exist or cannot be listed.</exception>
    Task<CharacterImportPlan> PlanAsync(
        PackDraft draft,
        string modsDirectory,
        CancellationToken cancellationToken = default);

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

