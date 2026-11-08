namespace Xxsm.Packs.Studio;
/// <summary>The publish helper: puts an exported pack where other people can get it.</summary>
public interface IPackPublisher
{
    /// <summary>Adds an exported pack to a registry folder, writing or updating its <c>index.json</c>.</summary>
    /// <param name="draft">The draft the pack was exported from, for the game's name.</param>
    /// <param name="exported">What the export wrote.</param>
    /// <param name="registryDirectory">The registry folder. Created when missing.</param>
    /// <param name="changelog">What changed in this version, or null.</param>
    /// <param name="cancellationToken">Cancels before the index is written.</param>
    /// <exception cref="ModOperationException">The exported zip is gone or has changed, or a file could not be
    /// written.</exception>
    /// <exception cref="PackLoadException">The folder has an <c>index.json</c> XXSM cannot read; it is left
    /// alone.</exception>
    Task<RegistryPublishResult> AddToRegistryAsync(
        PackDraft draft,
        PackExportResult exported,
        string registryDirectory,
        string? changelog = null,
        CancellationToken cancellationToken = default);

    /// <summary>Writes a folder with the pack, a one-pack <c>index.json</c> and a README on offering it.</summary>
    /// <param name="draft">The draft the pack was exported from.</param>
    /// <param name="exported">What the export wrote.</param>
    /// <param name="outputDirectory">Where to create the folder.</param>
    /// <param name="cancellationToken">Cancels the copy.</param>
    /// <exception cref="ModOperationException">The zip is gone or has changed, the folder is not empty, or a file
    /// could not be written.</exception>
    Task<ContributionResult> WriteContributionAsync(
        PackDraft draft,
        PackExportResult exported,
        string outputDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>Installs a draft into this XXSM in one step: export, install as any pack, delete the zip.</summary>
    /// <param name="draft">The draft to install.</param>
    /// <param name="packVersion">The version to install as, or null for the draft's own.</param>
    /// <param name="cancellationToken">Cancels before anything is installed.</param>
    /// <exception cref="ModOperationException">The draft has blocking problems, or the zip could not be
    /// written.</exception>
    /// <exception cref="PackRegistryException">The pack could not be installed.</exception>
    Task<StudioInstallResult> InstallHereAsync(
        PackDraft draft,
        string? packVersion = null,
        CancellationToken cancellationToken = default);
}

