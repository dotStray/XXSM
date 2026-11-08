namespace Xxsm.Packs.Importing;
/// <summary>Brings in what JASM or XX-Mod-Manager knew about a Mods folder's mods.</summary>
/// <remarks>Writes only each mod's <c>.xxsm/mod.json</c>, and only fills fields XXSM has nothing in.</remarks>
public interface IModImporter
{
    /// <summary>Finds every mod with another manager's details and works out what bringing them in changes.</summary>
    /// <param name="modsDirectory">The Mods folder, searched a few levels deep.</param>
    /// <param name="data">The merged pack and overlay, which says what each character tag means.</param>
    /// <param name="characterChoices">The user's answers for tags that name no known character: tag to internal
    /// name, ignoring case.</param>
    /// <param name="compareHashes">Whether to read each tagged mod's hashes to find disagreements. Slower.</param>
    /// <param name="cancellationToken">Cancels the search.</param>
    /// <exception cref="ModOperationException">The Mods folder does not exist.</exception>
    Task<ModImportPlan> PlanAsync(
        string modsDirectory,
        GameData data,
        IReadOnlyDictionary<string, string>? characterChoices = null,
        bool compareHashes = true,
        CancellationToken cancellationToken = default);

    /// <summary>Writes the details the rows bring in.</summary>
    /// <param name="rows">Rows from a plan. A row with nothing to fill, or a problem, is counted and skipped.</param>
    /// <param name="cancellationToken">Cancels between mods; what was written stays written.</param>
    Task<ModImportResult> ApplyAsync(IReadOnlyList<ModImportRow> rows, CancellationToken cancellationToken = default);
}

