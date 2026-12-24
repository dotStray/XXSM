namespace Xxsm.Packs.Sorting;

public sealed partial class SortRunner
{

    /// <inheritdoc />
    public async Task<SortUndoResult> UndoAsync(
        string modsDirectory,
        string? runId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        var root = PathComparer.Normalize(modsDirectory);
        var entries = await journal.ReadAsync(root, cancellationToken).ConfigureAwait(false);
        var runs = await journal.ListRunsAsync(root, cancellationToken).ConfigureAwait(false);

        var run = runId is { Length: > 0 }
            ? runs.FirstOrDefault(candidate => string.Equals(candidate.RunId, runId, StringComparison.Ordinal))
              ?? throw new ModOperationException(
                  $"There is no sort run '{runId}' in the journal at " +
                  $"'{journal.GetJournalPath(root)}'.",
                  root)
            : runs.FirstOrDefault(candidate => !candidate.IsFullyUndone)
              ?? throw new ModOperationException(
                  "There is no sort run left to undo in this Mods folder.", root);

        var moves = entries
            .Where(entry => entry.Kind == SortJournalEntryKind.Move &&
                            string.Equals(entry.RunId, run.RunId, StringComparison.Ordinal))
            .Reverse()
            .ToList();

        var outcomes = new List<SortUndoOutcome>(moves.Count);
        var journalled = new List<SortJournalEntry>();
        var undoRunId = Guid.NewGuid().ToString("n")[..12];

        try
        {
            foreach (var move in moves)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // A place outside the Mods folder, from an edited journal, is left alone.
                if (!UntrustedLocation.TryResolveInside(root, move.To, out var recorded)
                    || !UntrustedLocation.TryResolveInside(root, move.From, out var original))
                {
                    outcomes.Add(new SortUndoOutcome(
                        move.To,
                        move.From,
                        false,
                        "The sort's record names a place outside your Mods folder, so it was left alone."));
                    continue;
                }

                string? current;
                try
                {
                    current = await ModFolderLookup.FindAsync(recorded, move.FolderId, configs.ReadAsync, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (ModOperationException ex)
                {
                    outcomes.Add(new SortUndoOutcome(move.To, move.From, false, ex.Message));
                    _logger.Warning(ex, "Could not identify the sorted mod at {Mod}", recorded);
                    continue;
                }

                if (current is null)
                {
                    outcomes.Add(new SortUndoOutcome(
                        move.To,
                        move.From,
                        false,
                        "It is no longer there — it has been moved, renamed or deleted since the sort."));
                    continue;
                }

                var originalParent = Path.GetDirectoryName(original)!;
                var currentName = Path.GetFileName(current);
                var prefix = currentName[..ModsFolderLayout.DisabledPrefixLength(currentName)];
                var originalName = prefix + ModsFolderLayout.StripDisabledPrefix(Path.GetFileName(original));
                var destination = Path.Combine(originalParent, originalName);

                // A mod sorted into a folder of its own name: undo may remove that folder, if it holds only this mod.
                var parent = Path.GetDirectoryName(current)!;
                var isOwnCharacterFolder = PathComparer.AreSameOnDisk(parent, original) ||
                    (UntrustedLocation.TryResolveInside(root, move.CreatedFolder, out var created) &&
                     PathComparer.AreSameOnDisk(parent, created));
                string? Obstacle(string path) => PathComparer.TryResolveExisting(path, out var existing) &&
                    !(isOwnCharacterFolder && PathComparer.AreSameOnDisk(parent, existing) &&
                      Directory.EnumerateFileSystemEntries(parent).Count() == 1) ? existing : null;

                var occupied = Obstacle(destination) ?? (PathComparer.AreEqual(original, destination) ? null : Obstacle(original));
                if (occupied is not null)
                {
                    outcomes.Add(new SortUndoOutcome(
                        move.To,
                        move.From,
                        false,
                        $"Something else is at '{PathDisplay.Show(Relative(root, occupied))}' now. XXSM will not overwrite it."));
                    continue;
                }

                try
                {
                    var result = await files
                        .MoveAsync(current, originalParent, originalName, cancellationToken)
                        .ConfigureAwait(false);

                    outcomes.Add(new SortUndoOutcome(Relative(root, current), Relative(root, result.ToPath), true, null));

                    journalled.Add(new SortJournalEntry
                    {
                        RunId = undoRunId,
                        At = time.GetUtcNow(),
                        Kind = SortJournalEntryKind.Undo,
                        FolderId = move.FolderId,
                        From = Relative(root, current),
                        To = Relative(root, result.ToPath),
                        Undoes = run.RunId,
                    });
                }
                catch (ModOperationException ex)
                {
                    outcomes.Add(new SortUndoOutcome(move.To, move.From, false, ex.Message));
                    _logger.Warning(ex, "Could not undo the move of {Mod}", current);
                }
            }
        }
        finally
        {
            // Written even when stopped part-way, so nothing is offered for undo twice.
            await journal.AppendAsync(root, journalled, CancellationToken.None).ConfigureAwait(false);
        }

        RemoveFoldersTheRunCreated(root, moves);

        _logger.Information(
            "Undid sort run {RunId}: {Restored} of {Moves} mods put back",
            run.RunId,
            journalled.Count,
            moves.Count);

        return new SortUndoResult
        {
            RunId = run.RunId,
            Outcomes = outcomes,
        };
    }

    /// <summary>Removes the character folders the undone run created, non-recursively, once empty.</summary>
    private void RemoveFoldersTheRunCreated(string root, IReadOnlyList<SortJournalEntry> moves)
    {
        foreach (var name in moves
                     .Select(move => move.CreatedFolder)
                     .Where(folder => folder is { Length: > 0 })
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!UntrustedLocation.TryResolveInside(root, name, out var folder))
            {
                _logger.Warning("Not removing {Folder}: the sort's record names it outside the Mods folder {Root}", name, root);
                continue;
            }

            try
            {
                if (!PathComparer.TryResolveExisting(folder, out var existing) ||
                    !Directory.Exists(existing) ||
                    Directory.EnumerateFileSystemEntries(existing).Any())
                {
                    continue;
                }

                Directory.Delete(existing, recursive: false);

                _logger.Information("Removed {Folder}, which this run had created", existing);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Never worth failing an undo over: every mod is already back.
                _logger.Warning(ex, "Could not remove the empty character folder {Folder}", folder);
            }
        }
    }
}
