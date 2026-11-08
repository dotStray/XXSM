namespace Xxsm.Core.Ini;
/// <summary>Compares a mod's INIs with the copies kept before XXSM first changed them, and puts them back.</summary>
/// <remarks>
/// The copies are at <c>.xxsm/originals/name.ini.original</c>. A revert first puts a copy of each INI as it is into the
/// trash, so what it replaces can always be found again; an undo writes the replaced contents back.
/// </remarks>
public interface IIniOriginalsService
{
    /// <summary>What differs from the kept originals in one mod.</summary>
    /// <param name="modFolder">The mod folder.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">The mod folder does not exist.</exception>
    Task<ModIniChanges> ReadAsync(string modFolder, CancellationToken cancellationToken = default);

    /// <summary>Every mod in the Mods folder with an INI that differs from its kept original, in the scan's order.</summary>
    /// <param name="modsDirectory">The Mods folder.</param>
    /// <param name="cancellationToken">Cancels the scan.</param>
    /// <exception cref="ModOperationException">The Mods folder could not be read.</exception>
    Task<IReadOnlyList<ChangedMod>> FindAsync(string modsDirectory, CancellationToken cancellationToken = default);

    /// <summary>Puts back the author's defaults, keys or whole INIs; a copy of each INI it replaces goes to the trash first.</summary>
    /// <param name="modFolder">The mod folder.</param>
    /// <param name="scope">How much to put back.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <returns>What was written, for <see cref="UndoAsync"/>; empty when nothing differed.</returns>
    /// <exception cref="ModOperationException">The mod folder does not exist, an INI could not be read, copied to the
    /// trash or written; any INI already written is then put back as it was.</exception>
    Task<IniRewrite> RevertAsync(string modFolder, IniRevertScope scope, CancellationToken cancellationToken = default);

    /// <summary>Makes the values the game saved for the mod's settings their defaults.</summary>
    /// <param name="modFolder">The mod folder.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <returns>What was written, for <see cref="UndoAsync"/>; empty when every default already matched.</returns>
    /// <exception cref="ModOperationException">The mod folder does not exist, or an INI could not be written.</exception>
    Task<IniRewrite> UseInGameDefaultsAsync(string modFolder, CancellationToken cancellationToken = default);

    /// <summary>Writes back what a rewrite replaced. Refuses, changing nothing, if an INI changed since.</summary>
    /// <param name="rewrite">What <see cref="RevertAsync"/> or <see cref="UseInGameDefaultsAsync"/> returned.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <exception cref="ModOperationException">An INI is gone or changed since, or could not be written.</exception>
    Task UndoAsync(IniRewrite rewrite, CancellationToken cancellationToken = default);

    /// <summary>Makes the same key and default changes in a new version of a mod that the old version had.</summary>
    /// <param name="fromModFolder">The old version, with its kept originals.</param>
    /// <param name="toModFolder">The new version. Its own originals are kept before its first change.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <returns>What was carried, what clashed with the new author's values, and what was not there to carry to.</returns>
    /// <exception cref="ModOperationException">Either folder does not exist, or an INI could not be written.</exception>
    Task<IniCarryReport> CarryAsync(string fromModFolder, string toModFolder, CancellationToken cancellationToken = default);

    /// <summary>What <see cref="CarryAsync"/> would do, writing nothing.</summary>
    /// <param name="fromModFolder">The old version, with its kept originals.</param>
    /// <param name="toModFolder">The new version, read only.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">Either folder does not exist.</exception>
    Task<IniCarryReport> PreviewCarryAsync(string fromModFolder, string toModFolder, CancellationToken cancellationToken = default);
}

