namespace Xxsm.Packs.Sorting;

/// <summary>The default <see cref="ISortRunner"/>.</summary>
public sealed partial class SortRunner(
    IModRepository repository,
    IModSignalExtractor signals,
    IModSorter sorter,
    IModFileOperations files,
    IModConfigStore configs,
    IModFiling filing,
    ISortJournal journal,
    TimeProvider time,
    ILogger logger) : ISortRunner
{
    private readonly IModSignalExtractor _signals = signals;
    private readonly ILogger _logger = logger.ForContext<SortRunner>();

    /// <inheritdoc />
    public async Task<SortKeepResult> KeepAsync(
        IReadOnlyList<SortRunRow> rows,
        GameData gameData,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(gameData);

        var remembered = new List<SortRunRow>();
        var notRemembered = new List<SortRunRow>();
        var failures = new List<SortKeepFailure>();

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!row.WillMove)
            {
                continue;
            }

            if (UnsortedMods.CharacterFor(row.Mod.VariantFolderName, gameData) is not { } character)
            {
                notRemembered.Add(row);
                continue;
            }

            try
            {
                await filing.RememberAsync(row.Mod.Path, character.InternalName, cancellationToken)
                    .ConfigureAwait(false);

                remembered.Add(row);
            }
            catch (ModOperationException ex)
            {
                // One mod whose metadata cannot be written must not cost the others.
                failures.Add(new SortKeepFailure(row, ex.Message));
                _logger.Warning(ex, "Could not remember {Mod} as kept where it is", row.Mod.Path);
            }
        }

        return new SortKeepResult
        {
            Remembered = remembered,
            NotRemembered = notRemembered,
            Failures = failures,
        };
    }

    /// <inheritdoc />
    public async Task<SortRunPlan> PlanAsync(
        string modsDirectory,
        GameData gameData,
        SortSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(gameData);

        var inventory = await repository.ScanAsync(modsDirectory, cancellationToken).ConfigureAwait(false);

        // Built once for the whole run: it is the expensive part.
        var index = SortIndex.Build(gameData, settings);
        var diagnostics = new List<Diagnostic>(inventory.Diagnostics);
        var rows = new List<SortRunRow>(inventory.ModCount);

        foreach (var folder in inventory.VariantFolders)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var decided = new List<DecidedMod>(folder.Mods.Count);

            foreach (var mod in folder.Mods)
            {
                decided.Add(await DecideAsync(mod, index, diagnostics, cancellationToken).ConfigureAwait(false));
            }

            // A folder of one character's mods that is not a character folder is an archive: it moves whole.
            if (WrapperDestination(folder, decided, gameData) is { Length: > 0 } destination)
            {
                var wrapper = await repository.ReadModAsync(folder.Path, cancellationToken).ConfigureAwait(false);

                rows.Add(BuildWrapperRow(wrapper, decided, destination));
                continue;
            }

            foreach (var (mod, decision) in decided)
            {
                rows.Add(BuildRow(mod, decision, gameData));
            }
        }

        foreach (var mod in inventory.UnfiledMods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (_, decision) = await DecideAsync(mod, index, diagnostics, cancellationToken).ConfigureAwait(false);

            rows.Add(BuildRow(mod, decision, gameData));
        }

        var plan = new SortRunPlan
        {
            ModsDirectory = inventory.ModsDirectory,
            GameId = gameData.GameId,
            Rows = rows,
            Diagnostics = diagnostics,
        };

        _logger.Information(
            "Planned a sort of {ModsDirectory}: {Rows} mods, {Moves} would move",
            plan.ModsDirectory,
            rows.Count,
            plan.Moves.Count);

        return plan;
    }

    /// <inheritdoc />
    public async Task<SortRunResult> ApplyAsync(
        string modsDirectory,
        IReadOnlyList<SortRunRow> rows,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(rows);

        var root = PathComparer.Normalize(modsDirectory);
        var runId = Guid.NewGuid().ToString("n")[..12];
        var startedAt = time.GetUtcNow();
        var outcomes = new List<SortRunOutcome>(rows.Count);
        var journalled = new List<SortJournalEntry>();

        // A mod named like its destination folder moves first, before others are filed into it.
        var ordered = rows
            .OrderByDescending(row => row.WillMove && PathComparer.AreEqual(
                row.Mod.Path,
                Path.Combine(root, row.DestinationFolderName)))
            .ToList();

        try
        {
            foreach (var row in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!row.WillMove)
                {
                    continue;
                }

                var destination = Path.Combine(root, row.DestinationFolderName);

                // Asked before the move: afterwards the folder always exists, even when built around the mod itself.
                var created = !PathComparer.TryResolveExisting(destination, out var existing) ||
                              !Directory.Exists(existing) || PathComparer.AreSameOnDisk(row.Mod.Path, existing);

                try
                {
                    var result = await files
                        .MoveAsync(row.Mod.Path, destination, name: null, cancellationToken)
                        .ConfigureAwait(false);

                    outcomes.Add(new SortRunOutcome(row, result, null));

                    if (!result.Changed)
                    {
                        continue;
                    }

                    journalled.Add(new SortJournalEntry
                    {
                        RunId = runId,
                        At = time.GetUtcNow(),
                        Kind = SortJournalEntryKind.Move,
                        FolderId = row.Mod.Config?.Id,
                        From = Relative(root, result.FromPath),
                        To = Relative(root, result.ToPath),
                        Decision = row.Decision with { Root = Relative(root, result.ToPath) },
                        CreatedFolder = created ? row.DestinationFolderName : null,
                    });

                    var saved = await RecordSortResultAsync(result.ToPath, row, startedAt, cancellationToken)
                        .ConfigureAwait(false);
                    if (saved is not null)
                    {
                        journalled[^1] = journalled[^1] with { FolderId = saved.Id };
                    }
                }
                catch (ModOperationException ex)
                {
                    // One mod that cannot move must not cost the others.
                    outcomes.Add(new SortRunOutcome(row, null, ex.Message));
                    _logger.Warning(ex, "Could not move {Mod} to {Destination}", row.Mod.Path, destination);
                }
            }
        }
        finally
        {
            // Written even when stopped part-way: it is what makes the run undoable.
            await journal.AppendAsync(root, journalled, CancellationToken.None).ConfigureAwait(false);
        }

        _logger.Information(
            "Sort run {RunId} moved {Moved} of {Rows} mods in {ModsDirectory}",
            runId,
            journalled.Count,
            rows.Count,
            root);

        return new SortRunResult
        {
            RunId = runId,
            At = startedAt,
            Outcomes = outcomes,
        };
    }

    private static string Relative(string root, string path) =>
        PathComparer.TryGetRelativePath(root, path) ?? PathComparer.Normalize(path);

    /// <summary>Writes the audit trail into the mod's own <c>.xxsm/mod.json</c>; a failure is not fatal.</summary>
    private async Task<ModConfig?> RecordSortResultAsync(
        string modPath, SortRunRow row, DateTimeOffset at, CancellationToken cancellationToken)
    {
        try
        {
            return await configs.UpdateAsync(
                    modPath,
                    config => config with
                    {
                        SortResult = new ModSortResult
                        {
                            DecidedBy = row.Decision.DecidedBy.ToString().ToLowerInvariant(),
                            Confidence = Math.Round(row.Decision.Confidence, 4, MidpointRounding.AwayFromZero),
                            MatchedVariant = row.Decision.VariantId,
                            RunnerUp = row.Decision.RunnerUpVariantId,
                            ExtractedHashes = row.Decision.ExtractedHashes,
                            SortedAt = at,
                            VariantIsUncertain = row.VariantIsUncertain,
                        },
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ModOperationException ex)
        {
            _logger.Warning(
                ex,
                "Moved {Mod} but could not record why in its {File}",
                modPath,
                Path.Combine(ModConfigSchema.DirectoryName, ModConfigSchema.FileName));
            return null;
        }
    }
}
