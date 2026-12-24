namespace Xxsm.Core.Mods;

public sealed partial class ModFileOperations
{

    /// <inheritdoc />
    public async Task<ModOperationResult> MoveAsync(
        string modFolder,
        string destinationParent,
        string? name = null,
        CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(modFolder, "mod folder");
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationParent);
        cancellationToken.ThrowIfCancellationRequested();

        var currentName = Path.GetFileName(source);

        // Existing names are kept even if not portable, including the original name of a numbered folder.
        var folderName = currentName;
        if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, currentName, StringComparison.Ordinal))
        {
            folderName = ModNames.IsNumberedCopyOf(currentName, name) ? name : RequireUsableName(name, source);
        }

        var parent = EnsureParentDirectory(destinationParent);

        // The same folder on disk, not the same spelling: ext4 keeps ganyu and Ganyu apart.
        if (PathComparer.AreSameOnDisk(Path.GetDirectoryName(source), parent) &&
            string.Equals(folderName, currentName, StringComparison.Ordinal))
        {
            return new ModOperationResult
            {
                Kind = ModOperationKind.Move,
                FromPath = source,
                ToPath = source,
                Changed = false,
                Method = ModMoveMethod.None,
            };
        }

        // A mod folder named like its character folder: the character folder is built around it.
        if (PathComparer.AreSameOnDisk(source, parent))
        {
            return MoveBeneathItself(source, folderName);
        }

        // The reverse, as an undo does: moving up onto the character folder built around it.
        var wanted = PathComparer.Normalize(Path.Combine(parent, folderName));

        if (PathComparer.AreSameOnDisk(Path.GetDirectoryName(source), wanted))
        {
            return MoveOntoItsOwnParent(source, wanted, folderName);
        }

        var (target, disambiguatedFrom) = ResolveFreeName(parent, folderName, keepExistingName: !string.IsNullOrWhiteSpace(name));

        // Rename a link itself or fail: the volume resolver and a recursive copy would follow it.
        if (new DirectoryInfo(source).LinkTarget is not null ||
            PathComparer.AreEqual(volumes.GetVolumeRoot(source), volumes.GetVolumeRoot(parent)))
        {
            try
            {
                Directory.Move(source, target);

                _logger.Information("Moved mod: {From} -> {To}", source, target);

                return new ModOperationResult
                {
                    Kind = ModOperationKind.Move,
                    FromPath = source,
                    ToPath = target,
                    Changed = true,
                    Method = ModMoveMethod.Rename,
                    DisambiguatedFromName = disambiguatedFrom,
                };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ModOperationException(
                    $"Could not move '{folderName}' into '{PathDisplay.Show(parent)}': {ex.Message}",
                    source,
                    ex);
            }
        }

        // Across filesystems: copy, verify, and only then trash the original; never leave two whole copies.
        await CopyDirectoryAsync(source, target, cancellationToken).ConfigureAwait(false);
        VerifyOrRemoveCopy(source, target);

        TrashResult trashed;

        try
        {
            // No fallback folder: one beside the original, in a character folder, would still be loaded.
            trashed = await _trash.TrashAsync(source, fallbackRoot: null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ModOperationException or OperationCanceledException)
        {
            // A trash on another disk can fail part-way through removing the original.
            var intact = OriginalStillMatches(source, target);
            if (intact)
            {
                TryRemovePartialCopy(target);
            }

            if (ex is OperationCanceledException)
            {
                throw;
            }

            var recovery = !intact
                ? $"The verified copy was kept at '{PathDisplay.Show(target)}'. Check what remains at '{PathDisplay.Show(source)}'."
                : Directory.Exists(target)
                    ? $"The original is intact, but the copy at '{PathDisplay.Show(target)}' could not be fully removed."
                    : "The copy was removed again so the mod is not there twice; the original is where it was.";
            throw new ModOperationException(
                $"'{folderName}' was copied to '{PathDisplay.Show(parent)}', but moving the original to the trash failed: " +
                $"{ex.Message} {recovery}",
                source,
                ex);
        }

        _logger.Information(
            "Moved mod across filesystems: {From} -> {To}, original trashed to {Trashed}",
            source,
            target,
            trashed.TrashedPath);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Move,
            FromPath = source,
            ToPath = target,
            Changed = true,
            Method = ModMoveMethod.CopyVerifyTrash,
            DisambiguatedFromName = disambiguatedFrom,
            Trash = trashed,
        };
    }

    /// <summary>Moves a mod into a character folder of its own name, which one rename cannot do.</summary>
    /// <remarks>Parked in a dot-named working folder between two renames; a failed second rename undoes the
    /// first.</remarks>
    private ModOperationResult MoveBeneathItself(string source, string folderName)
    {
        var grandparent = Path.GetDirectoryName(source)
                          ?? throw new ModOperationException(
                              $"'{PathDisplay.Show(source)}' has no parent folder, so it cannot be a mod.", source);

        var staging = PathComparer.Normalize(Path.Combine(grandparent, ModsFolderLeftovers.MoveStagingName()));
        var parked = Path.Combine(staging, Path.GetFileName(source));

        try
        {
            Directory.CreateDirectory(staging);
            Directory.Move(source, parked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RemoveStaging(staging);

            throw new ModOperationException(
                $"Could not move '{folderName}' aside to make room for the character folder " +
                $"of the same name: {ex.Message}",
                source,
                ex);
        }

        var target = PathComparer.Normalize(Path.Combine(source, folderName));

        try
        {
            Directory.CreateDirectory(source);
            Directory.Move(parked, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RestoreFromStaging(parked, source);
            RemoveStaging(staging);

            throw new ModOperationException(
                $"Could not move '{folderName}' into '{PathDisplay.Show(source)}': {ex.Message}",
                source,
                ex);
        }

        RemoveStaging(staging);

        _logger.Information("Moved mod: {From} -> {To}", source, target);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Move,
            FromPath = source,
            ToPath = target,
            Changed = true,
            Method = ModMoveMethod.Rename,
        };
    }

    /// <summary>Moves a mod up onto the character folder built around it, only when nothing else is in it.</summary>
    private ModOperationResult MoveOntoItsOwnParent(string source, string wanted, string folderName)
    {
        var siblings = Directory.GetFileSystemEntries(wanted);

        if (siblings.Length != 1)
        {
            throw new ModOperationException(
                $"Cannot move '{folderName}' out onto '{PathDisplay.Show(wanted)}': that folder also holds " +
                $"{siblings.Length - 1} other item(s), which would be lost. Move them out first.",
                source);
        }

        var grandparent = Path.GetDirectoryName(wanted)
                          ?? throw new ModOperationException(
                              $"'{PathDisplay.Show(wanted)}' has no parent folder.", source);

        var staging = PathComparer.Normalize(Path.Combine(grandparent, ModsFolderLeftovers.MoveStagingName()));
        var parked = Path.Combine(staging, Path.GetFileName(source));

        try
        {
            Directory.CreateDirectory(staging);
            Directory.Move(source, parked);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RemoveStaging(staging);

            throw new ModOperationException(
                $"Could not move '{folderName}' out of '{PathDisplay.Show(wanted)}': {ex.Message}",
                source,
                ex);
        }

        try
        {
            // Non-recursive: it was just emptied, and anything still inside must stay.
            Directory.Delete(wanted, recursive: false);
            Directory.Move(parked, wanted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RestoreFromStaging(parked, source);
            RemoveStaging(staging);

            throw new ModOperationException(
                $"Could not put '{folderName}' back at '{PathDisplay.Show(wanted)}': {ex.Message}",
                source,
                ex);
        }

        RemoveStaging(staging);
        _logger.Information("Moved mod: {From} -> {To}", source, wanted);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Move,
            FromPath = source,
            ToPath = wanted,
            Changed = true,
            Method = ModMoveMethod.Rename,
        };
    }

    /// <summary>Removes a move's working folder once the mod is out of it; a folder still holding it stays.</summary>
    private void RemoveStaging(string staging)
    {
        try
        {
            if (Directory.Exists(staging))
            {
                Directory.Delete(staging, recursive: false);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Could not remove the move's working folder {Folder}", staging);
        }
    }

    /// <summary>Puts a staged mod back after a failed second rename. Best effort, during an exception.</summary>
    private void RestoreFromStaging(string staging, string source)
    {
        try
        {
            if (Directory.Exists(source) && Directory.GetFileSystemEntries(source).Length == 0)
            {
                Directory.Delete(source, recursive: false);
            }

            if (Directory.Exists(staging))
            {
                // The failure may have removed the mod's own parent.
                var parent = Path.GetDirectoryName(source);

                if (parent is { Length: > 0 })
                {
                    Directory.CreateDirectory(parent);
                }

                Directory.Move(staging, source);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Error(
                ex,
                "Could not put {Staging} back to {Source} after a failed move. The mod is " +
                "intact but is sitting under a hidden staging name",
                staging,
                source);
        }
    }

    private async Task CopyDirectoryAsync(
        string source, string target, CancellationToken cancellationToken)
    {
        try
        {
            await DirectoryCopy.CopyAsync(source, target, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // XXSM's own partial output, not user content.
            TryRemovePartialCopy(target);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryRemovePartialCopy(target);

            throw new ModOperationException(
                $"Could not copy '{PathDisplay.Show(source)}' to '{PathDisplay.Show(target)}': {ex.Message}. " +
                "Nothing has been removed from the original.",
                source,
                ex);
        }
    }

    /// <summary>Only discard the verified copy if its files and folders are still at the source.</summary>
    private bool OriginalStillMatches(string source, string target)
    {
        try
        {
            VerifyCopy(target, source);
            return FileTree.Directories(target).All(directory =>
                Directory.Exists(Path.Combine(source, Path.GetRelativePath(target, directory))));
        }
        catch (Exception ex) when (ex is ModOperationException or IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Could not confirm the original at {From} is intact; keeping {To}", source, target);
            return false;
        }
    }

    /// <summary>Checks a copy XXSM just made, and removes it when it does not match.</summary>
    private void VerifyOrRemoveCopy(string source, string target)
    {
        try
        {
            VerifyCopy(source, target);
        }
        catch (ModOperationException)
        {
            TryRemovePartialCopy(target);
            throw;
        }
    }

    /// <summary>Checks a copy against its original: <see cref="DirectoryCopy.Verify"/>.</summary>
    internal static void VerifyCopy(string source, string target) => DirectoryCopy.Verify(source, target);

    /// <summary>Removes a failed copy: XXSM's own output at a path that was free, never user content.</summary>
    private void TryRemovePartialCopy(string target)
    {
        try
        {
            if (Directory.Exists(target))
            {
                Directory.Delete(target, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Logged, not rethrown: the real error is the one to report.
            _logger.Warning(ex, "Could not clean up the partial copy at {Path}", target);
        }
    }
}
