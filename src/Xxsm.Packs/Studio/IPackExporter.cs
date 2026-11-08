namespace Xxsm.Packs.Studio;
/// <summary>Writes a draft out as a pack zip, the one file anyone needs to install it.</summary>
public interface IPackExporter
{
    /// <summary>Exports a draft.</summary>
    /// <param name="draft">The draft. Its pictures are read from its folder.</param>
    /// <param name="outputDirectory">Where to write the zip. Created when missing.</param>
    /// <param name="packVersion">The version to export as, or null for the draft's own.</param>
    /// <param name="overwrite">Whether to replace a file of the same name already there.</param>
    /// <param name="cancellationToken">Cancels the export. Nothing is left behind.</param>
    /// <exception cref="ModOperationException">The draft has blocking problems, the version is invalid, the file
    /// exists and may not be replaced, or the zip could not be written.</exception>
    Task<PackExportResult> ExportAsync(
        PackDraft draft,
        string outputDirectory,
        string? packVersion = null,
        bool overwrite = false,
        CancellationToken cancellationToken = default);
}

