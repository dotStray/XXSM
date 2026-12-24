namespace Xxsm.Desktop.ViewModels;

public sealed partial class ModInstallViewModel
{

    /// <summary>Opens the panel on every download that is running or waiting to be installed.</summary>
    public void ListDownloads()
    {
        Close();
        IsListingDownloads = true;
        IsOpen = true;
        RaiseCounts();
    }

    /// <summary>Leaves whatever is downloading running and asks for another mod's address, for the same character.</summary>
    [RelayCommand]
    private void DownloadAnother()
    {
        var target = _job?.Record.TargetVariantId;
        var name = _job?.Record.TargetDisplayName;
        AskForAddress(target, name);
    }

    /// <summary>Opens the page the download was blocked on, in the user's browser.</summary>
    [RelayCommand]
    public Task OpenBlockedPageAsync() => BlockedPageUrl is { Length: > 0 } address
        ? urls.OpenAsync(address, CancellationToken.None)
        : Task.CompletedTask;

    /// <summary>Downloads the file chosen, and then shows the card as for any other download.</summary>
    [RelayCommand]
    public void DownloadChosenFile()
    {
        if (!IsChoosingFile || _choosingPage is not { } page || FileChooser.Selected?.File is not { } file)
        {
            return;
        }

        _choosingPage = null;
        IsChoosingFile = false;
        FileChooser.Clear();
        RaiseCounts();

        StartDownload(page, file);
    }

    // The download itself

    /// <summary>Completes when the panel has finished reacting to a download that has just stopped.</summary>
    /// <returns>A task that completes when the card, or the reason, is on screen.</returns>
    public Task WhenSettledAsync() => _settling;

    /// <summary>Downloads the mod anyway, to install a second copy beside the first.</summary>
    /// <returns>A task that completes when the card is on screen, or the reason is.</returns>
    [RelayCommand]
    public Task DownloadAnywayAsync()
    {
        if (_alreadyModId is not { } modId)
        {
            return Task.CompletedTask;
        }

        var target = _askTargetVariantId;
        var name = TargetName;

        return OpenFromGameBananaAsync(modId, target, name, CancellationToken.None, again: true);
    }

    /// <summary>Closes the panel and opens the page that holds an installed copy, with it selected.</summary>
    /// <param name="copy">The copy to go to.</param>
    [RelayCommand]
    public void GoToCopy(InstalledCopyViewModel? copy)
    {
        if (copy is null)
        {
            return;
        }

        Close();

        if (!goToMod(copy.ModFolder))
        {
            notifications.Add(
                NotificationSeverity.Warning,
                text[nameof(Strings.GameBanana_Already_Heading)],
                text.Format(nameof(Strings.GameBanana_Already_Gone), copy.FolderName));
        }
    }

    private void ShowAlreadyInstalled(long modId, IReadOnlyList<InstalledCopy> copies)
    {
        _alreadyModId = modId;
        CollectionItems.Replace(
            InstalledCopies,
            () => copies,
            copy => new InstalledCopyViewModel(copy, WhereIs(copy)));

        IsReading = false;
        GameBananaNote = null;
        IsAlreadyInstalled = true;
        RaiseCounts();
    }

    /// <summary>"under Xingqiu", or that it is filed under nobody.</summary>
    private string WhereIs(InstalledCopy copy)
    {
        if (copy.VariantFolderName is not { Length: > 0 } folder)
        {
            return text[nameof(Strings.GameBanana_Already_Unfiled)];
        }

        var character = game.Data?.Variants.FirstOrDefault(variant =>
            string.Equals(variant.ModFilesName, folder, StringComparison.OrdinalIgnoreCase));

        return text.Format(nameof(Strings.GameBanana_Already_Under), character?.DisplayName ?? folder);
    }

    private void StartDownload(GameBananaMod page, GameBananaFile? file)
    {
        try
        {
            Attach(downloads.Start(
                page,
                file,
                new DownloadRequest(game.GameId, _askTargetVariantId, TargetName)));
        }
        catch (GameBananaException ex)
        {
            GameBananaNote = null;
            IsOpen = false;
            Reset();
            RaiseCounts();

            notifications.Add(
                NotificationSeverity.Error, text[nameof(Strings.GameBanana_Prompt_Heading)], ex.Message);
        }
    }

    /// <summary>Opens the panel on a running or finished download; the panel watches it, never owns it.</summary>
    public void Attach(DownloadJob job)
    {
        ArgumentNullException.ThrowIfNull(job);

        if (!ReferenceEquals(_job, job))
        {
            Reset();
        }

        _job = job;
        AttachedDownloadId = job.Id;
        IsListingDownloads = false;

        SourceName = job.Record.PageUrl ?? GameBananaUrl.ForMod(job.Record.ModId);
        TargetName = job.Record.TargetDisplayName;
        IsOpen = true;
        BlockedPageUrl = null;

        downloads.Progress += OnDownloadProgress;
        downloads.Changed += OnDownloadChanged;

        if (job.IsRunning)
        {
            IsDownloading = true;
            UpdateProgress(job);
            RaiseCounts();
        }

        RaiseCounts();

        // After subscribing, and idempotent: a download may finish in between and be seen both ways.
        if (!job.IsRunning)
        {
            Settle(job);
        }
    }

    /// <summary>Opens the panel on an entry from the download list, without asking GameBanana.</summary>
    /// <returns>A task that completes when the card is on screen, or the reason is.</returns>
    public async Task OpenFromDownloadAsync(string id, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        if (downloads.Jobs.FirstOrDefault(entry => entry.Id == id) is { } job && !IsForSelectedGame(job))
        {
            RefuseOtherGame(job);

            return;
        }

        if (game.Data is null)
        {
            return;
        }

        if (game.ModsDirectory is not { Length: > 0 })
        {
            ReportNoModsFolder();

            return;
        }

        var contents = await downloads.OpenAsync(id, cancellationToken).ConfigureAwait(true);

        if (contents is null)
        {
            notifications.Add(
                NotificationSeverity.Warning,
                text[nameof(Strings.Downloads_Heading)],
                text[nameof(Strings.Downloads_Gone)]);

            return;
        }

        Reset();

        AttachedDownloadId = id;
        _pending = contents.Mod;
        _pendingFile = contents.File;
        _pendingPicture = contents.Picture;

        await OpenAsync(
                contents.ArchivePath,
                contents.Record.TargetVariantId,
                contents.Record.TargetDisplayName,
                cancellationToken)
            .ConfigureAwait(true);
    }

    /// <summary>Whether a download can be installed into the open Mods folder; one with no game recorded can.</summary>
    internal bool IsForSelectedGame(DownloadJob job) =>
        job.Record.GameId is not { Length: > 0 } theirs
        || string.Equals(theirs, game.GameId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Says a download is for another game, and offers to switch to that game when it is installed.</summary>
    private void RefuseOtherGame(DownloadJob job)
    {
        // The panel was watching it arrive, and has nothing more to show.
        if (AttachedDownloadId == job.Id)
        {
            Close();
        }

        var theirs = installedGameWithId(job.Record.GameId!);

        notifications.Add(
            NotificationSeverity.Warning,
            job.Record.Name ?? job.Record.FileName ?? text[nameof(Strings.Downloads_Unnamed)],
            text[nameof(Strings.Downloads_OtherGame)],
            action: theirs is null ? null : new AsyncRelayCommand(() => switchGame(theirs.GameId)),
            actionText: theirs is null
                ? null
                : text.Format(nameof(Strings.GameBanana_OtherGame_Switch), theirs.DisplayName));

        logger.Information(
            "GameBanana download {ModId} is for {TheirGame}, not the selected {OurGame}; not opened",
            job.Record.ModId, job.Record.GameId, game.GameId);
    }

    /// <summary>Leaves the download running and takes the panel off the screen.</summary>
    [RelayCommand]
    public void HideDownload()
    {
        IsOpen = false;
        Reset();
        RaiseCounts();
    }

    /// <summary>Stops the download and closes the panel.</summary>
    [RelayCommand]
    public void CancelDownload()
    {
        if (_downloadId is { Length: > 0 } id)
        {
            downloads.Cancel(id);
        }

        IsOpen = false;
        Reset();
        RaiseCounts();
    }

    private void Detach()
    {
        downloads.Progress -= OnDownloadProgress;
        downloads.Changed -= OnDownloadChanged;
        _job = null;
        IsDownloading = false;

        lock (_settleGate)
        {
            _settled = null;
        }
    }

    private void OnDownloadProgress(object? sender, DownloadChange change)
    {
        if (!ReferenceEquals(change.Job, _job))
        {
            return;
        }

        // The download reports from whichever thread is reading the socket.
        ui.Post(() =>
        {
            if (ReferenceEquals(change.Job, _job))
            {
                UpdateProgress(change.Job);
            }
        });
    }

    private void OnDownloadChanged(object? sender, DownloadChange change)
    {
        if (!ReferenceEquals(change.Job, _job) || change.Job.IsRunning)
        {
            return;
        }

        ui.Post(() =>
        {
            if (ReferenceEquals(change.Job, _job))
            {
                Settle(change.Job);
            }
        });
    }

    /// <summary>Reacts to a download having stopped, once and once only.</summary>
    private void Settle(DownloadJob job)
    {
        lock (_settleGate)
        {
            // Once, and only while this download is still the one shown.
            if (ReferenceEquals(_settled, job) || !ReferenceEquals(_job, job))
            {
                return;
            }

            _settled = job;
        }

        IsDownloading = false;
        _settling = FinishAsync(job);
    }

    private void UpdateProgress(DownloadJob job)
    {
        DownloadName = job.Record.Name ?? job.Record.FileName;
        DownloadPercent = job.Fraction is { } fraction ? fraction * 100 : 0;
        IsDownloadUnmeasured = job.Fraction is null;

        DownloadProgressText = job.TotalBytes is > 0
            ? text.Format(
                nameof(Strings.Downloads_Progress),
                ByteSize.Describe(job.Bytes),
                ByteSize.Describe(job.TotalBytes.Value))
            : ByteSize.Describe(job.Bytes);

        DownloadRateText = job.BytesPerSecond is { } rate
            ? text.Format(nameof(Strings.Downloads_Rate), ByteSize.Describe((long)rate))
            : null;

        DownloadRemainingText = job.Remaining is { } left
            ? text.Format(nameof(Strings.Downloads_Remaining), ByteSize.DescribeDuration(left))
            : null;

        GameBananaNote = text.Format(
            nameof(Strings.GameBanana_Prompt_Downloading), DownloadName ?? string.Empty);
    }

    private async Task FinishAsync(DownloadJob job)
    {
        var record = job.Record;

        switch (record.State)
        {
            case DownloadState.Ready:
                GameBananaNote = null;

                if (record.Error is { Length: > 0 } pictureError)
                {
                    notifications.Add(
                        NotificationSeverity.Warning,
                        text[nameof(Strings.GameBanana_Prompt_Heading)],
                        pictureError);
                }

                await OpenFromDownloadAsync(job.Id, CancellationToken.None).ConfigureAwait(true);

                return;

            case DownloadState.Blocked:
                _pending = job.Page ?? _pending;
                _pendingPicture = job.Picture;

                // Null on purpose: the file fetched in a browser may not be the one XXSM would have taken.
                _pendingFile = null;
                BlockedPageUrl = record.PageUrl;
                GameBananaNote = text[nameof(Strings.GameBanana_Prompt_Blocked)];
                RaiseCounts();

                return;

            case DownloadState.Cancelled:
                IsOpen = false;
                Reset();
                RaiseCounts();

                return;

            default:
                GameBananaNote = record.Error;
                RaiseCounts();

                if (record.Error is { Length: > 0 } failure)
                {
                    notifications.Add(
                        NotificationSeverity.Error,
                        text[nameof(Strings.GameBanana_Prompt_Heading)],
                        failure);
                }

                return;
        }
    }

    partial void OnIsListingDownloadsChanged(bool value)
    => OnPropertiesChanged(nameof(Heading), nameof(HasSummary), nameof(IsEmpty), nameof(CanDownloadAnother));

    partial void OnIsDownloadingChanged(bool value)
    => OnPropertiesChanged(nameof(CanDownloadAnother), nameof(HasGameBananaNote), nameof(HasSummary), nameof(IsEmpty));

    partial void OnBlockedPageUrlChanged(string? value) => OnPropertiesChanged(nameof(IsEmpty), nameof(HasSummary));
}
