namespace Xxsm.Packs.Downloads;
/// <summary>Reads and writes the download list; every write reads the file again and merges by id.</summary>
public interface IDownloadStore
{
    /// <summary>Where the list lives.</summary>
    string Path { get; }

    /// <summary>Reads the list.</summary>
    /// <returns>Every entry, newest first. Empty when there is no file yet.</returns>
    /// <exception cref="ModOperationException">The file exists and could not be read.</exception>
    Task<IReadOnlyList<DownloadRecord>> ReadAsync(CancellationToken cancellationToken = default);

    /// <summary>Adds or replaces entries, keeping everything else the file already holds.</summary>
    /// <param name="records">The entries to write.</param>
    /// <param name="keep">How many entries to keep altogether, newest first.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <exception cref="ModOperationException">The list could not be written.</exception>
    Task<IReadOnlyList<DownloadRecord>> SaveAsync(
        IReadOnlyList<DownloadRecord> records, int keep, CancellationToken cancellationToken = default);

    /// <summary>Removes entries by id.</summary>
    /// <returns>The list as it now stands, newest first.</returns>
    /// <exception cref="ModOperationException">The list could not be written.</exception>
    Task<IReadOnlyList<DownloadRecord>> RemoveAsync(
        IReadOnlyCollection<string> ids, CancellationToken cancellationToken = default);
}

