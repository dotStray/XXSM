namespace Xxsm.Packs.GameBanana;
/// <summary>Compares installed mods against their GameBanana pages. Never downloads anything.</summary>
public interface IModUpdateChecker
{
    /// <summary>Asks GameBanana about every linked mod that is due; one failing mod does not stop the rest.</summary>
    /// <param name="modsDirectory">The game's Mods folder.</param>
    /// <param name="force">True to ignore the interval and the cache, though never sooner than
    /// <see cref="ModUpdateChecker.RecheckFloor"/>.</param>
    /// <param name="progress">Told each mod's name as it is asked about.</param>
    /// <param name="cancellationToken">Cancels the run. Whatever was already written stays written.</param>
    /// <exception cref="GameBananaDisabledException">GameBanana support is switched off.</exception>
    /// <exception cref="Xxsm.Core.ModOperationException">The Mods folder could not be read.</exception>
    Task<ModUpdateReport> CheckAsync(
        string modsDirectory,
        bool force = false,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Reads the marks left by previous runs, without the network; works with GameBanana off.</summary>
    Task<IReadOnlyList<ModUpdateStatus>> ReadAsync(
        string modsDirectory, CancellationToken cancellationToken = default);

    /// <summary>Skips the update: clears the mark and accepts the page as it is now, so only a later change marks it again.</summary>
    Task<bool> AcceptAsync(string modFolder, CancellationToken cancellationToken = default);

    /// <summary>Marks a linked mod as having an update without asking GameBanana: a tool to see the mark.</summary>
    /// <param name="modFolder">The mod's own folder. It must already be linked to a page.</param>
    /// <param name="latestVersion">What to show as the newer version, or null for none.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <returns>False when the mod is not linked to a GameBanana page.</returns>
    /// <exception cref="GameBananaDeveloperToolsOffException"><c>gameBanana.developerTools</c> is not switched
    /// on.</exception>
    Task<bool> PretendAsync(
        string modFolder, string? latestVersion, CancellationToken cancellationToken = default);
}

