namespace Xxsm.Packs.Installation;
/// <summary>The mod install flow: read a source, propose where each mod goes, copy the confirmed ones.</summary>
public interface IModInstaller
{
    /// <summary>Reads a folder or an archive and proposes what to do with it.</summary>
    /// <param name="source">A mod folder, a folder of mods, or an archive.</param>
    /// <param name="data">The merged game data, for the sorter's proposals.</param>
    /// <param name="modsDirectory">The Mods folder everything would be installed under.</param>
    /// <param name="targetVariantId">A character the user already chose; overrides the sorter for every
    /// candidate.</param>
    /// <param name="settings">Sorting thresholds. Defaults to <see cref="SortSettings.Default"/>.</param>
    /// <param name="cancellationToken">Cancels the read. A cancelled plan leaves nothing behind.</param>
    /// <returns>What was found. Dispose it when the install is done or abandoned.</returns>
    /// <exception cref="Xxsm.Core.ModOperationException">The source does not exist, or an archive could not be
    /// unpacked.</exception>
    Task<InstallPlan> PlanAsync(
        string source,
        Merge.GameData data,
        string modsDirectory,
        string? targetVariantId = null,
        SortSettings? settings = null,
        CancellationToken cancellationToken = default);

    /// <summary>Copies the confirmed mods into the Mods folder; one failure does not stop the rest.</summary>
    /// <param name="plan">The plan the choices came from.</param>
    /// <param name="choices">The candidates to install, with any per-row override of target or name.</param>
    /// <param name="data">The merged game data, for resolving a chosen variant to its folder.</param>
    /// <param name="switching">Whether the mods arrive switched on or off.</param>
    /// <param name="cancellationToken">Cancels between mods. Mods already installed stay installed.</param>
    /// <exception cref="Xxsm.Core.ModOperationException"><see cref="InstallSwitching.OnlyThis"/> with other than one
    /// mod, or with one going to <c>Others</c>.</exception>
    Task<InstallResult> ApplyAsync(
        InstallPlan plan,
        IReadOnlyList<InstallChoice> choices,
        Merge.GameData data,
        InstallSwitching switching = InstallSwitching.AsItIs,
        CancellationToken cancellationToken = default);

    /// <summary>Whether <see cref="InstallSwitching.OnlyThis"/> makes sense: one mod, going to a character.</summary>
    /// <param name="choices">The mods about to be installed.</param>
    /// <param name="data">The merged game data.</param>
    bool CanSwitchOnlyThis(IReadOnlyList<InstallChoice> choices, Merge.GameData data);
}

