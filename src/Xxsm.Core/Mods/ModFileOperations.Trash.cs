namespace Xxsm.Core.Mods;

public sealed partial class ModFileOperations
{

    /// <inheritdoc />
    public async Task<ModOperationResult> DeleteAsync(
        string modFolder, string modsDirectory, CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(modFolder, "mod folder");
        var root = RequireDirectory(modsDirectory, "Mods folder");
        cancellationToken.ThrowIfCancellationRequested();

        if (!CanDeleteMod(source, root))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(source)}' is not a mod inside '{PathDisplay.Show(root)}', so it was left alone.", source);
        }

        var trashed = await _trash.TrashAsync(source, ModsFolderLayout.TrashFallbackFor(root), cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Deleted mod: {From} -> {To} (via {Method})",
            source,
            trashed.TrashedPath,
            trashed.Method);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Delete,
            FromPath = source,
            ToPath = trashed.TrashedPath,
            Changed = true,
            Method = ModMoveMethod.Rename,
            Trash = trashed,
        };
    }

    /// <summary>Accepts loose mods, filed mods and spare copies, without traversing a linked character folder.</summary>
    private static bool CanDeleteMod(string source, string root)
    {
        var parent = Path.GetDirectoryName(source);
        if (parent is null || !UntrustedLocation.IsSameOrUnderExactly(root, parent))
        {
            return false;
        }

        var loose = PathComparer.AreSameOnDisk(parent, root);
        if (!loose && (!PathComparer.AreSameOnDisk(Path.GetDirectoryName(parent), root)
                       || ModsFolderLayout.IsReservedEntry(Path.GetFileName(parent))
                       || new DirectoryInfo(parent).LinkTarget is not null))
        {
            return false;
        }

        if (ModsFolderLayout.IsReservedEntry(Path.GetFileName(source)))
        {
            return ModsFolderLeftovers.Examine(source)?.Kind == LeftoverKind.Spare;
        }

        return loose ? ModsFolderLayout.LooksLikeModFolder(source) : !ModsFolderLayout.LooksLikeModFolder(parent);
    }

    /// <inheritdoc />
    public async Task<ModOperationResult> DeleteEmptyCharacterFolderAsync(
        string characterFolder, string modsDirectory, CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(characterFolder, "character folder");
        var root = RequireDirectory(modsDirectory, "Mods folder");
        var name = Path.GetFileName(source);

        if (!PathComparer.AreEqual(ParentOf(source), root))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(source)}' is not a character folder directly inside your Mods folder, so it was left alone.",
                source);
        }

        if (ModsFolderLayout.LooksLikeModFolder(source))
        {
            throw new ModOperationException(
                $"'{name}' is a mod rather than a character folder, so it was left alone. Delete it as a mod instead.",
                source);
        }

        // Asked of the disk now: a mod may have been installed here since the scan.
        string? firstMod;

        try
        {
            firstMod = Directory.EnumerateDirectories(source)
                .Select(child => Path.GetFileName(child))
                .FirstOrDefault(child => !ModsFolderLayout.IsReservedEntry(child));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not look inside '{name}': {ex.Message}", source, ex);
        }

        if (firstMod is not null)
        {
            throw new ModOperationException(
                $"'{name}' has a mod in it now ('{ModsFolderLayout.StripDisabledPrefix(firstMod)}'), " +
                "so it was left alone.",
                source);
        }

        var trashed = await _trash.TrashAsync(source, ModsFolderLayout.TrashFallbackFor(root), cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Deleted empty character folder: {From} -> {To} (via {Method})",
            source,
            trashed.TrashedPath,
            trashed.Method);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Delete,
            FromPath = source,
            ToPath = trashed.TrashedPath,
            Changed = true,
            Method = ModMoveMethod.Rename,
            Trash = trashed,
        };
    }

    /// <inheritdoc />
    public Task<TrashMoveOutResult> MoveTrashOutAsync(
        string trashFolder, string modsDirectory, CancellationToken cancellationToken = default)
    {
        var root = RequireDirectory(modsDirectory, "Mods folder");
        var source = RequireDirectory(trashFolder, "trash folder");

        if (!string.Equals(Path.GetFileName(source), FreedesktopTrashService.FallbackDirectoryName, StringComparison.Ordinal)
            || !UntrustedLocation.IsSameOrUnderExactly(root, source)
            || string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(source), StringComparison.Ordinal))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(source)}' is not an XXSM trash folder inside your Mods folder, so it was left alone.", source);
        }

        var beside = ModsFolderLayout.TrashFallbackFor(root)
            ?? throw new ModOperationException(
                $"Your Mods folder '{PathDisplay.Show(root)}' is at the top of its disk, so there is no folder beside it to move " +
                "the trash to. It was left alone.",
                source);
        var destination = PathComparer.Normalize(Path.Combine(beside, FreedesktopTrashService.FallbackDirectoryName));
        var items = CountTrashItems(source);

        if (!Path.Exists(destination))
        {
            try
            {
                Directory.Move(source, destination);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ModOperationException(
                    $"Could not move '{PathDisplay.Show(source)}' to '{PathDisplay.Show(destination)}': {ex.Message}", source, ex);
            }

            _logger.Information("Moved the trash out of the Mods folder: {From} -> {To}", source, destination);

            return Task.FromResult(new TrashMoveOutResult(source, destination, items, []));
        }

        var moved = 0;
        var problems = new List<string>();
        var sourceFiles = Path.Combine(source, "files");
        var sourceInfo = Path.Combine(source, "info");
        var targetFiles = Path.Combine(destination, "files");
        var targetInfo = Path.Combine(destination, "info");

        try
        {
            Directory.CreateDirectory(targetFiles);
            Directory.CreateDirectory(targetInfo);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not make the trash folder '{PathDisplay.Show(destination)}': {ex.Message}", destination, ex);
        }

        foreach (var item in EntriesOf(sourceFiles))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (MoveTrashItem(item, sourceInfo, targetFiles, targetInfo) is { } problem)
            {
                problems.Add(problem);
            }
            else
            {
                moved++;
            }
        }

        // XXSM's own bookkeeping folders, and only once empty: a non-recursive delete refuses otherwise.
        foreach (var folder in new[] { sourceFiles, sourceInfo, source })
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warning(ex, "Could not remove the emptied trash folder {Folder}", folder);
            }
        }

        _logger.Information(
            "Moved the trash out of the Mods folder: {From} -> {To}, {Moved} items, {Problems} left",
            source,
            destination,
            moved,
            problems.Count);

        return Task.FromResult(new TrashMoveOutResult(source, destination, moved, problems));
    }

    /// <summary>Moves one trashed item and its record into another trash; returns why it could not, or null.</summary>
    private string? MoveTrashItem(string item, string sourceInfo, string targetFiles, string targetInfo)
    {
        const string InfoExtension = ".trashinfo";
        var name = Path.GetFileName(item);
        var record = Path.Combine(sourceInfo, name + InfoExtension);
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);

        for (var attempt = 0; attempt < 10_000; attempt++)
        {
            var candidate = attempt == 0
                ? name
                : $"{stem}_{attempt.ToString(System.Globalization.CultureInfo.InvariantCulture)}{extension}";
            var to = Path.Combine(targetFiles, candidate);
            var toRecord = Path.Combine(targetInfo, candidate + InfoExtension);

            if (Path.Exists(to) || Path.Exists(toRecord))
            {
                continue;
            }

            try
            {
                if (File.Exists(record))
                {
                    // Claims the name the way the trash does: a record already there refuses.
                    File.Move(record, toRecord, overwrite: false);
                }

                try
                {
                    if (Directory.Exists(item))
                    {
                        Directory.Move(item, to);
                    }
                    else
                    {
                        File.Move(item, to, overwrite: false);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (File.Exists(toRecord))
                    {
                        File.Move(toRecord, record, overwrite: false);
                    }

                    return $"'{name}' could not be moved: {ex.Message}";
                }

                _logger.Information("Moved a deleted item out of the Mods folder: {From} -> {To}", item, to);
                return null;
            }
            catch (IOException) when (Path.Exists(toRecord))
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return $"'{name}' could not be moved: {ex.Message}";
            }
        }

        return $"'{name}' could not be moved: no free name for it in '{PathDisplay.Show(targetFiles)}'.";
    }

    private static int CountTrashItems(string trash) => EntriesOf(Path.Combine(trash, "files")).Count;

    private static List<string> EntriesOf(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? [.. Directory.EnumerateFileSystemEntries(folder)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not look inside '{PathDisplay.Show(folder)}': {ex.Message}", folder, ex);
        }
    }

    /// <inheritdoc />
    public async Task<ModOperationResult> RestoreAsync(
        TrashResult trashed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trashed);

        var restored = await _trash.RestoreAsync(trashed, cancellationToken).ConfigureAwait(false);

        _logger.Information("Restored mod: {From} -> {To}", trashed.TrashedPath, restored);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Restore,
            FromPath = trashed.TrashedPath,
            ToPath = restored,
            Changed = true,
            Method = ModMoveMethod.Rename,
            Trash = trashed,
        };
    }
}
