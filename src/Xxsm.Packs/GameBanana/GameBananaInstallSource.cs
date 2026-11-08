using Xxsm.Packs.Pictures;

namespace Xxsm.Packs.GameBanana;

/// <summary>The default <see cref="IGameBananaInstallSource"/>.</summary>
public sealed class GameBananaInstallSource(
    IGameBananaClient client,
    IPictureDownloader pictures,
    IAppSettingsStore settings,
    IAppPaths paths,
    ILogger logger,
    TimeProvider? time = null) : IGameBananaInstallSource
{
    private readonly IAppSettingsStore _settings = settings;
    private readonly ILogger _logger = logger.ForContext<GameBananaInstallSource>();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<GameBananaFetch> FetchAsync(
        GameBananaMod page,
        GameBananaFile? file = null,
        IProgress<GameBananaDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);

        var chosen = page.FileToTake(file);

        // A folder of its own for each fetch, so one's clean-up never deletes another's archive.
        var into = Path.Combine(
            paths.DownloadsDirectory,
            "gamebanana",
            page.ModId.ToString(CultureInfo.InvariantCulture),
            Guid.NewGuid().ToString("n"));

        var download = await client
            .DownloadAsync(chosen, into, page.ModId, progress, cancellationToken)
            .ConfigureAwait(false);

        PreviewImageSource? picture;
        string? pictureError;

        try
        {
            (picture, pictureError) = await TryPictureAsync(page, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // The archive has not been handed over yet, so nothing else would ever remove it.
            new GameBananaFetch(page, chosen, download, ProvenanceOf(page, chosen), null, null, _logger).Dispose();

            throw;
        }

        return new GameBananaFetch(
            page, chosen, download, ProvenanceOf(page, chosen), picture, pictureError, _logger);
    }

    /// <inheritdoc />
    public async Task<PreviewImageSource?> PictureAsync(
        GameBananaMod page, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(page);

        var (picture, _) = await TryPictureAsync(page, cancellationToken).ConfigureAwait(false);

        return picture;
    }

    /// <inheritdoc />
    public ModGameBananaInfo ProvenanceOf(GameBananaMod page, GameBananaFile? file)
    {
        ArgumentNullException.ThrowIfNull(page);

        return new ModGameBananaInfo
        {
            ModId = page.ModId,
            FileId = file?.IdRow,
            FileName = file?.File,
            DateModifiedTs = page.DateModifiedTs,
            LastChecked = _time.GetUtcNow(),
            UpdateAvailable = false,
        };
    }

    /// <summary>The mod's picture, or why there is none. Throws only on cancellation.</summary>
    private async Task<(PreviewImageSource? Picture, string? Error)> TryPictureAsync(
        GameBananaMod page, CancellationToken cancellationToken)
    {
        try
        {
            var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(false);

            if (!settings.GameBanana.DownloadPicturesOrDefault || page.PreviewImageUrl is not { } address)
            {
                return (null, null);
            }

            return (await pictures.DownloadAsync(address, cancellationToken).ConfigureAwait(false), null);
        }
        catch (Exception ex) when (ex is Xxsm.Core.XxsmException or IOException or HttpRequestException
                                       or UnauthorizedAccessException or InvalidDataException or FormatException)
        {
            _logger.Warning(
                ex, "Could not fetch the preview picture for GameBanana mod {ModId}", page.ModId);

            return (null, ex.Message);
        }
    }
}
