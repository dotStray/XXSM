namespace Xxsm.Packs.Characters;

public sealed partial class CharacterEditor
{

    /// <inheritdoc />
    public async Task<CharacterDeleteResult> DeleteAsync(
        GameData data,
        string internalName,
        string modsDirectory,
        string? rehomeTo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        var variant = Require(data, internalName);

        if (variant.Origin != VariantOrigin.Custom)
        {
            throw new ModOperationException(
                $"'{variant.DisplayName}' came from the pack, so it cannot be deleted. " +
                "Hide it instead, which removes it from the grid and deletes nothing.",
                internalName);
        }

        var destinationName = ModsFolderLayout.UnsortedFolderName;

        if (rehomeTo is { Length: > 0 })
        {
            var target = data.Find(rehomeTo)
                ?? throw new ModOperationException(
                    $"There is no character called '{rehomeTo}' to move " +
                    $"{variant.DisplayName}'s mods to.",
                    rehomeTo);

            if (PathComparer.AreNamesEqual(target.InternalName, variant.InternalName))
            {
                throw new ModOperationException(
                    $"'{variant.DisplayName}'s mods cannot be moved to itself.", internalName);
            }

            destinationName = target.ModFilesName;
        }

        var inventory = await mods.ScanAsync(modsDirectory, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var folder = inventory.VariantFolders
            .FirstOrDefault(candidate => PathComparer.AreNamesEqual(candidate.Name, variant.ModFilesName));

        var diagnostics = new List<Diagnostic>();
        var moved = new List<string>();
        var moves = new List<RehomedMod>();

        CharacterDeletion? deletion;
        bool removed;

        try
        {
            if (folder is { Mods.Count: > 0 })
            {
                var destination = PathComparer.Join(modsDirectory, destinationName);

                foreach (var mod in folder.Mods)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var result = await modFiles.MoveAsync(mod.Path, destination, cancellationToken: cancellationToken)
                        .ConfigureAwait(false);

                    moved.Add(mod.Name);
                    moves.Add(new RehomedMod(mod.Path, result.ToPath));

                    if (result.DisambiguatedFromName is { Length: > 0 } original)
                    {
                        diagnostics.Add(new Diagnostic(
                            DiagnosticSeverity.Info,
                            CharacterDiagnosticCodes.ModRehomed,
                            $"'{PathDisplay.Show(original)}' was already taken under {destinationName}, so the mod moved " +
                            $"there as '{result.ToName}'."));
                    }
                }
            }

            (deletion, removed) = await RemoveEntryAsync(data, variant, moves, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (moves.Count > 0)
        {
            // The overlay did not commit. Undo only the moves, even when cancellation interrupted them.
            var entry = Variants(data.Overlay)[variant.InternalName];
            var rollback = DeletionOf(data, variant, entry, data.Overlay, moves) with { CharacterRestored = true };
            var result = await RestoreDeletedAsync(data, rollback, null, CancellationToken.None).ConfigureAwait(false);
            if (!result.IsComplete)
            {
                var record = await WriteDeletionAsync(result.Remaining, null, CancellationToken.None).ConfigureAwait(false);
                var failures = string.Join(Environment.NewLine, result.Skipped.Select(skip => $"{PathDisplay.Show(skip.Path)}: {skip.Reason}"));
                var recovery = record is null ? "Could not save the undo record." : $"Undo record: {PathDisplay.Show(record)}";
                throw new ModOperationException(
                    $"{ex.Message} Some mods could not be moved back: {failures}{Environment.NewLine}{recovery}", internalName, ex);
            }

            throw;
        }

        _logger.Information(
            "Deleted custom character {InternalName} from {GameId}; {Count} mods re-homed to {Destination}",
            internalName,
            data.GameId,
            moved.Count,
            destinationName);

        string? recordPath = null;

        if (deletion is not null)
        {
            // Not cancellable: the character is already gone, and the record is the only way back.
            recordPath = await WriteDeletionAsync(deletion, path: null, CancellationToken.None).ConfigureAwait(false);

            if (recordPath is null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    CharacterDiagnosticCodes.RestoreRecordNotWritten,
                    $"'{variant.DisplayName}' was deleted, but the record for undoing it later could not be " +
                    "saved. It can still be undone from this window until it is closed."));
            }
        }

        return new CharacterDeleteResult
        {
            InternalName = internalName,
            Changed = removed,
            RehomedTo = moved.Count == 0 ? null : destinationName,
            RehomedMods = moved,
            Diagnostics = diagnostics,
            Deletion = deletion,
            RestoreRecordPath = recordPath,
        };
    }

    private Task<(CharacterDeletion?, bool)> RemoveEntryAsync(
        GameData data, MergedVariant variant, List<RehomedMod> moves, CancellationToken cancellationToken)
    {
        var internalName = variant.InternalName;
        return overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var variants = Variants(overlay);
                var taken = variants.TryGetValue(internalName, out var entry)
                    ? DeletionOf(data, variant, entry, overlay, moves)
                    : null;
                var gone = variants.Remove(internalName);

                var updated = ClearHashes(overlay with { GameId = data.GameId, Variants = variants }, internalName);

                if (updated.DeclinedAdoptions is { Count: > 0 } declined
                    && declined.Keys.Any(key => PathComparer.AreNamesEqual(key, internalName)))
                {
                    updated = updated with
                    {
                        DeclinedAdoptions = declined
                            .Where(pair => !PathComparer.AreNamesEqual(pair.Key, internalName))
                            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase),
                    };
                }

                return OverlayUpdate.Write(updated, (taken, gone));
            },
            cancellationToken);
    }

    /// <inheritdoc />
    public async Task<CharacterRestoreResult> RestoreDeletedAsync(
        GameData data,
        CharacterDeletion deletion,
        string? recordPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(deletion);

        if (!string.Equals(deletion.GameId, data.GameId, StringComparison.OrdinalIgnoreCase))
        {
            throw new ModOperationException(
                $"'{deletion.DisplayName}' was deleted from {deletion.GameId}, not {data.GameId}. " +
                "Switch to that game to bring it back.",
                deletion.InternalName);
        }

        if (!deletion.CharacterRestored)
        {
            await RestoreEntryAsync(data, deletion, cancellationToken).ConfigureAwait(false);
        }

        var restored = new List<string>();
        var skipped = new List<CharacterRestoreSkip>();
        var remaining = new List<RehomedMod>();
        var diagnostics = new List<Diagnostic>();

        foreach (var move in deletion.Moves)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!PathComparer.TryResolveExisting(move.MovedTo, out var current) || !Directory.Exists(current))
            {
                skipped.Add(new CharacterRestoreSkip(
                    move.MovedTo,
                    $"'{PathDisplay.Show(move.MovedTo)}' is not there any more — it was moved, renamed or deleted since — " +
                    "so it could not be moved back."));
                remaining.Add(move);
                continue;
            }

            try
            {
                var result = await modFiles
                    .MoveAsync(
                        current,
                        Path.GetDirectoryName(move.OriginalPath)!,
                        Path.GetFileName(move.OriginalPath),
                        cancellationToken)
                    .ConfigureAwait(false);

                restored.Add(result.ToPath);

                if (result.DisambiguatedFromName is { Length: > 0 } wanted)
                {
                    diagnostics.Add(new Diagnostic(
                        DiagnosticSeverity.Info,
                        CharacterDiagnosticCodes.ModRehomed,
                        $"'{PathDisplay.Show(wanted)}' was already taken, so the mod came back as '{Path.GetFileName(result.ToPath)}'."));
                }
            }
            catch (ModOperationException exception)
            {
                skipped.Add(new CharacterRestoreSkip(move.MovedTo, exception.Message));
                remaining.Add(move);
            }
        }

        var left = deletion with { CharacterRestored = true, Moves = remaining };

        if (recordPath is { Length: > 0 })
        {
            if (remaining.Count == 0)
            {
                TryDeleteRecord(recordPath);
            }
            else
            {
                await WriteDeletionAsync(left, recordPath, CancellationToken.None).ConfigureAwait(false);
            }
        }

        _logger.Information(
            "Restored deleted character {InternalName} for {GameId}: {Restored} mods moved back, {Skipped} could not be",
            deletion.InternalName,
            data.GameId,
            restored.Count,
            skipped.Count);

        return new CharacterRestoreResult
        {
            InternalName = deletion.InternalName,
            DisplayName = deletion.DisplayName,
            RestoredMods = restored,
            Skipped = skipped,
            Diagnostics = diagnostics,
            Remaining = left,
        };
    }

    /// <inheritdoc />
    public async Task<CharacterDeletion> ReadDeletionAsync(string recordPath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(recordPath);

        if (!PathComparer.TryResolveExisting(recordPath, out var resolved) || !File.Exists(resolved))
        {
            throw new ModOperationException(
                $"There is no deleted-character record at '{PathDisplay.Show(recordPath)}'. It may already have been restored.",
                recordPath);
        }

        try
        {
            await using var stream = File.OpenRead(resolved);

            return await JsonSerializer
                       .DeserializeAsync(stream, PackJsonContext.Default.CharacterDeletion, cancellationToken)
                       .ConfigureAwait(false)
                   ?? throw new ModOperationException($"'{PathDisplay.Show(resolved)}' is empty, so there is nothing to restore.", resolved);
        }
        catch (JsonException ex)
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(resolved)}' is not a deleted-character record XXSM can read: {ex.Message}", resolved, ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not read '{PathDisplay.Show(resolved)}': {ex.Message}", resolved, ex);
        }
    }

    /// <summary>Puts a deleted character's overlay entry and hashes back. Refuses to overwrite.</summary>
    private async Task RestoreEntryAsync(GameData data, CharacterDeletion deletion, CancellationToken cancellationToken)
    {
        await overlays.UpdateAsync(
            data.GameId,
            overlay =>
            {
                var variants = Variants(overlay);

                if (variants.ContainsKey(deletion.InternalName))
                {
                    var holder = data.Find(deletion.InternalName)?.DisplayName ?? deletion.InternalName;

                    throw new ModOperationException(
                        $"'{holder}' now uses the id '{deletion.InternalName}', so '{deletion.DisplayName}' cannot come " +
                        "back under it. Nothing was changed.",
                        deletion.InternalName);
                }

                variants[deletion.InternalName] = deletion.Entry;

                var updated = overlay with { GameId = data.GameId, Variants = variants };

                if (deletion.AddedHashes.Count > 0 || deletion.RemovedHashes.Count > 0 || deletion.HashMode is not null)
                {
                    var hashes = overlay.Hashes ?? new OverlayHashes();
                    var add = new List<PackHashEntry>(hashes.Add ?? []);
                    var remove = new List<PackHashEntry>(hashes.Remove ?? []);
                    add.AddRange(deletion.AddedHashes);
                    remove.AddRange(deletion.RemovedHashes);

                    var modes = new Dictionary<string, HashMergeMode>(
                        hashes.VariantModes ?? new Dictionary<string, HashMergeMode>(), StringComparer.OrdinalIgnoreCase);

                    if (deletion.HashMode is { } mode)
                    {
                        modes[deletion.InternalName] = mode;
                    }

                    updated = updated with
                    {
                        Hashes = hashes with
                        {
                            Add = add.Count > 0 ? add : null,
                            Remove = remove.Count > 0 ? remove : null,
                            VariantModes = modes.Count > 0 ? modes : null,
                        },
                    };
                }

                if (deletion.DeclinedAdoption is { Count: > 0 } declined)
                {
                    var adoptions = new Dictionary<string, IReadOnlyList<string>>(
                        overlay.DeclinedAdoptions ?? new Dictionary<string, IReadOnlyList<string>>(),
                        StringComparer.OrdinalIgnoreCase)
                    {
                        [deletion.InternalName] = declined,
                    };

                    updated = updated with { DeclinedAdoptions = adoptions };
                }

                return OverlayUpdate.Write(updated, true);
            },
            cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Restored the overlay entry of deleted character {InternalName} ({DisplayName}) for {GameId}",
            deletion.InternalName,
            deletion.DisplayName,
            data.GameId);
    }

    private CharacterDeletion DeletionOf(
        GameData data, MergedVariant variant, OverlayVariant entry, PackOverlay overlay, List<RehomedMod> moves)
    {
        var name = variant.InternalName;
        var hashes = overlay.Hashes;

        return new CharacterDeletion
        {
            GameId = data.GameId,
            InternalName = name,
            DisplayName = variant.DisplayName,
            DeletedAt = time.GetUtcNow(),
            Entry = entry,
            AddedHashes = [.. (hashes?.Add ?? []).Where(hash => PathComparer.AreNamesEqual(hash.Variant, name))],
            RemovedHashes = [.. (hashes?.Remove ?? []).Where(hash => PathComparer.AreNamesEqual(hash.Variant, name))],
            HashMode = hashes?.VariantModes?
                .Where(pair => PathComparer.AreNamesEqual(pair.Key, name))
                .Select(pair => (HashMergeMode?)pair.Value)
                .FirstOrDefault(),
            DeclinedAdoption = overlay.DeclinedAdoptions?
                .Where(pair => PathComparer.AreNamesEqual(pair.Key, name))
                .Select(pair => pair.Value)
                .FirstOrDefault(),
            Moves = moves,
        };
    }

    /// <summary>Writes a deletion's record, new or over its old file; null when it could not (logged).</summary>
    private async Task<string?> WriteDeletionAsync(CharacterDeletion deletion, string? path, CancellationToken cancellationToken)
    {
        var destination = path ?? Path.Combine(
            paths.StateDirectory,
            DeletionsDirectoryName,
            SafeFileName(deletion.GameId),
            SafeFileName(deletion.InternalName) + "-" +
            deletion.DeletedAt.ToString("yyyyMMdd'T'HHmmssfff", CultureInfo.InvariantCulture) + ".json");

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);

            await AtomicFile.WriteAsync(
                    destination,
                    (stream, token) => JsonSerializer.SerializeAsync(stream, deletion, PackJsonContext.Default.CharacterDeletion, token),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Could not write the restore record for {InternalName} at {Path}", deletion.InternalName, destination);
            return null;
        }

        _logger.Information(
            "Recorded deleted character {InternalName} for undo at {Path}", deletion.InternalName, destination);

        return destination;
    }

    private void TryDeleteRecord(string path)
    {
        // Only a record in XXSM's own folder: the path can come from the command line.
        if (!UntrustedLocation.IsSameOrUnderExactly(Path.Combine(paths.StateDirectory, DeletionsDirectoryName), path))
        {
            _logger.Warning("Not removing {Path}: it is not in XXSM's own record folder", path);
            return;
        }

        try
        {
            // File.Delete on purpose: XXSM's own bookkeeping, not user content.
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Restored everything but could not remove the spent record {Path}", path);
        }
    }

    private static string SafeFileName(string value) =>
        string.Concat(value.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
