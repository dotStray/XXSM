namespace Xxsm.Core.Mods;
/// <summary>Copies a Mods folder's mods into a new folder of their own; the Mods folder is not changed.</summary>
public interface IModExporter
{
    /// <summary>Works out what an export would copy. Changes nothing.</summary>
    /// <param name="modsDirectory">The Mods folder.</param>
    /// <param name="options">What to copy.</param>
    /// <param name="cancellationToken">Cancels the scan.</param>
    /// <returns>The mods, and how many files and bytes they come to.</returns>
    /// <exception cref="ModOperationException">The Mods folder could not be read.</exception>
    Task<ModExportPlan> PlanAsync(string modsDirectory, ModExportOptions options, CancellationToken cancellationToken = default);

    /// <summary>Copies the planned mods into a new folder inside the one given.</summary>
    /// <param name="plan">A plan from <see cref="PlanAsync"/>.</param>
    /// <param name="destinationParent">The folder to make the export in. Must exist, outside the Mods folder.</param>
    /// <param name="progress">Told after each file. Optional.</param>
    /// <param name="cancellationToken">Cancels between files, removing the half-made folder.</param>
    /// <returns>Where the copy is, and what it holds.</returns>
    /// <exception cref="ModOperationException">The destination is missing or inside Mods, or a copy failed; with the
    /// system's words. A failed export removes its half-made folder.</exception>
    Task<ModExportResult> ExportAsync(
        ModExportPlan plan,
        string destinationParent,
        IProgress<ModExportProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

