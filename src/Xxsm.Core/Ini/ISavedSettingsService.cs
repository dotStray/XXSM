namespace Xxsm.Core.Ini;
/// <summary>Reads the settings a mod keeps between game sessions, and writes new defaults for them.</summary>
/// <remarks>
/// The game saves each one in the <c>d3dx_user.ini</c> beside its <c>d3dx.ini</c>, under the INI's path or its
/// <c>namespace</c>. A write changes only the default on each declaration line and refuses if one changed since it
/// was read.
/// </remarks>
public interface ISavedSettingsService
{
    /// <summary>Reads a mod's saved settings with their defaults, the game's values and the original defaults.</summary>
    /// <param name="modFolder">The mod folder. A disabled one is read as it is saved when enabled.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">The mod folder does not exist.</exception>
    Task<SavedSettingsReadResult> ReadAsync(string modFolder, CancellationToken cancellationToken = default);

    /// <summary>Writes new defaults, touching nothing else; all are checked before any is written.</summary>
    /// <param name="modFolder">The mod folder.</param>
    /// <param name="edits">The new defaults.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <exception cref="ModOperationException">A value is not a number, a line is given twice, a file or line is not
    /// a saved setting's, a default changed since it was read, or a file could not be written.</exception>
    /// <exception cref="IniWriteException">A value cannot be stored in the file's own encoding.</exception>
    Task WriteAsync(string modFolder, IReadOnlyList<SavedSettingEdit> edits, CancellationToken cancellationToken = default);
}

