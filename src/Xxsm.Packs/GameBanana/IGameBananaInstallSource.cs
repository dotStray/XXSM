namespace Xxsm.Packs.GameBanana;
/// <summary>Turns a GameBanana mod page into an archive on disk the ordinary install flow can take.</summary>
public interface IGameBananaInstallSource
{
    /// <summary>Downloads a mod's file, and its preview picture.</summary>
    /// <param name="page">The mod, from <see cref="IGameBananaClient.GetModAsync"/>.</param>
    /// <param name="file">Which file to take, or null when the page has only one.</param>
    /// <param name="progress">Told how far the download has got.</param>
    /// <param name="cancellationToken">Cancels the download and removes the part file.</param>
    /// <returns>The archive and the metadata. Dispose it when the install is finished or abandoned.</returns>
    /// <exception cref="GameBananaDisabledException">GameBanana support is switched off.</exception>
    /// <exception cref="GameBananaDownloadBlockedException">The site wants a browser to fetch it.</exception>
    /// <exception cref="GameBananaException">The mod has no file, is unavailable, or the download
    /// failed.</exception>
    Task<GameBananaFetch> FetchAsync(
        GameBananaMod page,
        GameBananaFile? file = null,
        IProgress<GameBananaDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default);

    /// <summary>Fetches only a mod's preview picture, for a card that has no archive yet.</summary>
    /// <returns>The picture, or null when the mod has none or pictures are switched off.</returns>
    Task<PreviewImageSource?> PictureAsync(GameBananaMod page, CancellationToken cancellationToken = default);

    /// <summary>The <c>gameBanana</c> block recording where an install came from.</summary>
    /// <param name="page">The mod.</param>
    /// <param name="file">The file that was taken, or null when none was.</param>
    ModGameBananaInfo ProvenanceOf(GameBananaMod page, GameBananaFile? file);
}

