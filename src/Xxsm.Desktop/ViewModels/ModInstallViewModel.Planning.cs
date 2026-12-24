using Xxsm.Core.Archives;

namespace Xxsm.Desktop.ViewModels;

public sealed partial class ModInstallViewModel
{

    /// <summary>Asks for a mod folder, or a folder of mods, and reads it as OpenAsync does.</summary>
    /// <param name="targetVariantId">The character to install into, which overrides the sorter, or null.</param>
    /// <param name="targetDisplayName">That character's name, for the title.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task PickFolderAsync(
        string? targetVariantId, string? targetDisplayName, CancellationToken cancellationToken)
    {
        var chosen = await picker
            .PickFolderAsync(text[nameof(Strings.ModInstall_Folder_PickerTitle)], cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        if (chosen is { Length: > 0 })
        {
            await OpenAsync(chosen, targetVariantId, targetDisplayName, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Asks for a mod archive, in any format the reader opens, and reads it as OpenAsync does.</summary>
    /// <param name="targetVariantId">The character to install into, which overrides the sorter, or null.</param>
    /// <param name="targetDisplayName">That character's name, for the title.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task PickArchiveAsync(
        string? targetVariantId, string? targetDisplayName, CancellationToken cancellationToken)
    {
        var chosen = await picker
            .PickFileAsync(
                text[nameof(Strings.ModInstall_Archive_PickerTitle)],
                [new FileTypeFilter(text[nameof(Strings.ModInstall_Archive_FileType)], IModArchiveReader.SupportedExtensions)],
                cancellationToken: cancellationToken)
            .ConfigureAwait(true);

        if (chosen is { Length: > 0 })
        {
            await OpenAsync(chosen, targetVariantId, targetDisplayName, cancellationToken).ConfigureAwait(true);
        }
    }

    /// <summary>Reads a folder or archive and shows what it would install.</summary>
    /// <param name="source">The folder or archive the user chose or dropped.</param>
    /// <param name="targetVariantId">A character they dropped onto, which overrides the sorter, or null.</param>
    /// <param name="targetDisplayName">That character's name, for the title.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task OpenAsync(
        string source,
        string? targetVariantId,
        string? targetDisplayName,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        if (game.Data is not { } data)
        {
            return;
        }

        if (game.ModsDirectory is not { Length: > 0 } modsDirectory)
        {
            ReportNoModsFolder();

            return;
        }

        // Taken before Reset, which clears it. The download only when this source is its archive, or is dropped on the
        // card of one GameBanana refused; any other source has nothing to do with it.
        var pending = _pending;
        var pendingPicture = _pendingPicture;
        var pendingFile = _pendingFile;
        var download = pending is not null || IsDownloadBlocked ? _downloadId : null;

        Reset();
        var opening = _opening;

        // The archive belongs to the download list, not to this panel.
        AttachedDownloadId = download;
        _pendingFile = pendingFile;
        SourceName = Path.GetFileName(PathComparer.Normalize(source).TrimEnd('/'));
        TargetName = targetDisplayName;
        IsReading = true;
        IsOpen = true;

        // An update that cannot be hidden closes the card as it opens.
        if (opening != _opening)
        {
            return;
        }

        RaiseCounts();

        await ReadAsync(
            opening,
            Heading,
            async ct =>
            {
                var saved = await settings.ReadAsync(ct).ConfigureAwait(true);

                var plan = await installer
                    .PlanAsync(
                        source, data, modsDirectory, targetVariantId, saved.Sort.ToSortSettings(), ct)
                    .ConfigureAwait(true);

                // Too late for this card, and disposed here because the card only disposes a plan it was given.
                if (opening != _opening)
                {
                    plan.Dispose();
                    return;
                }

                _plan = plan;
                _from = pending is null
                    ? null
                    : new GameBananaSource(pending, pendingFile, pendingPicture, saved.GameBanana.FetchOnInstallOrDefault);

                await ShowAsync(plan.Suggested).ConfigureAwait(true);

                if (opening != _opening)
                {
                    return;
                }

                foreach (var diagnostic in plan.Diagnostics)
                {
                    notifications.Add(NotificationSeverity.Information, Heading, diagnostic.Message);
                }
            },
            cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Reads something for the card, cancelled when the card closes or is opened on something else.</summary>
    /// <param name="opening">The opening of the card it is read for.</param>
    /// <param name="failureTitle">The headline to show if it fails while the card is still waiting for it.</param>
    /// <param name="read">The reading.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>False when the reading was cancelled, or failed while the card was still waiting for it.</returns>
    private async Task<bool> ReadAsync(
        int opening, string failureTitle, Func<CancellationToken, Task> read, CancellationToken cancellationToken)
    {
        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _reading = reading;

        var ran = await work.RunAsync(
            failureTitle,
            async ct =>
            {
                try
                {
                    await read(ct).ConfigureAwait(true);
                }
                catch (Exception exception) when (opening != _opening && exception is not OperationCanceledException)
                {
                    logger.Information(exception, "{Title} failed after its card was closed", failureTitle);
                }
            },
            reading.Token).ConfigureAwait(true);

        if (opening == _opening)
        {
            _reading = null;
            IsReading = false;
            RaiseCounts();
        }

        return ran;
    }

    /// <summary>Puts one reading of the source on the card: a row per mod, and the files it leaves behind.</summary>
    private async Task ShowAsync(InstallGrouping grouping)
    {
        ClearRows();
        var filling = _filling;
        _shown = grouping;

        if (game.Data is not { } data)
        {
            return;
        }

        var targets = Choices(data);

        // One mod shows its files open; several start folded.
        var single = grouping.Candidates.Count == 1;

        foreach (var candidate in grouping.Candidates)
        {
            var row = new InstallRowViewModel(
                candidate,
                targets,
                text,
                clipboard,
                picker,
                downloader,
                gameBanana,
                settings,
                logger,
                single);

            if (_from is { } from)
            {
                row.GameBanana = gameBananaSource.ProvenanceOf(from.Page, from.File);
                row.ModUrl = from.Page.PageUrl.AbsoluteUri;

                if (from.Fill)
                {
                    row.Author = from.Page.Author ?? row.Author;
                    row.Version = from.Page.Version ?? row.Version;
                    row.Description = GameBananaText.ForStorage(from.Page.Description) ?? row.Description;

                    if (single)
                    {
                        row.DisplayName = from.Page.Name ?? row.DisplayName;

                        if (from.Picture is { } picture)
                        {
                            await row.UseFetchedPictureAsync(picture).ConfigureAwait(true);

                            if (filling != _filling)
                            {
                                row.Dispose();
                                return;
                            }
                        }
                    }
                }
            }

            row.PropertyChanged += OnRowChanged;
            Rows.Add(row);
        }

        CollectionItems.Append(StrandedFiles, grouping.StrandedFiles);

        RaiseGrouping();
        RaiseCounts();
    }

    /// <summary>Shows the other reading of the source when the one asked for is not on the card already.</summary>
    private void Regroup(bool oneMod)
    {
        if (_plan is not { } plan || _shown is null || _shown.IsOneMod == oneMod)
        {
            return;
        }

        var wanted = plan.Suggested.IsOneMod == oneMod ? plan.Suggested : plan.Alternative;

        if (wanted is null)
        {
            return;
        }

        Regrouping = work.RunAsync(Heading, _ => ShowAsync(wanted), CancellationToken.None);
    }

    private void RaiseGrouping()
    {
        OnPropertiesChanged(
            nameof(HasGroupingChoice), nameof(InstallAsOne), nameof(InstallSeparately), nameof(SeparatelyText),
            nameof(GroupingReason));
    }

    private static IReadOnlyList<CharacterChoiceViewModel> Choices(Packs.Merge.GameData data) =>
    [
        .. data.VisibleVariants
            .Select(variant => new CharacterChoiceViewModel(
                variant.InternalName, variant.DisplayName, variant.ModFilesName))
            .OrderBy(choice => choice.DisplayName, StringComparer.CurrentCultureIgnoreCase),
    ];

    private void OnRowChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InstallRowViewModel.IsSelected))
        {
            OnPropertiesChanged(nameof(SelectedCount), nameof(InstallText), nameof(CanInstall));
        }

        if (e.PropertyName is nameof(InstallRowViewModel.IsSelected) or nameof(InstallRowViewModel.Target))
        {
            RaiseSwitching();
        }
    }

    /// <summary>A radio button turned on chooses its switching; one turned off by its neighbour does nothing.</summary>
    private void ChooseSwitching(bool chosen, InstallSwitching switching)
    {
        if (chosen)
        {
            Switching = switching;
        }
    }

    /// <summary>Offers the second choice only while it makes sense, falling back to switched off when it stops.</summary>
    private void RaiseSwitching()
    {
        if (Switching == InstallSwitching.OnlyThis && !CanSwitchOnlyThis)
        {
            Switching = InstallSwitching.Off;
        }

        OnPropertiesChanged(nameof(CanSwitchOnlyThis), nameof(SwitchOnlyThisText));
    }

    private void RaiseCounts()
    {
        RaiseSwitching();
        OnPropertiesChanged(
            nameof(Heading), nameof(SummaryText), nameof(StrandedText), nameof(SelectedCount), nameof(InstallText),
            nameof(CanInstall), nameof(HasRows), nameof(HasStranded), nameof(IsEmpty), nameof(HasSummary));
    }
}
