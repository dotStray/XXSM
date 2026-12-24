namespace Xxsm.Core.Io;

/// <summary>An <see cref="ITrashService"/> by the freedesktop.org Trash specification, with a fallback.</summary>
/// <remarks>
/// On the home disk: the home trash, then the fallback folder. On another disk: that disk's volume trash, then the
/// fallback folder, then the home trash. The <c>.trashinfo</c> record is created exclusively before the item moves.
/// </remarks>
public sealed partial class FreedesktopTrashService(
    IAppPaths paths,
    IVolumeResolver volumes,
    IUserIdProvider userIds,
    TimeProvider clock,
    ILogger logger) : ITrashService
{
    private const string FilesSubdirectory = "files";
    private const string InfoSubdirectory = "info";
    private const string InfoExtension = ".trashinfo";
    /// <summary>The name of the fallback folder: <c>.xxsm-trash</c>.</summary>
    public const string FallbackDirectoryName = ".xxsm-trash";

    /// <summary>The most suffixed names tried before giving up on a colliding filename.</summary>
    private const int MaxNameAttempts = 10_000;
    private readonly ILogger _logger = logger.ForContext<FreedesktopTrashService>();

    /// <inheritdoc />
    public async Task<TrashResult> TrashAsync(
        string path,
        string? fallbackRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (fallbackRoot is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fallbackRoot);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var source = PathComparer.TryResolveExisting(path, out var resolved)
            ? resolved
            : PathComparer.Normalize(Path.GetFullPath(path));

        var isDirectory = Directory.Exists(source);
        if (!isDirectory && !File.Exists(source))
        {
            throw new ModOperationException(
                $"Cannot move '{PathDisplay.Show(source)}' to the trash because it does not exist.",
                source);
        }

        var deletedAt = clock.GetLocalNow();
        var failures = new List<string>();

        foreach (var candidate in EnumerateTrashRoots(source, fallbackRoot, failures))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var result = await TryTrashIntoAsync(source, isDirectory, candidate, deletedAt, failures, cancellationToken)
                .ConfigureAwait(false);

            if (result is not null)
            {
                _logger.Information(
                    "Trashed {Method} {Source} -> {Destination} (info {InfoFile})",
                    result.Method,
                    result.OriginalPath,
                    result.TrashedPath,
                    result.InfoFilePath);

                return result;
            }
        }

        throw new ModOperationException(
            $"Could not move '{PathDisplay.Show(source)}' to the trash. Nothing was deleted. Reasons tried: " +
            string.Join("; ", failures),
            source);
    }

    /// <inheritdoc />
    public async Task<string> RestoreAsync(TrashResult trashed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trashed);
        cancellationToken.ThrowIfCancellationRequested();

        var from = trashed.TrashedPath;
        var to = trashed.OriginalPath;
        var isDirectory = Directory.Exists(from);

        if (!isDirectory && !File.Exists(from))
        {
            throw new ModOperationException(
                $"'{Path.GetFileName(to)}' is no longer in the trash at '{from}'. It may have been " +
                "restored already, or the trash emptied.",
                from);
        }

        if (Path.Exists(to))
        {
            throw new ModOperationException(
                $"Something is already at '{PathDisplay.Show(to)}', so '{Path.GetFileName(to)}' was left in the trash " +
                "rather than put over it. Move or rename what is there, then try again.",
                to);
        }

        // A name differing only by case is in the way too: under Wine the game sees one.
        if (Path.GetDirectoryName(to) is { Length: > 0 } folder
            && Directory.Exists(folder)
            && PathComparer.IsCaseCollision(folder, Path.GetFileName(to), out var existing))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(existing)}' is already in '{PathDisplay.Show(folder)}', and differs from '{Path.GetFileName(to)}' only by capitals, " +
                "which the game under Wine sees as one folder. It was left in the trash; rename what is there, then try again.",
                to);
        }

        try
        {
            if (Path.GetDirectoryName(to) is { Length: > 0 } parent)
            {
                Directory.CreateDirectory(parent);
            }

            if (isDirectory)
            {
                // Exact comparison on purpose: mount points differing by case are two disks.
                var acrossDisks = !string.Equals(volumes.GetVolumeRoot(from), volumes.GetVolumeRoot(to), StringComparison.Ordinal);
                await MoveDirectoryAsync(from, to, acrossDisks, cancellationToken, restoring: true).ConfigureAwait(false);
            }
            else
            {
                File.Move(from, to, overwrite: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not put '{Path.GetFileName(to)}' back from the trash: {ex.Message}", to, ex);
        }

        OwnScratch.TryDeleteFile(trashed.InfoFilePath, null);

        _logger.Information("Restored {Trashed} -> {Original} (info {InfoFile})", from, to, trashed.InfoFilePath);

        return PathComparer.Normalize(to);
    }

    /// <summary>The trash roots to try, in order, probed lazily.</summary>
    private IEnumerable<TrashRoot> EnumerateTrashRoots(string source, string? fallbackRoot, List<string> failures)
    {
        var homeTrash = paths.HomeTrashDirectory;
        var sourceVolume = volumes.GetVolumeRoot(source);
        var homeVolume = volumes.GetVolumeRoot(homeTrash);

        // Exact comparison on purpose: mount points differing by case are two disks.
        var onHomeVolume = string.Equals(sourceVolume, homeVolume, StringComparison.Ordinal);

        TrashRoot? fallback = fallbackRoot is null
            ? null
            : new TrashRoot(
                PathComparer.Normalize(Path.Combine(Path.GetFullPath(fallbackRoot), FallbackDirectoryName)),
                TrashMethod.FallbackFolder,
                TopDirectory: null);

        if (onHomeVolume)
        {
            yield return new TrashRoot(homeTrash, TrashMethod.HomeTrash, TopDirectory: null);

            if (fallback is { } besideHome)
            {
                yield return besideHome;
            }

            yield break;
        }

        var volumeTrash = ResolveVolumeTrash(sourceVolume, failures);
        if (volumeTrash is not null)
        {
            yield return new TrashRoot(volumeTrash, TrashMethod.VolumeTrash, sourceVolume);
        }

        if (fallback is { } besideItem)
        {
            yield return besideItem;
        }

        yield return new TrashRoot(homeTrash, TrashMethod.HomeTrash, TopDirectory: null, AcrossDisks: true);
    }

    /// <summary>The volume trash for a mount point, as the specification picks it.</summary>
    private string? ResolveVolumeTrash(string volumeRoot, List<string> failures)
    {
        var uid = userIds.TryGetUserId();
        if (uid is null)
        {
            failures.Add("volume trash unavailable: the current user id could not be determined");
            return null;
        }

        var shared = Path.Combine(volumeRoot, ".Trash");
        if (Directory.Exists(shared) && IsUsableSharedTrash(shared))
        {
            return PathComparer.Normalize(Path.Combine(shared, uid.Value.ToString(CultureInfo.InvariantCulture)));
        }

        var own = PathComparer.Normalize(
            Path.Combine(volumeRoot, $".Trash-{uid.Value.ToString(CultureInfo.InvariantCulture)}"));

        // A .Trash-uid that is a link is refused, not followed.
        if (new DirectoryInfo(own).LinkTarget is not null)
        {
            failures.Add($"volume trash at '{PathDisplay.Show(own)}' is a link, which the trash specification says to refuse");
            return null;
        }

        return own;
    }

    private static bool IsUsableSharedTrash(string sharedTrash)
    {
        try
        {
            var info = new DirectoryInfo(sharedTrash);

            // A linked or non-sticky .Trash is refused, as the specification requires.
            if (info.LinkTarget is not null)
            {
                return false;
            }

            if (OperatingSystem.IsWindows())
            {
                return false;
            }

            return File.GetUnixFileMode(sharedTrash).HasFlag(UnixFileMode.StickyBit);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private readonly record struct TrashRoot(string Path, TrashMethod Method, string? TopDirectory, bool AcrossDisks = false);
}
