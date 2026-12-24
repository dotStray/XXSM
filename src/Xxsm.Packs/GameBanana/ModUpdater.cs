using Xxsm.Core.Ini;

namespace Xxsm.Packs.GameBanana;

/// <summary>The default <see cref="IModUpdater"/>.</summary>
public sealed class ModUpdater(
    IModConfigStore configs,
    IModFileOperations files,
    IGameBananaClient client,
    IDownloadManager downloads,
    IModArchiveReader archives,
    IGameBananaInstallSource source,
    IIniOriginalsService iniOriginals,
    ILogger logger,
    TimeProvider? time = null) : IModUpdater
{
    private const string MetadataFolder = ".xxsm";
    private const string OriginalsFolder = "originals";

    /// <summary>How long after XXSM added or updated a mod a file can still be the author's own write.</summary>
    private static readonly TimeSpan InstallSlack = TimeSpan.FromMinutes(2);
    private readonly IModFileOperations _files = files;
    private readonly IGameBananaInstallSource _source = source;
    private readonly ILogger _logger = logger.ForContext<ModUpdater>();
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task<ModUpdateSource> ReadAsync(string modFolder, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolder);

        var config = await configs.ReadAsync(modFolder, cancellationToken).ConfigureAwait(false);

        if (config?.GameBanana?.ModId is not (> 0 and var modId))
        {
            throw new GameBananaException(
                "This mod is not linked to a GameBanana page, so there is nothing to update it from. "
                + "Give it its GameBanana address first.");
        }

        // Asked afresh: a cached page may not have the new file on it.
        var page = await client.GetModAsync(modId, refresh: true, cancellationToken).ConfigureAwait(false);

        return new ModUpdateSource(modFolder, config, page);
    }

    /// <inheritdoc />
    public async Task<ModUpdatePlan> PlanAsync(
        string modFolder,
        string? gameId,
        long? fileId = null,
        Action<DownloadJob>? downloading = null,
        CancellationToken cancellationToken = default)
    {
        var source = await ReadAsync(modFolder, cancellationToken).ConfigureAwait(false);

        return await PlanAsync(source, gameId, fileId, downloading, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ModUpdatePlan> PlanAsync(
        ModUpdateSource source,
        string? gameId,
        long? fileId = null,
        Action<DownloadJob>? downloading = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        var modFolder = source.ModFolder;
        var config = source.Config;
        var page = source.Page;
        var modId = page.ModId;
        var file = source.FileFor(fileId);

        var contents = await DownloadAsync(page, file, gameId, downloading, cancellationToken).ConfigureAwait(false);

        var extracted = await archives
            .ExtractAsync(contents.ArchivePath, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        try
        {
            if (!extracted.HasMods)
            {
                throw new ModOperationException(
                    $"{contents.File.File ?? "The file"} holds nothing that looks like a mod, so it cannot "
                    + "replace this one. Its page may have changed what it offers.",
                    contents.ArchivePath);
            }

            var installed = FilesIn(modFolder, skipMetadata: true);
            var root = ChooseRoot(extracted, installed, modFolder);
            var incoming = FilesIn(root.Path, skipMetadata: true);
            var changes = Compare(modFolder, root.Path, installed, incoming, config, out var unchanged);

            _logger.Information(
                "Planned an update of {Path} from GameBanana mod {ModId} file {FileId}: {Added} added, " +
                "{Replaced} replaced, {Removed} removed, {Unchanged} unchanged",
                modFolder,
                modId,
                contents.File.IdRow,
                changes.Count(change => change.Kind == ModUpdateChangeKind.Added),
                changes.Count(change => change.Kind == ModUpdateChangeKind.Replaced),
                changes.Count(change => change.Kind == ModUpdateChangeKind.Removed),
                unchanged);

            return new ModUpdatePlan(
                modFolder, config, contents.Mod, contents.File, contents.Record.Id, extracted, root, changes, unchanged);
        }
        catch
        {
            extracted.Dispose();
            throw;
        }
    }

    /// <inheritdoc />
    public async Task<ModUpdateResult> ApplyAsync(
        ModUpdatePlan plan, string modsDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ObjectDisposedException.ThrowIf(plan.IsDisposed, plan);

        var modFolder = plan.ModFolder;
        var parent = Path.GetDirectoryName(modFolder)
                     ?? throw new ModOperationException("A mod cannot be the root of the file system.", modFolder);
        var name = Path.GetFileName(modFolder);

        // Staged beside the extraction, never inside it, or a retry copies the copy into itself.
        var scratch = plan.Extracted.StagingDirectory + ".update";
        var staged = Path.Combine(scratch, name);

        TrashResult previous;
        ModOperationResult installed;
        IniCarryReport? carried;

        try
        {
            try
            {
                RemoveScratch(scratch);
                CopyTree(plan.Root.Path, staged, skipMetadata: true);

                if (Directory.Exists(Path.Combine(modFolder, MetadataFolder)))
                {
                    CopyTree(Path.Combine(modFolder, MetadataFolder), Path.Combine(staged, MetadataFolder), skipMetadata: false);

                    // The old version's originals stay with it in the trash: the new INIs are the author's own.
                    var staleOriginals = Path.Combine(staged, MetadataFolder, OriginalsFolder);

                    if (Directory.Exists(staleOriginals))
                    {
                        Directory.Delete(staleOriginals, recursive: true);
                    }
                }

                carried = plan.KeepIniChanges
                    ? await iniOriginals.CarryAsync(modFolder, staged, cancellationToken).ConfigureAwait(false)
                    : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModOperationException)
            {
                throw new ModOperationException(
                    $"The new version could not be prepared, so nothing was changed: {ex.Message}", staged, ex);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Staged on the Mods folder's disk under a DISABLED_ name, then one rename: never half a mod.
            ModOperationResult waiting;

            try
            {
                waiting = await _files
                    .InstallAsync(staged, parent, ModsFolderLeftovers.UpdateCopyName(name), keepExistingName: true, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ModOperationException ex)
            {
                throw new ModOperationException(
                    $"The new version could not be copied into your Mods folder, so nothing was changed: {ex.Message}",
                    modFolder,
                    ex);
            }

            try
            {
                if (!string.IsNullOrWhiteSpace(plan.Config.Id) &&
                    !string.Equals((await configs.ReadAsync(modFolder, cancellationToken).ConfigureAwait(false))?.Id,
                        plan.Config.Id, StringComparison.Ordinal))
                {
                    throw new ModOperationException(
                        $"The reviewed mod at '{PathDisplay.Show(modFolder)}' has changed. Nothing was replaced.", modFolder);
                }

                var deleted = await _files.DeleteAsync(modFolder, modsDirectory, cancellationToken).ConfigureAwait(false);
                previous = deleted.Trash
                           ?? throw new ModOperationException("The previous version was not moved to the trash.", modFolder);
            }
            catch
            {
                OwnScratch.TryDeleteFolder(waiting.ToPath, _logger);
                throw;
            }

            try
            {
                // Not cancellable past here, so the mod is never left half gone.
                Directory.Move(waiting.ToPath, modFolder);
                _logger.Information("Put the new version of {Mod} in place: {From} -> {To}", name, waiting.ToPath, modFolder);
                installed = waiting with { ToPath = PathComparer.Normalize(modFolder) };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                OwnScratch.TryDeleteFolder(waiting.ToPath, _logger);
                await _files.RestoreAsync(previous, CancellationToken.None).ConfigureAwait(false);

                throw new ModOperationException(
                    $"The new version could not be put in place, so the previous one was put back: {ex.Message}",
                    modFolder,
                    ex);
            }
        }
        finally
        {
            try
            {
                RemoveScratch(scratch);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.Warning(ex, "Could not remove the staged update {Path}", scratch);
            }
        }

        var provenance = _source.ProvenanceOf(plan.Page, plan.File);
        var folderId = plan.Config.Id;

        try
        {
            var saved = await configs.UpdateAsync(
                installed.ToPath,
                config => config with
                {
                    Version = plan.NewVersion is { Length: > 0 } version ? version : config.Version,
                    // Compare file write times against the filesystem clock, not the page check clock.
                    DateUpdated = DateTimeOffset.UtcNow,
                    GameBanana = provenance with { LastChecked = _time.GetUtcNow() },
                },
                CancellationToken.None).ConfigureAwait(false);
            folderId = saved.Id;
        }
        catch (ModOperationException ex)
        {
            _logger.Warning(ex, "Updated {Path} but could not record the new version", installed.ToPath);
        }

        await downloads.MarkInstalledAsync(plan.DownloadId, installed.ToPath, CancellationToken.None).ConfigureAwait(false);

        var result = new ModUpdateResult(
            installed.ToPath,
            previous,
            plan.NewVersion,
            plan.Changes.Count(change => change.Kind == ModUpdateChangeKind.Added),
            plan.Changes.Count(change => change.Kind == ModUpdateChangeKind.Replaced),
            plan.Changes.Count(change => change.Kind == ModUpdateChangeKind.Removed),
            carried)
        {
            FolderId = folderId,
        };

        _logger.Information(
            "Updated {Path} to {Version} from GameBanana mod {ModId}; the previous version is in the trash at {Trash}",
            installed.ToPath,
            plan.NewVersion,
            plan.Page.ModId,
            previous.TrashedPath);

        return result;
    }

    /// <inheritdoc />
    public async Task UndoAsync(ModUpdateResult result, string modsDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        // Checked before anything moves, or no copy of the mod would be left.
        if (!Path.Exists(result.Previous.TrashedPath))
        {
            throw new ModOperationException(
                $"The previous version of '{Path.GetFileName(result.ModFolder)}' is no longer in the trash " +
                $"(it was at '{PathDisplay.Show(result.Previous.TrashedPath)}'), so the update cannot be undone. The updated " +
                "version is still installed.",
                result.ModFolder);
        }

        var lookup = string.IsNullOrWhiteSpace(result.FolderId)
            ? ModFolderLookup.FindMatchingAsync(result.ModFolder,
                path => Task.FromResult(result.MatchesUnlabelledFolder(path)), cancellationToken)
            : ModFolderLookup.FindAsync(result.ModFolder, result.FolderId,
                (path, token) => configs.ReadAsync(path, token), cancellationToken);
        var folder = await lookup.ConfigureAwait(false)
            ?? throw new ModOperationException(
                $"The updated mod at '{PathDisplay.Show(result.ModFolder)}' is no longer there. Nothing was undone.", result.ModFolder);
        var previous = PathComparer.AreEqual(result.Previous.OriginalPath, result.ModFolder)
            ? result.Previous with { OriginalPath = folder }
            : result.Previous;
        var current = await _files.DeleteAsync(folder, modsDirectory, cancellationToken).ConfigureAwait(false);

        try
        {
            await _files.RestoreAsync(previous, CancellationToken.None).ConfigureAwait(false);
        }
        catch (ModOperationException restoreFailed)
        {
            _logger.Warning(
                restoreFailed,
                "Could not put the previous version of {Path} back; restoring the updated version",
                folder);

            try
            {
                await _files.RestoreAsync(current.Trash!, CancellationToken.None).ConfigureAwait(false);
            }
            catch (ModOperationException backFailed)
            {
                throw new ModOperationException(
                    $"The previous version could not be put back ({restoreFailed.Message}), and neither could " +
                    $"the updated one ({backFailed.Message}). Both are in the trash: the previous version at " +
                    $"'{PathDisplay.Show(result.Previous.TrashedPath)}', the updated one at '{PathDisplay.Show(current.Trash!.TrashedPath)}'.",
                    folder,
                    backFailed);
            }

            throw;
        }

        _logger.Information("Undid the update of {Path}; the previous version is back", folder);
    }

    /// <summary>The archive: one already on the download list for this file, or a fresh download onto it.</summary>
    private async Task<DownloadContents> DownloadAsync(
        GameBananaMod page,
        GameBananaFile file,
        string? gameId,
        Action<DownloadJob>? downloading,
        CancellationToken cancellationToken)
    {
        var jobs = await downloads.LoadAsync(cancellationToken).ConfigureAwait(false);

        var waiting = jobs.FirstOrDefault(job =>
            !job.IsRunning && job.Record.HasArchive && job.Record.ModId == page.ModId && job.Record.FileId == file.IdRow);

        if (waiting is not null
            && await downloads.OpenAsync(waiting.Id, cancellationToken).ConfigureAwait(false) is { } kept)
        {
            downloading?.Invoke(waiting);
            return kept with { Mod = page };
        }

        var started = downloads.Start(page, file, new DownloadRequest(gameId));
        downloading?.Invoke(started);

        await using (cancellationToken.Register(() => downloads.Cancel(started.Id)).ConfigureAwait(false))
        {
            await started.Completion.ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();

        switch (started.State)
        {
            case DownloadState.Ready:
                break;

            case DownloadState.Blocked:
                throw new GameBananaDownloadBlockedException(
                    started.Record.Error ?? "GameBanana wants a browser for this download.",
                    page.PageUrl,
                    page.ModId);

            case DownloadState.Cancelled:
                throw new OperationCanceledException(cancellationToken);

            default:
                throw new GameBananaException(
                    started.Record.Error ?? "The download did not finish.", page.ModId, page.PageUrl);
        }

        return await downloads.OpenAsync(started.Id, cancellationToken).ConfigureAwait(false)
               ?? throw new GameBananaException(
                   "The download finished but its archive is no longer there.", page.ModId, page.PageUrl);
    }

    /// <summary>The folder of the archive that replaces this mod: one of its mods, or the whole archive for a mod installed
    /// as one made of parts; most files shared, then same name.</summary>
    private static ArchiveModRoot ChooseRoot(
        ExtractedArchive extracted, Dictionary<string, string> installed, string modFolder)
    {
        var roots = extracted.ModRoots.ToList();
        var whole = ModsFolderLayout.UnwrapLoneFolder(extracted.StagingDirectory);

        if (!roots.Exists(root => PathComparer.AreEqual(root.Path, whole)))
        {
            var relative = PathComparer.AreEqual(whole, extracted.StagingDirectory)
                ? string.Empty
                : PathComparer.Normalize(Path.GetRelativePath(extracted.StagingDirectory, whole));

            var files = FileTree.Files(whole).ToList();

            roots.Add(new ArchiveModRoot(
                relative,
                PathComparer.Normalize(whole),
                relative.Length == 0 ? extracted.ArchiveName : Path.GetFileName(whole),
                files.Count,
                files.Sum(file => new FileInfo(file).Length)));
        }

        if (roots.Count == 1)
        {
            return roots[0];
        }

        var bare = ModsFolderLayout.StripDisabledPrefix(Path.GetFileName(modFolder));

        return roots
            .OrderByDescending(root => FilesIn(root.Path, skipMetadata: true).Keys.Count(installed.ContainsKey))
            .ThenByDescending(root => PathComparer.AreNamesEqual(root.Name, bare))
            .First();
    }

    private static List<ModUpdateFileChange> Compare(
        string modFolder,
        string rootFolder,
        Dictionary<string, string> installed,
        Dictionary<string, string> incoming,
        ModConfig config,
        out int unchanged)
    {
        var changes = new List<ModUpdateFileChange>();
        unchanged = 0;

        foreach (var (key, relative) in incoming)
        {
            if (!installed.TryGetValue(key, out var existing))
            {
                changes.Add(new ModUpdateFileChange(relative, ModUpdateChangeKind.Added));
                continue;
            }

            var oldPath = Path.Combine(modFolder, existing);

            if (SameContents(oldPath, Path.Combine(rootFolder, relative)))
            {
                unchanged++;
                continue;
            }

            changes.Add(new ModUpdateFileChange(relative, ModUpdateChangeKind.Replaced, MayBeEdited(oldPath, config)));
        }

        changes.AddRange(installed
            .Where(pair => !incoming.ContainsKey(pair.Key))
            .Select(pair => new ModUpdateFileChange(pair.Value, ModUpdateChangeKind.Removed)));

        changes.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.RelativePath, right.RelativePath));

        return changes;
    }

    /// <summary>Whether an <c>.ini</c> was written after XXSM added or last updated the mod, the only sign it was edited.</summary>
    private static bool MayBeEdited(string path, ModConfig config) =>
        path.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)
        && (config.DateUpdated ?? config.DateAdded) is { } installed
        && File.GetLastWriteTimeUtc(path) > installed.UtcDateTime + InstallSlack;

    /// <summary>Every file under a folder, keyed case-insensitively by its path with <c>/</c> separators.</summary>
    private static Dictionary<string, string> FilesIn(string folder, bool skipMetadata)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var path in FileTree.Files(folder))
        {
            var relative = Path.GetRelativePath(folder, path).Replace(Path.DirectorySeparatorChar, '/');

            if (skipMetadata && (relative.StartsWith(MetadataFolder + "/", StringComparison.Ordinal)))
            {
                continue;
            }

            files[relative] = relative;
        }

        return files;
    }

    private static bool SameContents(string left, string right)
    {
        var a = new FileInfo(left);
        var b = new FileInfo(right);

        if (a.Length != b.Length)
        {
            return false;
        }

        using var first = a.OpenRead();
        using var second = b.OpenRead();

        var bufferA = new byte[81920];
        var bufferB = new byte[81920];

        while (true)
        {
            var readA = first.ReadAtLeast(bufferA, bufferA.Length, throwOnEndOfStream: false);
            var readB = second.ReadAtLeast(bufferB, bufferB.Length, throwOnEndOfStream: false);

            if (readA != readB || !bufferA.AsSpan(0, readA).SequenceEqual(bufferB.AsSpan(0, readB)))
            {
                return false;
            }

            if (readA == 0)
            {
                return true;
            }
        }
    }

    /// <summary>Removes a staged update: XXSM's own scratch in its own cache, never the user's files.</summary>
    private static void RemoveScratch(string scratch)
    {
        if (Directory.Exists(scratch))
        {
            Directory.Delete(scratch, recursive: true);
        }
    }

    private static void CopyTree(string source, string destination, bool skipMetadata)
    {
        Directory.CreateDirectory(destination);

        // Every file exactly as named: FilesIn ignores case, and would drop one of two case twins.
        foreach (var path in FileTree.Files(source))
        {
            var relative = Path.GetRelativePath(source, path).Replace(Path.DirectorySeparatorChar, '/');

            if (skipMetadata && relative.StartsWith(MetadataFolder + "/", StringComparison.Ordinal))
            {
                continue;
            }

            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source, relative), target, overwrite: true);
        }
    }
}
