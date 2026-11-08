namespace Xxsm.Packs.GameBanana;
/// <summary>Everything needed to install one GameBanana mod, with the archive on disk; disposing removes it.</summary>
public sealed class GameBananaFetch : IDisposable
{
    private bool _disposed;

    internal GameBananaFetch(
        GameBananaMod mod,
        GameBananaFile file,
        GameBananaDownloadedFile download,
        ModGameBananaInfo provenance,
        PreviewImageSource? picture,
        string? pictureError,
        ILogger logger)
    {
        Mod = mod;
        File = file;
        Download = download;
        Provenance = provenance;
        Picture = picture;
        PictureError = pictureError;
        Logger = logger;
    }

    /// <summary>What the mod's page said.</summary>
    public GameBananaMod Mod { get; }

    /// <summary>Which of its files was downloaded.</summary>
    public GameBananaFile File { get; }

    /// <summary>Where the archive landed, and whether its checksum matched.</summary>
    public GameBananaDownloadedFile Download { get; }

    /// <summary>The <c>gameBanana</c> block to write into the installed mod's metadata.</summary>
    public ModGameBananaInfo Provenance { get; }

    /// <summary>The preview picture, when one was fetched.</summary>
    public PreviewImageSource? Picture { get; }

    /// <summary>Why the preview picture was not fetched, or null.</summary>
    public string? PictureError { get; }

    /// <summary>The archive to hand to the installer.</summary>
    public string ArchivePath => Download.Path;

    private ILogger Logger { get; }

    /// <summary>Removes a fetch's own folder once it is empty; anything else is left alone.</summary>
    /// <param name="folder">The folder the archive was in.</param>
    /// <param name="logger">Where a failure is noted.</param>
    internal static void RemoveEmptyFolder(string? folder, ILogger logger)
    {
        if (folder is null
            || Path.GetFileName(folder) is not { Length: 32 } name
            || !name.All(char.IsAsciiHexDigitLower))
        {
            return;
        }

        try
        {
            if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.Debug(ex, "Could not remove the empty download folder {Folder}", folder);
        }
    }

    /// <summary>Removes the downloaded archive, and its folder once empty.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            if (System.IO.File.Exists(Download.Path))
            {
                System.IO.File.Delete(Download.Path);
            }

            RemoveEmptyFolder(Path.GetDirectoryName(Download.Path), Logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not ITrashService on purpose: XXSM's own download in its own cache, not user content.
            Logger.Debug(ex, "Could not remove the downloaded archive {Path}", Download.Path);
        }
    }
}

