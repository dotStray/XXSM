namespace Xxsm.Core.Ini;

/// <summary>The default <see cref="IIniOriginalsService"/>.</summary>
public sealed class IniOriginalsService(
    IIniFileService files,
    ISavedSettingsService settings,
    IModRepository repository,
    ITrashService trash,
    ILogger logger) : IIniOriginalsService
{
    private const string ConstantsSection = "Constants";
    private const string OriginalSuffix = ".original";
    private const int MaximumOriginals = 500;
    private readonly ILogger _logger = logger.ForContext<IniOriginalsService>();

    /// <inheritdoc />
    public async Task<ModIniChanges> ReadAsync(string modFolder, CancellationToken cancellationToken = default)
    {
        var root = ModInis.Root(modFolder);
        var problems = new List<string>();
        var analyses = await AnalyseAsync(root, problems, cancellationToken).ConfigureAwait(false);

        return new ModIniChanges(root, [.. analyses.Select(analysis => analysis.Changed)], problems);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ChangedMod>> FindAsync(string modsDirectory, CancellationToken cancellationToken = default)
    {
        var inventory = await repository.ScanAsync(modsDirectory, cancellationToken).ConfigureAwait(false);
        var found = new List<ChangedMod>();

        foreach (var mod in inventory.AllMods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!Directory.Exists(OriginalsFolder(mod.Path)))
            {
                continue;
            }

            try
            {
                var changes = await ReadAsync(mod.Path, cancellationToken).ConfigureAwait(false);

                if (changes.HasChanges)
                {
                    found.Add(new ChangedMod(mod, changes));
                }
            }
            catch (ModOperationException ex)
            {
                // The mod went between the scan and the read.
                _logger.Warning(ex, "Could not compare the INIs of {Mod} with their originals", mod.Path);
            }
        }

        return found;
    }

    /// <inheritdoc />
    public async Task<IniRewrite> RevertAsync(string modFolder, IniRevertScope scope, CancellationToken cancellationToken = default)
    {
        var root = ModInis.Root(modFolder);
        var problems = new List<string>();
        var analyses = await AnalyseAsync(root, problems, cancellationToken).ConfigureAwait(false);

        if (problems.Count > 0)
        {
            throw new ModOperationException(
                $"Nothing was put back, because part of this mod could not be read: {string.Join(" ", problems)}", root);
        }

        var planned = new List<IniRewriteFile>();

        foreach (var analysis in analyses)
        {
            var wanted = analysis.Lines
                .Where(line => scope == IniRevertScope.Everything || line.Change.Kind == Kind(scope))
                .ToList();

            if (scope != IniRevertScope.Everything && wanted.Count == 0)
            {
                continue;
            }

            var after = scope == IniRevertScope.Everything
                ? analysis.OriginalBytes
                : IniEditor.Apply(analysis.Current, [.. wanted.Select(line => line.Revert)]);

            planned.Add(new IniRewriteFile(analysis.Path, analysis.Changed.File, analysis.Current.ToBytes(), after, wanted.Count));
        }

        if (planned.Count == 0)
        {
            return new IniRewrite(root, [], []);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var config = await ReadConfigAsync(root, cancellationToken).ConfigureAwait(false);
        var originalsId = await IdentifyOriginalsAsync(root, config, cancellationToken).ConfigureAwait(false);
        var trashed = await TrashCopiesAsync(root, planned, cancellationToken).ConfigureAwait(false);

        await WriteAllAsync(planned, file => file.After, file => file.Before, root).ConfigureAwait(false);

        foreach (var file in planned)
        {
            _logger.Information("Put back {Scope} of {Path} from its kept original {Original}", scope, file.Path, ModInis.OriginalOf(root, file.Path));
        }

        return new IniRewrite(root, planned, trashed) { FolderId = config?.Id, OriginalsId = originalsId };
    }

    /// <inheritdoc />
    public async Task<IniRewrite> UseInGameDefaultsAsync(string modFolder, CancellationToken cancellationToken = default)
    {
        var root = ModInis.Root(modFolder);
        var read = await settings.ReadAsync(root, cancellationToken).ConfigureAwait(false);
        var changing = read.Settings.Where(setting => setting.DiffersFromGame).ToList();

        if (changing.Count == 0)
        {
            return new IniRewrite(root, [], []);
        }

        var before = new Dictionary<string, byte[]>(StringComparer.Ordinal);

        foreach (var file in changing.Select(setting => setting.File).Distinct(StringComparer.Ordinal))
        {
            before[file] = await ReadBytesAsync(ModInis.Resolve(root, file), cancellationToken).ConfigureAwait(false);
        }

        var config = await ReadConfigAsync(root, cancellationToken).ConfigureAwait(false);
        var originalsId = await IdentifyOriginalsAsync(root, config, cancellationToken).ConfigureAwait(false);
        await settings.WriteAsync(
            root,
            [.. changing.Select(setting => new SavedSettingEdit(setting.File, setting.Line, setting.Default, setting.InGame!))],
            cancellationToken).ConfigureAwait(false);

        var written = new List<IniRewriteFile>();

        foreach (var (file, bytes) in before.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var path = ModInis.Resolve(root, file);
            var after = await ReadBytesAsync(path, CancellationToken.None).ConfigureAwait(false);
            written.Add(new IniRewriteFile(path, file, bytes, after, changing.Count(setting => setting.File == file)));
        }

        return new IniRewrite(root, written, []) { FolderId = config?.Id, OriginalsId = originalsId };
    }

    // Reuse one marker across rewrites so undoing a later edit does not invalidate an earlier one.
    private async Task<Guid?> IdentifyOriginalsAsync(string root, ModConfig? config, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(config?.Id))
        {
            return null;
        }

        var existing = await ReadMarkerAsync(root, cancellationToken).ConfigureAwait(false);
        if (existing.HasValue)
        {
            return existing;
        }

        var folder = OriginalsFolder(root);
        var path = Path.Combine(folder, ".undo-id");
        var id = Guid.NewGuid();
        try
        {
            Directory.CreateDirectory(folder);
            await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, true);
            await stream.WriteAsync(id.ToByteArray(), CancellationToken.None).ConfigureAwait(false);
            _logger.Information("Identified kept originals of {Mod} at {Path}", root, path);
            return id;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not identify the kept originals: {ex.Message}", path, ex);
        }
    }

    private static async Task<Guid?> ReadMarkerAsync(string root, CancellationToken cancellationToken)
    {
        var folder = OriginalsFolder(root);
        var marker = new FileInfo(Path.Combine(folder, ".undo-id"));
        try
        {
            if (new DirectoryInfo(Path.Combine(root, ModConfigSchema.DirectoryName)).LinkTarget is not null ||
                new DirectoryInfo(folder).LinkTarget is not null || marker.LinkTarget is not null)
            {
                throw new ModOperationException("Cannot identify kept originals through a link.", marker.FullName);
            }

            return marker.Exists && marker.Length == 16
                ? new Guid(await File.ReadAllBytesAsync(marker.FullName, cancellationToken).ConfigureAwait(false))
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not read the kept originals' identity: {ex.Message}", marker.FullName, ex);
        }
    }

    private async Task<ModConfig?> ReadConfigAsync(string folder, CancellationToken cancellationToken)
    {
        var path = Path.Combine(folder, ModConfigSchema.DirectoryName, ModConfigSchema.FileName);
        if (!PathComparer.TryResolveExisting(path, out _))
        {
            return null;
        }

        var mod = await repository.ReadModAsync(folder, cancellationToken).ConfigureAwait(false);
        return mod.ConfigError is { } error ? throw new ModOperationException(error, folder) : mod.Config;
    }

    /// <inheritdoc />
    public async Task UndoAsync(IniRewrite rewrite, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rewrite);

        cancellationToken.ThrowIfCancellationRequested();
        if (rewrite.IsEmpty)
        {
            return;
        }

        var lookup = rewrite.OriginalsId is { } id
            ? ModFolderLookup.FindMatchingAsync(rewrite.ModFolder,
                async path => await ReadMarkerAsync(path, cancellationToken).ConfigureAwait(false) == id, cancellationToken)
            : ModFolderLookup.FindAsync(rewrite.ModFolder, rewrite.FolderId, ReadConfigAsync, cancellationToken);
        var root = await lookup.ConfigureAwait(false) ?? throw new ModOperationException(
                $"The mod at '{PathDisplay.Show(rewrite.ModFolder)}' is no longer there. Nothing was undone.", rewrite.ModFolder);
        var resolved = rewrite.Files.Select(file => file with { Path = ModInis.Resolve(root, file.File) }).ToList();

        foreach (var file in resolved)
        {
            byte[] now;

            try
            {
                now = await File.ReadAllBytesAsync(file.Path, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ModOperationException(
                    $"{PathDisplay.Show(file.File)} could not be read ({ex.Message}), so nothing was undone.", file.Path, ex);
            }

            if (!now.AsSpan().SequenceEqual(file.After))
            {
                throw new ModOperationException(
                    $"{PathDisplay.Show(file.File)} has changed since, and undoing would lose that change. Nothing was undone.",
                    file.Path);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        await WriteAllAsync(resolved, file => file.Before, file => file.After, root).ConfigureAwait(false);

        _logger.Information("Undid the change to {Count} INIs in {Mod}", resolved.Count, root);
    }

    /// <inheritdoc />
    public Task<IniCarryReport> CarryAsync(string fromModFolder, string toModFolder, CancellationToken cancellationToken = default) =>
        CarryAsync(fromModFolder, toModFolder, write: true, cancellationToken);

    /// <inheritdoc />
    public Task<IniCarryReport> PreviewCarryAsync(string fromModFolder, string toModFolder, CancellationToken cancellationToken = default) =>
        CarryAsync(fromModFolder, toModFolder, write: false, cancellationToken);

    private async Task<IniCarryReport> CarryAsync(string fromModFolder, string toModFolder, bool write, CancellationToken cancellationToken)
    {
        var from = ModInis.Root(fromModFolder);
        var to = ModInis.Root(toModFolder);
        var problems = new List<string>();
        var analyses = await AnalyseAsync(from, problems, cancellationToken).ConfigureAwait(false);
        var applied = new List<IniCarried>();
        var clashed = new List<IniCarried>();
        var replaced = new List<IniCarried>();
        var missing = new List<IniCarried>();
        var otherLeft = new List<string>();
        var planned = new List<(string Path, IniDocument Document, List<IniEdit> Edits)>();

        foreach (var analysis in analyses)
        {
            var file = analysis.Changed.File;

            if (analysis.Changed.HasOtherChanges)
            {
                otherLeft.Add(file);
            }

            var target = Path.Combine(to, file);

            if (!PathComparer.TryResolveExisting(target, out var resolved) || !File.Exists(resolved))
            {
                missing.AddRange(analysis.Lines.Select(line => new IniCarried(file, line.Change, null)));
                continue;
            }

            IniDocument document;

            try
            {
                document = await files.ReadAsync(resolved, ModScanBounds.Default.MaxIniBytes, cancellationToken).ConfigureAwait(false);
            }
            catch (ModOperationException ex)
            {
                problems.Add($"{PathDisplay.Show(file)} in the new version: {ex.Message}");
                continue;
            }

            if (document.Truncated)
            {
                problems.Add($"{PathDisplay.Show(file)} in the new version is larger than {ModScanBounds.Default.MaxIniBytes / (1024 * 1024)} MB and was not changed.");
                continue;
            }

            var lines = Index(document, file);
            var edits = new List<IniEdit>();

            foreach (var (change, identity, _) in analysis.Lines)
            {
                if (!lines.TryGetValue(identity, out var found))
                {
                    missing.Add(new IniCarried(file, change, null));
                    continue;
                }

                var carried = new IniCarried(file, change, found.Value);
                // A clash is only a new author value that is neither the old one nor the user's.
                var clash = !Same(change.Kind, found.Value, change.Original) && !Same(change.Kind, found.Value, change.Current);
                (clash ? clashed : applied).Add(carried);

                if (!Same(change.Kind, found.Value, change.Current))
                {
                    edits.Add(new IniEdit(found.Line, change.Current));
                    replaced.Add(carried);
                }
            }

            if (edits.Count > 0)
            {
                planned.Add((resolved, document, edits));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        foreach (var (path, document, edits) in write ? planned : [])
        {
            var bytes = IniEditor.Apply(document, edits);
            ModInis.KeepOriginal(to, path, _logger);
            await files.WriteAsync(path, bytes, CancellationToken.None).ConfigureAwait(false);
            _logger.Information("Carried {Count} key and default changes from {From} to {Path}", edits.Count, from, path);
        }

        return new IniCarryReport(applied, clashed, replaced, missing, otherLeft, problems);
    }

    /// <summary>The folder holding a mod's kept originals.</summary>
    private static string OriginalsFolder(string modFolder) =>
        Path.Combine(modFolder, ModConfigSchema.DirectoryName, "originals");

    private static IniChangeKind Kind(IniRevertScope scope) =>
        scope == IniRevertScope.Keys ? IniChangeKind.Key : IniChangeKind.Default;

    private static bool Same(IniChangeKind kind, string left, string right) =>
        kind == IniChangeKind.Default
            ? SavedSettingValues.SameNumber(left, right)
            : string.Equals(left, right, StringComparison.Ordinal);

    /// <summary>Each INI with a kept original that differs from it, in name order.</summary>
    private async Task<List<Analysis>> AnalyseAsync(string root, List<string> problems, CancellationToken cancellationToken)
    {
        var folder = OriginalsFolder(root);
        var analyses = new List<Analysis>();

        if (!Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget is not null)
        {
            return analyses;
        }

        List<string> originals;

        try
        {
            originals = [.. Directory.EnumerateFiles(folder, "*" + OriginalSuffix, SearchOption.AllDirectories)
                .Take(MaximumOriginals)
                .Order(StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add($"The kept originals could not be listed: {ex.Message}");
            return analyses;
        }

        foreach (var original in originals)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = Path.GetRelativePath(folder, original)[..^OriginalSuffix.Length].Replace('\\', '/');
            string path;

            try
            {
                path = ModInis.Resolve(root, relative);
            }
            catch (ModOperationException)
            {
                // The mod no longer has this INI; its kept original has nothing to compare with.
                continue;
            }

            try
            {
                var originalBytes = await ReadBytesAsync(original, cancellationToken).ConfigureAwait(false);
                var current = await files.ReadAsync(path, ModScanBounds.Default.MaxIniBytes, cancellationToken).ConfigureAwait(false);

                if (current.Bytes.SequenceEqual(originalBytes))
                {
                    continue;
                }

                if (current.Truncated)
                {
                    problems.Add($"{PathDisplay.Show(relative)} is larger than {ModScanBounds.Default.MaxIniBytes / (1024 * 1024)} MB and was not compared.");
                    continue;
                }

                var author = await files.ReadAsync(original, ModScanBounds.Default.MaxIniBytes, cancellationToken).ConfigureAwait(false);
                analyses.Add(Compare(relative, path, author, current, originalBytes));
            }
            catch (ModOperationException ex)
            {
                problems.Add($"{PathDisplay.Show(relative)}: {ex.Message}");
            }
        }

        return analyses;
    }

    /// <summary>The key and default lines that differ, matched by section and name, and whether anything else does.</summary>
    private static Analysis Compare(string relative, string path, IniDocument author, IniDocument current, byte[] originalBytes)
    {
        var authorLines = Index(author, relative);
        var currentLines = Index(current, relative);
        var lines = new List<ChangedLine>();
        var accounted = new HashSet<int>();

        foreach (var (identity, now) in currentLines.OrderBy(pair => pair.Value.Line.Number))
        {
            if (!authorLines.TryGetValue(identity, out var was))
            {
                continue;
            }

            accounted.Add(now.Line.Number);

            if (!Same(identity.Kind, was.Value, now.Value))
            {
                var revert = new IniEdit(now.Line, was.Line.Value ?? string.Empty)
                {
                    RemoveAssignment = was.Line.Kind == IniLineKind.Directive,
                };
                lines.Add(new ChangedLine(
                    new IniChange(identity.Kind, now.Section, now.Name, was.Value, now.Value), identity, revert));
            }
        }

        var other = author.Lines.Length != current.Lines.Length ||
                    Enumerable.Range(0, current.Lines.Length).Any(index =>
                        !accounted.Contains(current.Lines[index].Number) &&
                        !string.Equals(current.Lines[index].Text, author.Lines[index].Text, StringComparison.Ordinal));

        return new Analysis(
            new ChangedIni(relative, [.. lines.Select(line => line.Change)], other),
            [.. lines],
            path,
            current,
            originalBytes);
    }

    /// <summary>Every key binding line and saved setting in a document, by where it is rather than by line number.</summary>
    private static Dictionary<LineIdentity, IndexedLine> Index(IniDocument document, string relative)
    {
        var index = new Dictionary<LineIdentity, IndexedLine>();
        var sectionSeen = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var section in KeySwapService.Bindings(document, relative))
        {
            var sectionName = section.Section.ToLowerInvariant();
            var sectionOccurrence = sectionSeen[sectionName] = sectionSeen.GetValueOrDefault(sectionName) + 1;
            var fieldSeen = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var field in section.Fields)
            {
                var name = field.Name.ToLowerInvariant();
                var occurrence = fieldSeen[name] = fieldSeen.GetValueOrDefault(name) + 1;
                var line = document.Lines.First(candidate => candidate.Number == field.Line);

                index[new LineIdentity(IniChangeKind.Key, sectionName, sectionOccurrence, name, occurrence)] =
                    new IndexedLine(line, section.Section, field.Name, field.Value);
            }
        }

        foreach (var declaration in SavedSettingsService.Declarations(document))
        {
            index[new LineIdentity(IniChangeKind.Default, ConstantsSection, 1, declaration.Name.ToLowerInvariant(), 1)] =
                new IndexedLine(declaration.Line, ConstantsSection, declaration.Name, declaration.Default ?? "0");
        }

        return index;
    }

    /// <summary>Puts a copy of each INI as it is now into the trash, by way of a scratch folder in <c>.xxsm/</c>.</summary>
    private async Task<List<TrashResult>> TrashCopiesAsync(string root, List<IniRewriteFile> planned, CancellationToken cancellationToken)
    {
        var state = Path.Combine(root, ModConfigSchema.DirectoryName);
        var scratch = Path.Combine(state, $"reverting-{Guid.NewGuid():n}");
        var trashed = new List<TrashResult>();

        try
        {
            foreach (var file in planned)
            {
                var copy = Path.Combine(scratch, file.File);
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                await File.WriteAllBytesAsync(copy, file.Before, cancellationToken).ConfigureAwait(false);

                var result = await trash.TrashAsync(copy, state, cancellationToken).ConfigureAwait(false);
                trashed.Add(result);
                _logger.Information("Put a copy of {Path} as it was before the revert in the trash at {Trash}", file.Path, result.TrashedPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModOperationException)
        {
            throw new ModOperationException(
                $"A copy of the INI as it is could not be kept before putting the original back ({ex.Message}), so nothing was put back.",
                root,
                ex);
        }
        finally
        {
            OwnScratch.TryDeleteFolder(scratch, _logger);
        }

        return trashed;
    }

    /// <summary>Writes each file; if one fails, those already written get their previous contents back.</summary>
    private async Task WriteAllAsync(
        IReadOnlyList<IniRewriteFile> planned, Func<IniRewriteFile, byte[]> contents, Func<IniRewriteFile, byte[]> previous, string root)
    {
        var done = new List<IniRewriteFile>();

        try
        {
            foreach (var file in planned)
            {
                await files.WriteAsync(file.Path, contents(file), CancellationToken.None).ConfigureAwait(false);
                done.Add(file);
            }
        }
        catch (ModOperationException)
        {
            foreach (var file in done)
            {
                try
                {
                    await files.WriteAsync(file.Path, previous(file), CancellationToken.None).ConfigureAwait(false);
                }
                catch (ModOperationException ex)
                {
                    _logger.Error(ex, "Could not put {Path} back as it was after a failed write in {Mod}", file.Path, root);
                }
            }

            throw;
        }
    }

    private static async Task<byte[]> ReadBytesAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            return await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not read '{PathDisplay.Show(path)}': {ex.Message}", path, ex);
        }
    }

    /// <summary>Where a line is: its kind, its section and which of that name, its name and which of that name.</summary>
    private readonly record struct LineIdentity(IniChangeKind Kind, string Section, int SectionOccurrence, string Name, int Occurrence);

    private sealed record IndexedLine(IniLine Line, string Section, string Name, string Value);

    private sealed record ChangedLine(IniChange Change, LineIdentity Identity, IniEdit Revert);

    private sealed record Analysis(ChangedIni Changed, IReadOnlyList<ChangedLine> Lines, string Path, IniDocument Current, byte[] OriginalBytes);
}

