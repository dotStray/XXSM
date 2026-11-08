namespace Xxsm.Packs.GameBanana;
/// <summary>Replaces an installed mod with the newer version on its GameBanana page, when the user asks.</summary>
/// <remarks>The old version goes to the trash whole; the mod's <c>.xxsm</c> folder moves to the new one.</remarks>
public interface IModUpdater
{
    /// <summary>Reads the mod's page, and downloads nothing.</summary>
    /// <param name="modFolder">The mod to update. It must be linked to a GameBanana page.</param>
    /// <param name="cancellationToken">Cancels the look-up.</param>
    /// <exception cref="GameBananaException">The mod is not linked, or the page could not be read.</exception>
    Task<ModUpdateSource> ReadAsync(string modFolder, CancellationToken cancellationToken = default);

    /// <summary>Downloads one of the page's files and compares it with what is installed.</summary>
    /// <param name="source">The page, from <see cref="ReadAsync"/>.</param>
    /// <param name="gameId">The game, for the download list.</param>
    /// <param name="fileId">Which file, or null for the one the mod came from, or the only one.</param>
    /// <param name="downloading">Told about the download when started or reused, before the archive is read, so a screen can show it.</param>
    /// <param name="cancellationToken">Cancels the download.</param>
    /// <returns>The plan, to show and then apply or dispose.</returns>
    /// <exception cref="GameBananaException">No file could be settled on, or the download failed;
    /// <see cref="GameBananaDownloadBlockedException"/> when the site wants a browser.</exception>
    /// <exception cref="ModOperationException">The archive could not be read, or holds no mod.</exception>
    Task<ModUpdatePlan> PlanAsync(
        ModUpdateSource source,
        string? gameId,
        long? fileId = null,
        Action<DownloadJob>? downloading = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads the mod's page, downloads the file, and compares it with what is installed.</summary>
    /// <param name="modFolder">The mod to update. It must be linked to a GameBanana page.</param>
    /// <param name="gameId">The game, for the download list.</param>
    /// <param name="fileId">Which file, or null for the one the mod came from, or the only one.</param>
    /// <param name="downloading">Told about the download when started or reused, before the archive is read, so a screen can show it.</param>
    /// <param name="cancellationToken">Cancels the look-up and the download.</param>
    /// <returns>The plan, to show and then apply or dispose.</returns>
    /// <exception cref="GameBananaException">The mod is not linked, the page could not be read, no file could
    /// be settled on, or the download failed.</exception>
    /// <exception cref="ModOperationException">The archive could not be read, or holds no mod.</exception>
    Task<ModUpdatePlan> PlanAsync(
        string modFolder,
        string? gameId,
        long? fileId = null,
        Action<DownloadJob>? downloading = null,
        CancellationToken cancellationToken = default);

    /// <summary>Replaces the installed version with the planned one.</summary>
    /// <param name="plan">The plan the user confirmed.</param>
    /// <param name="modsDirectory">The Mods folder, for the trash's fallback location.</param>
    /// <param name="cancellationToken">Cancels before anything is moved.</param>
    /// <exception cref="ModOperationException">The mod could not be trashed or replaced; the previous version is
    /// then already back.</exception>
    Task<ModUpdateResult> ApplyAsync(
        ModUpdatePlan plan, string modsDirectory, CancellationToken cancellationToken = default);

    /// <summary>Puts the previous version back, moving the updated one to the trash.</summary>
    /// <exception cref="ModOperationException">The previous version is gone from the trash (nothing moved), or
    /// could not be put back (the updated one is restored first).</exception>
    Task UndoAsync(ModUpdateResult result, string modsDirectory, CancellationToken cancellationToken = default);
}

