namespace Xxsm.Core.Ini;
/// <summary>Reads the key bindings in a mod's INIs and changes them surgically.</summary>
/// <remarks>
/// A binding is any <c>[Key…]</c> section with a <c>key</c> line in an INI 3DMigoto loads. A write refuses if any
/// line it changes is not what it was when read.
/// </remarks>
public interface IKeySwapService
{
    /// <summary>Reads a mod's key bindings.</summary>
    /// <param name="modFolder">The mod folder.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The bindings, and any INI that could not be read.</returns>
    /// <exception cref="ModOperationException">The mod folder does not exist.</exception>
    Task<KeySwapReadResult> ReadAsync(string modFolder, CancellationToken cancellationToken = default);

    /// <summary>Writes changed values back, touching nothing else; all are checked before any is written.</summary>
    /// <param name="modFolder">The mod folder.</param>
    /// <param name="edits">The changes.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <exception cref="ModOperationException">A value is empty or has a line break, a line is given twice, a file or
    /// line is not a binding's, a line changed since it was read, or a file could not be written.</exception>
    /// <exception cref="IniWriteException">A value cannot be stored in the file's own encoding.</exception>
    Task WriteAsync(string modFolder, IReadOnlyList<KeySwapEdit> edits, CancellationToken cancellationToken = default);
}

