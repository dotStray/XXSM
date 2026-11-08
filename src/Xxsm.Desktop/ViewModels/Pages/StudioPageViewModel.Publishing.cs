namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <summary>Whether an output folder has been chosen.</summary>
    public bool HasExportFolder => !string.IsNullOrWhiteSpace(ExportFolder);

    /// <summary>Whether a registry folder has been chosen.</summary>
    public bool HasExportRegistryFolder => !string.IsNullOrWhiteSpace(ExportRegistryFolder);

    /// <summary>Whether a contribution folder has been chosen.</summary>
    public bool HasExportContributionFolder => !string.IsNullOrWhiteSpace(ExportContributionFolder);

    /// <summary>Whether the version typed can be a version.</summary>
    public bool IsExportVersionValid => PackDrafts.IsValidVersion(PackVersionText.ToStored(ExportVersion));

    /// <summary>Whether Export can run: no errors, a folder, and a version.</summary>
    public bool CanRunExport => CanExport && HasExportFolder && IsExportVersionValid;

    /// <summary>What the last export wrote, or null.</summary>
    public StudioExportOutcome? ExportOutcome { get; private set; }

    /// <summary>Whether there is an export to report.</summary>
    public bool HasExportOutcome => ExportOutcome is not null;

    /// <summary>Opens the Export panel with a version proposed.</summary>
    [RelayCommand]
    public void OpenExport()
    {
        if (Session is not { } session)
        {
            return;
        }

        ExportVersion = PackVersionText.Display(PackDrafts.ProposeVersion(session.Current, _time.GetUtcNow()));
        SetExportOutcome(null);
        IsExportOpen = true;
    }

    /// <summary>Closes the Export panel.</summary>
    [RelayCommand]
    public void CloseExport() => IsExportOpen = false;

    /// <summary>Chooses where to write the pack.</summary>
    [RelayCommand]
    public Task BrowseExportFolderAsync() =>
        PickFolderAsync(Text[nameof(Strings.Studio_Export_PickFolder)], ExportFolder, folder => ExportFolder = folder);

    /// <summary>Chooses a registry folder to add the pack to.</summary>
    [RelayCommand]
    public Task BrowseExportRegistryAsync() =>
        PickFolderAsync(Text[nameof(Strings.Studio_Export_PickRegistry)], ExportRegistryFolder, folder => ExportRegistryFolder = folder);

    /// <summary>Chooses where to write a contribution folder.</summary>
    [RelayCommand]
    public Task BrowseExportContributionAsync() =>
        PickFolderAsync(Text[nameof(Strings.Studio_Export_PickContribution)], ExportContributionFolder, folder => ExportContributionFolder = folder);

    /// <summary>Exports the draft, remembers the version, and adds it to a registry or contribution folder.</summary>
    [RelayCommand]
    public Task ExportAsync()
    {
        if (Session is not { } session || !CanRunExport || ExportFolder is not { } folder)
        {
            return Task.CompletedTask;
        }

        var version = PackVersionText.ToStored(ExportVersion);
        var overwrite = ExportOverwrite;
        var registry = HasExportRegistryFolder ? ExportRegistryFolder : null;
        var changelog = Blank(ExportChangelog);
        var contribution = HasExportContributionFolder ? ExportContributionFolder : null;

        return RunBusyAsync(
            Text[nameof(Strings.Studio_Export_Running)],
            async ct =>
            {
                SetExportOutcome(null);

                var result = await _exporter.ExportAsync(session.Current, folder, version, overwrite, ct).ConfigureAwait(true);

                session.Apply(PackDrafts.AfterExport(session.Current, result.PackVersion));
                await session.FlushAsync(ct).ConfigureAwait(true);

                string? index = null;
                if (registry is not null)
                {
                    index = (await _publisher.AddToRegistryAsync(session.Current, result, registry, changelog, ct).ConfigureAwait(true)).IndexPath;
                }

                string? contributionDirectory = null;
                if (contribution is not null)
                {
                    contributionDirectory = (await _publisher.WriteContributionAsync(session.Current, result, contribution, ct).ConfigureAwait(true)).Directory;
                }

                SetExportOutcome(new StudioExportOutcome(
                    result.PackFile,
                    Text.Format(
                        nameof(Strings.Studio_Export_Result),
                        PackVersionText.Display(result.PackVersion),
                        PackChoiceViewModel.FormatSize(result.SizeBytes),
                        Text.Warnings(result.Validation.WarningCount)),
                    result.Sha256,
                    index,
                    contributionDirectory));

                _notifications.Add(
                    NotificationSeverity.Information,
                    DraftTitle,
                    Text.Format(nameof(Strings.Studio_Export_Done), PackVersionText.Display(result.PackVersion), PathDisplay.Show(result.PackFile)));
            });
    }

    /// <summary>Whether installing the draft into this copy of XXSM can run.</summary>
    public bool CanInstallHere => CanExport && Session is not null;

    /// <summary>Installs the draft into this XXSM without exporting it first, at the version Export proposes.</summary>
    [RelayCommand]
    public Task InstallHereAsync()
    {
        if (Session is not { } session || !CanExport)
        {
            return Task.CompletedTask;
        }

        var version = PackDrafts.ProposeVersion(session.Current, _time.GetUtcNow());

        return RunBusyAsync(
            Text[nameof(Strings.Studio_Install_Running)],
            async ct =>
            {
                var result = await _publisher.InstallHereAsync(session.Current, version, ct).ConfigureAwait(true);

                session.Apply(PackDrafts.AfterExport(session.Current, result.PackVersion));
                await session.FlushAsync(ct).ConfigureAwait(true);

                await _reloadGames(ct).ConfigureAwait(true);

                _notifications.Add(
                    NotificationSeverity.Information,
                    DraftTitle,
                    Text.Format(
                        nameof(Strings.Studio_Install_Done),
                        PackVersionText.Display(result.PackVersion),
                        Text.Warnings(result.Validation.WarningCount)));

                await FollowUp.AfterInstallAsync(result.Install, DraftTitle, ct).ConfigureAwait(true);
            });
    }

    /// <summary>Shows the folder the pack was written to.</summary>
    [RelayCommand]
    public Task OpenExportFolderAsync() =>
        ExportFolder is not { } folder
            ? Task.CompletedTask
            : _runner.RunAsync(Heading, ct => _launcher.OpenAsync(folder, ct), ActivationToken);

    private void SetExportOutcome(StudioExportOutcome? outcome)
    {
        ExportOutcome = outcome;
        OnPropertiesChanged(nameof(ExportOutcome), nameof(HasExportOutcome));
    }
}
