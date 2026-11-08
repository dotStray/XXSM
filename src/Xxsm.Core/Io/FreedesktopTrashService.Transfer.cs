namespace Xxsm.Core.Io;

public sealed partial class FreedesktopTrashService
{

    /// <summary>Trashes into one root; null, with the reason recorded, when this root cannot be used.</summary>
    private static async Task<TrashResult?> TryTrashIntoAsync(
        string source,
        bool isDirectory,
        TrashRoot root,
        DateTimeOffset deletedAt,
        List<string> failures,
        CancellationToken cancellationToken)
    {
        var filesDirectory = Path.Combine(root.Path, FilesSubdirectory);
        var infoDirectory = Path.Combine(root.Path, InfoSubdirectory);

        try
        {
            // A trash is readable by its owner alone.
            if (!Directory.Exists(root.Path) && !OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(root.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }

            Directory.CreateDirectory(filesDirectory);
            Directory.CreateDirectory(infoDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failures.Add($"{root.Method} at '{PathDisplay.Show(root.Path)}': {ex.Message}");
            return null;
        }

        var claim = TryClaimName(source, filesDirectory, infoDirectory, failures, root);
        if (claim is null)
        {
            return null;
        }

        var (destination, infoPath, infoStream) = claim.Value;

        Exception? writeFailure = null;
        try
        {
            await WriteInfoAsync(infoStream, source, root, deletedAt).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            writeFailure = ex;
        }
        finally
        {
            await infoStream.DisposeAsync().ConfigureAwait(false);
        }

        if (writeFailure is not null)
        {
            OwnScratch.TryDeleteFile(infoPath, null);
            failures.Add(
                $"{root.Method} at '{PathDisplay.Show(root.Path)}': could not write the trash record: {writeFailure.Message}");
            return null;
        }

        try
        {
            if (isDirectory)
            {
                await MoveDirectoryAsync(source, destination, root.AcrossDisks, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                File.Move(source, destination, overwrite: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Nothing was deleted: release the claimed name.
            OwnScratch.TryDeleteFile(infoPath, null);

            if (ex is OperationCanceledException)
            {
                throw;
            }

            failures.Add($"{root.Method} at '{PathDisplay.Show(root.Path)}': {ex.Message}");
            return null;
        }

        return new TrashResult(
            source,
            PathComparer.Normalize(destination),
            PathComparer.Normalize(infoPath),
            root.Method,
            deletedAt);
    }

    /// <summary>Moves a folder into a trash: by rename, or across disks by a checked copy, then removal.</summary>
    /// <exception cref="IOException">Nothing was removed: the rename failed, or the copy did and is gone
    /// again.</exception>
    /// <exception cref="ModOperationException">The whole folder is in the trash, but some of the original could not be
    /// removed.</exception>
    private static async Task MoveDirectoryAsync(
        string source, string destination, bool acrossDisks, CancellationToken cancellationToken)
    {
        try
        {
            Directory.Move(source, destination);
            return;
        }
        catch (IOException) when (acrossDisks && Directory.Exists(source) && !Path.Exists(destination))
        {
        }

        try
        {
            await DirectoryCopy.CopyAsync(source, destination, cancellationToken).ConfigureAwait(false);
            DirectoryCopy.Verify(source, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModOperationException or OperationCanceledException)
        {
            RemoveOwnCopy(destination);

            if (ex is OperationCanceledException)
            {
                throw;
            }

            throw new IOException($"could not copy it across disks ({ex.Message}); the original is untouched", ex);
        }

        try
        {
            // Removed only once a checked copy of all of it is in the trash.
            Directory.Delete(source, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"'{Path.GetFileName(source)}' was copied whole to the trash at '{PathDisplay.Show(destination)}', but some of " +
                $"it could not be removed from '{PathDisplay.Show(source)}': {ex.Message} What is left there is still where it " +
                "was; remove it once you have looked.",
                source,
                ex);
        }
    }

    /// <summary>Removes a copy this service made moments ago and could not finish: its own output.</summary>
    private static void RemoveOwnCopy(string destination)
    {
        try
        {
            if (Directory.Exists(destination))
            {
                Directory.Delete(destination, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
