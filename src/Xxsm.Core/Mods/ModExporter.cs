namespace Xxsm.Core.Mods;

/// <summary>The default <see cref="IModExporter"/>.</summary>
public sealed class ModExporter(IModRepository repository, TimeProvider time, ILogger logger) : IModExporter
{
    private const int MaximumDepth = 16;
    private readonly ILogger _logger = logger.ForContext<ModExporter>();

    /// <inheritdoc />
    public async Task<ModExportPlan> PlanAsync(
        string modsDirectory, ModExportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        var inventory = await repository.ScanAsync(modsDirectory, cancellationToken).ConfigureAwait(false);
        var mods = inventory.AllMods.Where(mod => !options.EnabledOnly || mod.IsEnabled).ToList();
        var fileCount = 0;
        var changedIniMods = 0;
        long bytes = 0;

        foreach (var mod in mods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                foreach (var file in Files(mod.Path, options))
                {
                    fileCount++;
                    bytes += Length(Source(mod.Path, file, options));
                }

                if (HasChangedIni(mod.Path))
                {
                    changedIniMods++;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ModOperationException(
                    $"Could not read '{PathDisplay.Show(mod.Path)}' to export it: {ex.Message}", mod.Path, ex);
            }
        }

        var (targets, renamed) = PlaceCopies(inventory.ModsDirectory, mods, options);

        return new ModExportPlan
        {
            ModsDirectory = inventory.ModsDirectory,
            Options = options,
            Mods = mods,
            Targets = targets,
            RenamedCount = renamed,
            SkippedDisabledCount = inventory.ModCount - mods.Count,
            FileCount = fileCount,
            TotalBytes = bytes,
            ChangedIniModCount = changedIniMods,
        };
    }

    /// <inheritdoc />
    public async Task<ModExportResult> ExportAsync(
        ModExportPlan plan,
        string destinationParent,
        IProgress<ModExportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationParent);

        if (!PathComparer.TryResolveExisting(destinationParent, out var parent) || !Directory.Exists(parent))
        {
            throw new ModOperationException(
                $"The folder '{PathDisplay.Show(destinationParent)}' does not exist. Choose a folder to put the export in.",
                destinationParent);
        }

        if (PathComparer.IsSameOrUnder(plan.ModsDirectory, parent))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(parent)}' is inside the Mods folder. An export there would be loaded by the game as a " +
                "second copy of every mod; choose a folder outside it.",
                parent);
        }

        // Made in a working folder no one else can have chosen, renamed only once complete.
        var working = Path.Combine(parent, $".xxsm-export-{Guid.NewGuid():n}");
        var name = ExportName(plan.ModsDirectory);
        var created = false;
        string target;
        var filesDone = 0;
        long bytesDone = 0;

        try
        {
            if (Path.Exists(working))
            {
                throw new IOException($"'{PathDisplay.Show(working)}' already exists.");
            }

            Directory.CreateDirectory(working);
            created = true;

            for (var index = 0; index < plan.Mods.Count; index++)
            {
                var mod = plan.Mods[index];
                var destination = Path.Combine(working, plan.Targets[index]);

                progress?.Report(new ModExportProgress(index, plan.Mods.Count, bytesDone, plan.TotalBytes, mod.DisplayName));

                foreach (var file in Files(mod.Path, plan.Options))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var copyTo = Path.Combine(destination, Path.GetRelativePath(mod.Path, file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copyTo)!);

                    bytesDone += await CopyAsync(Source(mod.Path, file, plan.Options), copyTo, cancellationToken).ConfigureAwait(false);
                    filesDone++;
                }

                Directory.CreateDirectory(destination);
            }

            cancellationToken.ThrowIfCancellationRequested();
            target = MoveToFreeName(working, parent, name);
        }
        catch (OperationCanceledException)
        {
            RemovePartial(working, created);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            RemovePartial(working, created);

            throw new ModOperationException(
                $"The export stopped: {ex.Message}. Nothing in the Mods folder was changed, and the " +
                $"half-made copy at '{PathDisplay.Show(working)}' has been removed.",
                working,
                ex);
        }

        progress?.Report(new ModExportProgress(plan.Mods.Count, plan.Mods.Count, bytesDone, plan.TotalBytes, null));

        _logger.Information(
            "Exported {Mods} mods ({Files} files, {Bytes} bytes) from {ModsDirectory} to {Target}",
            plan.Mods.Count,
            filesDone,
            bytesDone,
            plan.ModsDirectory,
            target);

        return new ModExportResult(target, plan.Mods.Count, filesDone, bytesDone);
    }

    /// <summary>Where each mod goes in the copy; names clashing in one folder, ignoring case, get a number.</summary>
    private static (IReadOnlyList<string> Targets, int Renamed) PlaceCopies(
        string modsDirectory, List<InstalledMod> mods, ModExportOptions options)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targets = new List<string>(mods.Count);
        var renamed = 0;

        foreach (var mod in mods)
        {
            var relative = PathComparer.Normalize(
                PathComparer.TryGetRelativePath(modsDirectory, mod.Path) ?? mod.FolderName).Trim('/');
            var cut = relative.LastIndexOf('/');
            var folder = options.OneFolder || cut < 0 ? string.Empty : relative[..cut];
            var name = cut < 0 ? relative : relative[(cut + 1)..];

            name = options.Switching switch
            {
                ModExportSwitching.AllOn => ModsFolderLayout.StripDisabledPrefix(name),
                ModExportSwitching.AllOff => ModsFolderLayout.AddDisabledPrefix(name),
                _ => name,
            };

            var target = Join(folder, name);

            if (!taken.Add(target))
            {
                renamed++;
                var number = 2;

                while (!taken.Add(target = Join(folder, $"{name} ({number.ToString(CultureInfo.InvariantCulture)})")))
                {
                    number++;
                }
            }

            targets.Add(target);
        }

        return (targets, renamed);
    }

    private static string Join(string folder, string name) => folder.Length == 0 ? name : $"{folder}/{name}";

    private string ExportName(string modsDirectory) =>
        $"{Path.GetFileName(PathComparer.Normalize(modsDirectory).TrimEnd('/'))} export " +
        time.GetLocalNow().ToString("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);

    private static string FreeName(string parent, string name)
    {
        var candidate = Path.Combine(parent, name);

        for (var suffix = 2; PathComparer.TryResolveExisting(candidate, out _); suffix++)
        {
            candidate = Path.Combine(parent, $"{name} ({suffix.ToString(CultureInfo.InvariantCulture)})");
        }

        return candidate;
    }

    /// <summary>Renames the finished copy to the first free export name, trying the next if one is taken.</summary>
    private string MoveToFreeName(string working, string parent, string name)
    {
        const int Attempts = 100;

        for (var attempt = 1; ; attempt++)
        {
            var target = FreeName(parent, name);

            try
            {
                Directory.Move(working, target);

                _logger.Information("Renamed the finished export {Working} to {Target}", working, target);
                return target;
            }
            catch (IOException) when (attempt < Attempts && Path.Exists(target) && Directory.Exists(working))
            {
            }
        }
    }

    /// <summary>Every file in a mod that the export copies, without following a link to a folder.</summary>
    private static IEnumerable<string> Files(string modFolder, ModExportOptions options)
    {
        var pending = new Stack<(string Directory, int Depth)>();
        pending.Push((modFolder, 0));

        while (pending.Count > 0)
        {
            var (directory, depth) = pending.Pop();

            foreach (var entry in Directory.EnumerateFileSystemEntries(directory).Order(StringComparer.Ordinal))
            {
                if (Directory.Exists(entry))
                {
                    var isOwnMetadata = depth == 0 &&
                                        string.Equals(Path.GetFileName(entry), ModsFolderLayout.StateDirectoryName, StringComparison.Ordinal);

                    // A link to a folder can point back up the tree: not followed.
                    if ((options.SkipMetadata && isOwnMetadata) || depth + 1 > MaximumDepth ||
                        new DirectoryInfo(entry).LinkTarget is not null)
                    {
                        continue;
                    }

                    pending.Push((entry, depth + 1));
                    continue;
                }

                // A link to a file is not exported either: it could copy anything into an export that gets shared.
                if (new FileInfo(entry).LinkTarget is not null)
                {
                    continue;
                }

                yield return entry;
            }
        }
    }

    /// <summary>The file to copy for <paramref name="file"/>: its kept original when asked for and there is one.</summary>
    private static string Source(string modFolder, string file, ModExportOptions options)
    {
        if (!options.UseOriginals || !string.Equals(Path.GetExtension(file), ".ini", StringComparison.OrdinalIgnoreCase))
        {
            return file;
        }

        var original = Ini.ModInis.OriginalOf(modFolder, file);

        return File.Exists(original) && new FileInfo(original).LinkTarget is null ? original : file;
    }

    /// <summary>Whether any INI of the mod differs from the original kept beside it in <c>.xxsm/originals/</c>.</summary>
    private static bool HasChangedIni(string modFolder)
    {
        var originals = Path.Combine(modFolder, ModsFolderLayout.StateDirectoryName, "originals");

        if (!Directory.Exists(originals))
        {
            return false;
        }

        foreach (var original in Directory.EnumerateFiles(originals, "*.ini.original", SearchOption.AllDirectories))
        {
            var ini = Path.Combine(modFolder, Path.GetRelativePath(originals, original)[..^".original".Length]);

            if (File.Exists(ini) && !File.ReadAllBytes(ini).AsSpan().SequenceEqual(File.ReadAllBytes(original)))
            {
                return true;
            }
        }

        return false;
    }

    private static long Length(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return 0;
        }
    }

    private static async Task<long> CopyAsync(string source, string destination, CancellationToken cancellationToken)
    {
        await using var reading = new FileStream(
            source, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 81920, useAsync: true);

        await using var writing = new FileStream(
            destination, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true);

        await reading.CopyToAsync(writing, cancellationToken).ConfigureAwait(false);

        return writing.Length;
    }

    /// <summary>Removes an export that stopped part-way: XXSM's own half-written copy, never user content.</summary>
    private void RemovePartial(string working, bool created)
    {
        if (!created)
        {
            return;
        }

        OwnScratch.TryDeleteFolder(working, _logger);
    }
}
