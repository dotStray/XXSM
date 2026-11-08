namespace Xxsm.Packs.Studio;

public sealed partial class StudioDraftStore
{

    /// <inheritdoc />
    public async Task<string> StoreImageAsync(
        string gameId,
        string name,
        string sourceFile,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceFile);

        if (!PackDrafts.IsValidId(name))
        {
            throw new ModOperationException(
                $"'{name}' cannot name a picture — only letters, digits, underscores and hyphens are allowed.",
                sourceFile);
        }

        var extension = Path.GetExtension(sourceFile).ToLowerInvariant();

        if (!ImageExtensions.Contains(extension, StringComparer.Ordinal))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(sourceFile)}' is not a picture a pack can carry. Use a PNG, JPEG or WebP file.",
                sourceFile);
        }

        if (!PathComparer.TryResolveExisting(sourceFile, out var source) || !File.Exists(source))
        {
            throw new ModOperationException($"There is no file at '{PathDisplay.Show(sourceFile)}'.", sourceFile);
        }

        var images = Path.Combine(GetDraftDirectory(gameId), PackSchema.ImagesDirectory);
        var wanted = Path.Combine(images, name + extension);
        var target = PathComparer.TryResolveExisting(wanted, out var existing) ? existing : wanted;

        try
        {
            Directory.CreateDirectory(images);

            await using var input = File.OpenRead(source);
            await AtomicFile.WriteAsync(target, input.CopyToAsync, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not copy '{PathDisplay.Show(source)}' into the draft for '{gameId}': {ex.Message}",
                target,
                ex);
        }

        _logger.Information(
            "Copied picture {Source} into Studio draft {GameId} as {Target}", source, gameId, target);

        return PackSchema.ImagesDirectory + "/" + Path.GetFileName(target);
    }

    /// <inheritdoc />
    public async Task<string> StoreImageAsync(
        string gameId,
        string name,
        PreviewImageSource image,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (!PackDrafts.IsValidId(name))
        {
            throw new ModOperationException(
                $"'{name}' cannot name a picture — only letters, digits, underscores and hyphens are allowed.",
                image.FilePath);
        }

        var extension = image.Extension == ".jpeg" ? ".jpg" : image.Extension;

        if (!ImageExtensions.Contains(extension, StringComparer.Ordinal))
        {
            throw new ModOperationException(
                $"'{image.FilePath ?? image.Extension}' is not a picture a pack can carry. Use a PNG, JPEG or WebP file.",
                image.FilePath);
        }

        var bytes = await image.ReadAsync(cancellationToken).ConfigureAwait(false);
        var images = Path.Combine(GetDraftDirectory(gameId), PackSchema.ImagesDirectory);
        string target;

        try
        {
            target = await AtomicFile.WriteNewAsync(images, name, extension, bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not put the picture into the draft for '{gameId}': {ex.Message}",
                images,
                ex);
        }

        _logger.Information(
            "Stored picture {Source} in Studio draft {GameId} as {Target}",
            image.FilePath ?? "(pasted image)",
            gameId,
            target);

        return PackSchema.ImagesDirectory + "/" + Path.GetFileName(target);
    }

    /// <inheritdoc />
    public long? GetImageSize(string gameId, string relativePath) =>
        ResolveImage(gameId, relativePath) is { } found ? new FileInfo(found).Length : null;

    /// <inheritdoc />
    public string? GetImageVersion(string gameId, string relativePath)
    {
        if (ResolveImage(gameId, relativePath) is not { } found)
        {
            return null;
        }

        var file = new FileInfo(found);
        return string.Concat(
            file.Length.ToString(CultureInfo.InvariantCulture), ":",
            file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
    }

    /// <inheritdoc />
    public Task<Stream?> OpenImageAsync(string gameId, string relativePath, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (ResolveImage(gameId, relativePath) is not { } found)
        {
            return Task.FromResult<Stream?>(null);
        }

        try
        {
            return Task.FromResult<Stream?>(new FileStream(
                found, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Could not open the picture {Path} in the {GameId} draft", found, gameId);
            return Task.FromResult<Stream?>(null);
        }
    }

    /// <summary>The full path of a picture inside a draft, or null when missing, absolute, web or outside.</summary>
    private string? ResolveImage(string gameId, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || relativePath.Contains(':', StringComparison.Ordinal)
            || Path.IsPathRooted(relativePath))
        {
            return null;
        }

        var directory = GetDraftDirectory(gameId);
        var full = PathComparer.Normalize(Path.GetFullPath(Path.Combine(directory, relativePath)));

        return UntrustedLocation.IsSameOrUnderExactly(directory, full)
               && PathComparer.TryResolveExisting(full, out var found)
               && File.Exists(found)
            ? found
            : null;
    }
}
