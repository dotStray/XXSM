namespace Xxsm.Packs.Installation;

/// <summary>The default <see cref="IModInstaller"/>.</summary>
public sealed partial class ModInstaller(
    IModArchiveReader archives,
    IModHashLearner learner,
    IModFileOperations files,
    IModPreviewSource previews,
    IModConfigStore configs,
    IModPreviewEditor pictures,
    IModFiling filing,
    IModRepository repository,
    IModSwitcher switcher,
    ISortRunner sorting,
    ILogger logger) : IModInstaller
{
    private readonly IModFileOperations _files = files;
    private readonly ILogger _logger = logger.ForContext<ModInstaller>();

    /// <inheritdoc />
    public async Task<InstallPlan> PlanAsync(
        string source,
        GameData data,
        string modsDirectory,
        string? targetVariantId = null,
        SortSettings? settings = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);
        ArgumentNullException.ThrowIfNull(data);

        var resolved = PathComparer.Resolve(source);

        var target = targetVariantId is { Length: > 0 }
            ? data.Find(targetVariantId)
              ?? throw new ModOperationException(
                  $"There is no character called '{targetVariantId}' to install into.", targetVariantId)
            : null;

        return Directory.Exists(resolved)
            ? await PlanFolderAsync(resolved, data, modsDirectory, target, settings, cancellationToken)
                .ConfigureAwait(false)
            : await PlanArchiveAsync(resolved, data, modsDirectory, target, settings, cancellationToken)
                .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<InstallResult> ApplyAsync(
        InstallPlan plan,
        IReadOnlyList<InstallChoice> choices,
        GameData data,
        InstallSwitching switching = InstallSwitching.AsItIs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(data);

        if (switching == InstallSwitching.OnlyThis && !CanSwitchOnlyThis(choices, data))
        {
            throw new ModOperationException(
                "Switching off a character's other mods needs exactly one mod going to a character, not to Others. " +
                "Nothing was installed.");
        }

        var outcomes = new List<InstallOutcome>(choices.Count);

        foreach (var choice in choices)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var folder = FolderFor(choice, data);
            var destination = PathComparer.Join(plan.ModsDirectory, folder);
            var given = choice.Name is { Length: > 0 } chosen ? chosen : choice.Candidate.Name;
            var name = switching switch
            {
                InstallSwitching.Off => ModsFolderLayout.AddDisabledPrefix(given),
                InstallSwitching.OnlyThis => ModsFolderLayout.StripDisabledPrefix(given),
                _ => given,
            };

            try
            {
                var result = await _files
                    .InstallAsync(choice.Candidate.SourcePath, destination, name, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);

                var metadataError = await RecordAsync(choice, result, cancellationToken)
                    .ConfigureAwait(false);

                var filingError = await RememberChoiceAsync(plan, choice, result, data, cancellationToken)
                    .ConfigureAwait(false);

                outcomes.Add(new InstallOutcome(
                    choice, folder, result, Error: null, Join(metadataError, filingError)));

                _logger.Information(
                    "Installed {Name} from {Source} to {Destination}",
                    result.ToName,
                    choice.Candidate.SourcePath,
                    result.ToPath);
            }
            catch (XxsmException exception)
            {
                // One failure must not lose the rest; the OS's own words go to the user.
                outcomes.Add(new InstallOutcome(choice, folder, Result: null, exception.Message));

                _logger.Warning(
                    exception,
                    "Could not install {Name} from {Source}",
                    name,
                    choice.Candidate.SourcePath);
            }
        }

        var switchedOff = switching == InstallSwitching.OnlyThis && outcomes is [{ Succeeded: true } only]
            ? await SwitchOffOthersAsync(plan.ModsDirectory, only.InstalledPath!, cancellationToken).ConfigureAwait(false)
            : null;

        return new InstallResult { Outcomes = outcomes, SwitchedOff = switchedOff };
    }

    /// <inheritdoc />
    public bool CanSwitchOnlyThis(IReadOnlyList<InstallChoice> choices, GameData data)
    {
        ArgumentNullException.ThrowIfNull(choices);
        ArgumentNullException.ThrowIfNull(data);

        return choices is [var one] &&
               !string.Equals(FolderFor(one, data), ModsFolderLayout.UnsortedFolderName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Switches off every other switched-on mod in the new mod's character folder, as one journalled run.</summary>
    private async Task<ModSwitchRunResult?> SwitchOffOthersAsync(string modsDirectory, string installed, CancellationToken cancellationToken)
    {
        var folder = Path.GetDirectoryName(installed)!;
        var inventory = await repository.ScanAsync(modsDirectory, cancellationToken).ConfigureAwait(false);
        var others = inventory.AllMods
            .Where(mod => mod.IsEnabled &&
                          PathComparer.AreEqual(Path.GetDirectoryName(mod.Path) ?? string.Empty, folder) &&
                          !PathComparer.AreEqual(mod.Path, installed))
            .Select(mod => new ModSwitch(mod.Path, Enable: false))
            .ToList();

        if (others.Count == 0)
        {
            return null;
        }

        var run = await switcher.ApplyAsync(modsDirectory, others, ModSwitchSource.Install, label: null, cancellationToken)
            .ConfigureAwait(false);

        _logger.Information("Switched off {Count} other mods in {Folder} after installing {Mod}", run.ChangedCount, folder, installed);

        return run;
    }

    /// <summary>The character folder a choice lands in, by <c>modFilesName</c> as auto-sort files.</summary>
    private static string FolderFor(InstallChoice choice, GameData data)
    {
        var id = choice.VariantId is { Length: > 0 } chosen ? chosen : choice.Candidate.SuggestedVariantId;

        return id is { Length: > 0 } && data.Find(id) is { } variant
            ? variant.ModFilesName
            : ModsFolderLayout.UnsortedFolderName;
    }

    /// <summary>Remembers the character a person chose for a mod, when they chose one; not for <c>Others</c>.</summary>
    /// <returns>Why it could not be remembered, or null when there was nothing to remember or it was.</returns>
    private async Task<string?> RememberChoiceAsync(
        InstallPlan plan,
        InstallChoice choice,
        ModOperationResult result,
        GameData data,
        CancellationToken cancellationToken)
    {
        var changedFromProposal = choice.VariantId is { Length: > 0 } picked
                                  && !string.Equals(
                                      picked, choice.Candidate.SuggestedVariantId, StringComparison.OrdinalIgnoreCase);

        if ((plan.TargetVariantId is null && !changedFromProposal)
            || result.ToPath is not { Length: > 0 } path)
        {
            return null;
        }

        var id = choice.VariantId is { Length: > 0 } chosen ? chosen : choice.Candidate.SuggestedVariantId;

        if (id is not { Length: > 0 } || data.Find(id) is not { } variant)
        {
            return null;
        }

        try
        {
            await filing.RememberAsync(path, variant.InternalName, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (XxsmException exception)
        {
            _logger.Warning(exception, "Installed {Path} but could not remember it was filed by hand", path);

            return exception.Message;
        }
    }

    private static string? Join(string? first, string? second) =>
        first is null ? second : second is null ? first : first + " " + second;

    /// <summary>Records an installed mod's date and details, and sets its preview when one was given.</summary>
    /// <returns>Why its details or preview could not be saved, or null when they were.</returns>
    private async Task<string?> RecordAsync(
        InstallChoice choice, ModOperationResult result, CancellationToken cancellationToken)
    {
        var metadata = await RecordMetadataAsync(choice, result, cancellationToken).ConfigureAwait(false);

        if (choice.PreviewImage is not { } picture || result.ToPath is not { Length: > 0 } path)
        {
            return metadata;
        }

        try
        {
            await pictures.SetAsync(path, picture, cancellationToken).ConfigureAwait(false);
            return metadata;
        }
        catch (XxsmException exception)
        {
            _logger.Warning(exception, "Installed {Path} but could not set the picture given for it", path);

            return metadata is null ? exception.Message : metadata + " " + exception.Message;
        }
    }

    /// <summary>Records the install date and any details given, preserving an existing mod's id and date.</summary>
    private async Task<string?> RecordMetadataAsync(
        InstallChoice choice, ModOperationResult result, CancellationToken cancellationToken)
    {
        if (result.ToPath is not { Length: > 0 } path)
        {
            return null;
        }

        var label = choice.DisplayName is { Length: > 0 } wanted
                    && !PathComparer.AreNamesEqual(wanted, ModsFolderLayout.StripDisabledPrefix(result.ToName))
            ? wanted
            : null;

        try
        {
            await configs
                .UpdateAsync(
                    path,
                    config => Linked(config, choice.ModUrl) with
                    {
                        CustomName = label ?? config.CustomName,
                        Author = choice.Author is { Length: > 0 } author ? author : config.Author,
                        Notes = choice.Notes is { Length: > 0 } notes ? notes : config.Notes,
                        Version = choice.Version is { Length: > 0 } version ? version : config.Version,
                        Description = choice.Description is { Length: > 0 } text ? text : config.Description,
                        GameBanana = choice.GameBanana ?? Linked(config, choice.ModUrl).GameBanana,
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            return null;
        }
        catch (XxsmException exception)
        {
            _logger.Warning(exception, "Installed {Path} but could not write its metadata", path);

            return exception.Message;
        }
    }

    /// <summary>The configuration with the typed address, linked to its GameBanana page when it is one.</summary>
    private static ModConfig Linked(ModConfig config, string? modUrl) =>
        modUrl is { Length: > 0 } url ? config.WithModUrl(url) : config;

    private async Task<InstallPlan> PlanFolderAsync(
        string folder,
        GameData data,
        string modsDirectory,
        Merge.MergedVariant? target,
        SortSettings? settings,
        CancellationToken cancellationToken)
    {
        var read = await ReadSourceAsync(folder, archiveName: null, isArchive: false, data, target, settings, cancellationToken)
            .ConfigureAwait(false);

        var diagnostics = new List<Diagnostic>();

        if (read.Suggested.Candidates.Count == 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Warning,
                ModDiagnosticCodes.UnfiledMod,
                $"Nothing in '{PathDisplay.Show(folder)}' looks like a 3DMigoto mod — no INI, no buffers, no " +
                "textures. Check you pointed at the mod itself rather than the folder above it."));
        }

        return new InstallPlan(
            folder, modsDirectory, archive: null, read.Suggested, read.Alternative, read.Reason, diagnostics, target?.InternalName);
    }

    private async Task<InstallPlan> PlanArchiveAsync(
        string archivePath,
        GameData data,
        string modsDirectory,
        Merge.MergedVariant? target,
        SortSettings? settings,
        CancellationToken cancellationToken)
    {
        var extracted = await archives.ExtractAsync(archivePath, bounds: null, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            var read = await ReadSourceAsync(
                    extracted.StagingDirectory, extracted.ArchiveName, isArchive: true, data, target, settings, cancellationToken)
                .ConfigureAwait(false);

            var diagnostics = new List<Diagnostic>(extracted.Diagnostics);

            if (read.Suggested.Candidates.Count == 0)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticSeverity.Warning,
                    ModDiagnosticCodes.UnfiledMod,
                    $"Nothing in '{Path.GetFileName(archivePath)}' looks like a 3DMigoto mod. " +
                    "It may be a collection of loose textures, or it may need unpacking a level first."));
            }

            return new InstallPlan(
                archivePath,
                modsDirectory,
                extracted,
                read.Suggested,
                read.Alternative,
                read.Reason,
                diagnostics,
                target?.InternalName);
        }
        catch
        {
            extracted.Dispose();
            throw;
        }
    }
}
