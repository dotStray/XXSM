namespace Xxsm.Desktop.ViewModels;

/// <summary>The mod installer: what a source contains, where each mod would go, and why, before copying.</summary>
/// <remarks>Disposing the plan on close removes whatever was unpacked.</remarks>
public sealed partial class ModInstallViewModel(
    GameContext game,
    IModInstaller installer,
    IAppSettingsStore settings,
    INotificationService notifications,
    ViewModelWorkRunner work,
    ITextCatalogue text,
    IClipboardImageReader clipboard,
    IClipboardTextReader clipboardText,
    IStoragePicker picker,
    IPictureDownloader downloader,
    IGameBananaClient gameBanana,
    IGameBananaInstallSource gameBananaSource,
    IUrlLauncher urls,
    IDownloadManager downloads,
    IModCopies copies,
    IUiDispatcher ui,
    ILogger logger,
    Func<CancellationToken, Task> rescan,
    Func<string, bool> goToMod,
    SwitchRunNotices switchNotices,
    Func<string, GameOptionViewModel?> installedGameNamed,
    Func<string, GameOptionViewModel?> installedGameWithId,
    Func<string, Task> switchGame) : ObservableState, IDisposable
{
    private readonly IModCopies _copies = copies;

    private InstallPlan? _plan;
    private InstallGrouping? _shown;
    private GameBananaSource? _from;

    /// <summary>Whether the mods arrive switched off, on with their character's other mods off, or on. Off each time
    /// the card opens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SwitchOff), nameof(SwitchOnlyThis), nameof(SwitchAsItIs))]
    private InstallSwitching _switching = InstallSwitching.Off;

    /// <summary>The first of the three: added switched off.</summary>
    public bool SwitchOff
    {
        get => Switching == InstallSwitching.Off;
        set => ChooseSwitching(value, InstallSwitching.Off);
    }

    /// <summary>The second: switched on, with the other mods in its character folder switched off.</summary>
    public bool SwitchOnlyThis
    {
        get => Switching == InstallSwitching.OnlyThis;
        set => ChooseSwitching(value, InstallSwitching.OnlyThis);
    }

    /// <summary>The third: added as it came, switched on.</summary>
    public bool SwitchAsItIs
    {
        get => Switching == InstallSwitching.AsItIs;
        set => ChooseSwitching(value, InstallSwitching.AsItIs);
    }

    /// <summary>Whether the source can be read two ways, as one mod or as a mod per folder.</summary>
    public bool HasGroupingChoice => _plan?.Alternative is not null && _shown is not null;

    /// <summary>The source installed as one mod made of parts.</summary>
    public bool InstallAsOne
    {
        get => _shown?.IsOneMod == true;
        set
        {
            if (value)
            {
                Regroup(oneMod: true);
            }
        }
    }

    /// <summary>The source installed as a mod per folder.</summary>
    public bool InstallSeparately
    {
        get => _shown is { IsOneMod: false };
        set
        {
            if (value)
            {
                Regroup(oneMod: false);
            }
        }
    }

    /// <summary>The second's words, with how many mods that is.</summary>
    public string SeparatelyText => text.Format(
        nameof(Strings.ModInstall_Grouping_Separately),
        text.Mods(_plan is { } plan
            ? (plan.Suggested.IsOneMod ? plan.Alternative?.Candidates.Count ?? 0 : plan.Suggested.Candidates.Count)
            : 0));

    /// <summary>Why XXSM reads the source the way it suggests, or null when there is only one way.</summary>
    public string? GroupingReason => HasGroupingChoice ? _plan?.GroupingReason : null;

    /// <summary>The last change of reading, for a caller that waits on it.</summary>
    public Task Regrouping { get; private set; } = Task.CompletedTask;

    /// <summary>Whether the second is offered: one mod selected, going to a character rather than Others.</summary>
    public bool CanSwitchOnlyThis =>
        game.Data is { } data && installer.CanSwitchOnlyThis([.. Rows.Where(row => row.IsSelected).Select(row => row.ToChoice())], data);

    /// <summary>The second's words, naming the character.</summary>
    public string SwitchOnlyThisText => text.Format(
        nameof(Strings.ModInstall_Switch_OnlyThis),
        Rows.FirstOrDefault(row => row.IsSelected)?.FolderText ?? string.Empty);

    private GameBananaMod? _pending;
    private GameBananaFile? _pendingFile;
    private GameBananaMod? _choosingPage;
    private string? _askTargetVariantId;
    private PreviewImageSource? _pendingPicture;
    private DownloadJob? _job;
    private string? _downloadId;
    private CancellationTokenSource? _reading;
    private InstallPlan? _installing;
    private readonly Lock _settleGate = new();
    private DownloadJob? _settled;
    private Task _settling = Task.CompletedTask;
    private bool _disposed;

    // Counts the card's openings and closings, so late work knows the card is no longer its own.
    private int _opening;

    // Counts how often the rows were emptied, so a reading still filling them knows it was replaced.
    private int _filling;

    /// <summary>Whether the panel is on screen.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>Whether the source is being read.</summary>
    [ObservableProperty]
    private bool _isReading;

    /// <summary>The source's own name, for the title.</summary>
    [ObservableProperty]
    private string? _sourceName;

    /// <summary>The character the user dropped onto, or null when they dropped on the grid.</summary>
    [ObservableProperty]
    private string? _targetName;

    /// <summary>One row per mod found.</summary>
    public ObservableCollection<InstallRowViewModel> Rows { get; } = [];

    /// <summary>Files in the source that belong to no mod and will not be installed.</summary>
    public ObservableCollection<string> StrandedFiles { get; } = [];

    /// <summary>The panel's title.</summary>
    public string Heading => IsListingDownloads
        ? text[nameof(Strings.Downloads_Heading)]
        : IsAskingForAddress || IsChoosingFile || IsOtherGame
        ? text[nameof(Strings.GameBanana_Prompt_Heading)]
        : IsAlreadyInstalled
        ? text[nameof(Strings.GameBanana_Already_Heading)]
        : TargetName is { Length: > 0 } character
            ? text.Format(nameof(Strings.ModInstall_Heading_Character), character)
            : text[nameof(Strings.ModInstall_Heading)];

    /// <summary>Whether the line under the title has a count to give yet: only once a source was read.</summary>
    public bool HasSummary =>
        !IsReading && !IsDownloading && !IsAskingForAddress && !IsDownloadBlocked && !IsAlreadyInstalled
        && !IsChoosingFile && !IsListingDownloads && !IsOtherGame;

    /// <summary>What was found, in one line.</summary>
    public string SummaryText => text.Format(
        nameof(Strings.ModInstall_Summary), text.Mods(Rows.Count), SourceName ?? string.Empty);

    /// <summary>The header on the stranded-files list.</summary>
    public string StrandedText =>
        text.Format(nameof(Strings.ModInstall_Stranded), text.Files(StrandedFiles.Count));

    /// <summary>How many rows are ticked.</summary>
    public int SelectedCount => Rows.Count(row => row.IsSelected);

    /// <summary>The label on the button that does it.</summary>
    public string InstallText => text.Format(nameof(Strings.ModInstall_Install), text.Mods(SelectedCount));

    /// <summary>Whether anything is ticked to install.</summary>
    public bool CanInstall => SelectedCount > 0 && !IsReading;

    /// <summary>Whether anything installable was found.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>Whether any file will be left behind.</summary>
    public bool HasStranded => StrandedFiles.Count > 0;

    /// <summary>Whether the source held nothing that looks like a mod, once one was read.</summary>
    public bool IsEmpty =>
        !IsReading && !IsDownloading && !IsAskingForAddress && !IsDownloadBlocked && !IsAlreadyInstalled
        && !IsChoosingFile && !IsListingDownloads && !IsOtherGame && Rows.Count == 0;

    // Every download at once

    /// <summary>The download list the panel shows every current download from; set by that list.</summary>
    public DownloadsViewModel? DownloadList { get; internal set; }

    /// <summary>Whether the panel is listing every download that is running or waiting to be installed.</summary>
    [ObservableProperty]
    private bool _isListingDownloads;

    /// <summary>Whether the panel offers <em>Download another…</em>: while a download runs, or while they are listed.</summary>
    public bool CanDownloadAnother => IsDownloading || IsListingDownloads;

    // From a GameBanana address

    /// <summary>What the panel is doing while it talks to GameBanana, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGameBananaNote))]
    private string? _gameBananaNote;

    /// <summary>Whether that note is worth drawing: not while the progress bar says the same.</summary>
    public bool HasGameBananaNote => !IsDownloading && GameBananaNote is { Length: > 0 };

    /// <summary>The page to open in a browser because GameBanana would not hand the archive over, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDownloadBlocked))]
    private string? _blockedPageUrl;

    /// <summary>Whether the download was answered with a browser challenge.</summary>
    public bool IsDownloadBlocked => BlockedPageUrl is { Length: > 0 };

    // Which of the page's files

    /// <summary>The page's files, when it has several, to choose one before anything downloads.</summary>
    public GameBananaFileChooserViewModel FileChooser { get; } = new GameBananaFileChooserViewModel(text);

    /// <summary>Whether the panel is asking which of the page's files to download.</summary>
    [ObservableProperty]
    private bool _isChoosingFile;

    /// <summary>Which download this panel is showing, or null.</summary>
    public string? AttachedDownloadId
    {
        get => _downloadId;
        private set => SetProperty(ref _downloadId, value);
    }

    /// <summary>Whether a download is running and this panel is watching it.</summary>
    [ObservableProperty]
    private bool _isDownloading;

    /// <summary>What is being downloaded.</summary>
    [ObservableProperty]
    private string? _downloadName;

    /// <summary>How far along, out of 100.</summary>
    [ObservableProperty]
    private double _downloadPercent;

    /// <summary>Whether the bar has to sweep rather than fill, because nobody said how big the file is.</summary>
    [ObservableProperty]
    private bool _isDownloadUnmeasured;

    /// <summary>How much has arrived, against how much there is.</summary>
    [ObservableProperty]
    private string? _downloadProgressText;

    /// <summary>How fast it is going, or null before that can be said.</summary>
    [ObservableProperty]
    private string? _downloadRateText;

    /// <summary>How much longer, or null when that cannot be estimated.</summary>
    [ObservableProperty]
    private string? _downloadRemainingText;

    // Already have it

    /// <summary>The mod asked for, while the panel is saying it is already installed.</summary>
    private long? _alreadyModId;

    /// <summary>Whether the panel is saying the mod asked for is already installed, and asking what to do.</summary>
    [ObservableProperty]
    private bool _isAlreadyInstalled;

    /// <summary>Every installed copy of the mod asked for, each with a way to go to it.</summary>
    public ObservableCollection<InstalledCopyViewModel> InstalledCopies { get; } = [];

    /// <summary>Whether the panel is waiting for a GameBanana address to be typed or pasted.</summary>
    [ObservableProperty]
    private bool _isAskingForAddress;

    /// <summary>The address being typed into the prompt.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSubmitAddress))]
    private string _addressInput = string.Empty;

    /// <summary>Why the address in the box will not do, or null.</summary>
    [ObservableProperty]
    private string? _addressProblem;

    /// <summary>Whether the box holds an address worth reading, and there is a Mods folder to install it in.</summary>
    public bool CanSubmitAddress => !NeedsModsFolder && GameBananaUrl.FindModId(AddressInput) is not null;

    /// <summary>Whether the selected game has no Mods folder, so nothing can be installed until one is chosen.</summary>
    public bool NeedsModsFolder => !game.HasModsDirectory;

    // A mod GameBanana lists under another game

    /// <summary>The page read, held while the panel asks what to do with a mod for another game.</summary>
    private GameBananaMod? _otherGamePage;

    /// <summary>The installed game the mod is for, or null when none has its name.</summary>
    private string? _otherGameId;

    /// <summary>Whether the panel is paused because GameBanana lists the mod under another game.</summary>
    [ObservableProperty]
    private bool _isOtherGame;

    /// <summary>Which game the mod is for and which is selected, while paused.</summary>
    [ObservableProperty]
    private string? _otherGameText;

    /// <summary>Whether the mod's own game is installed, so the panel can switch to it.</summary>
    [ObservableProperty]
    private bool _canSwitchToOtherGame;

    /// <summary>The label on the button that switches to the mod's own game.</summary>
    [ObservableProperty]
    private string? _switchToOtherGameText;

    /// <summary>The GameBanana page a source came from, kept to fill the rows again when the reading changes.</summary>
    private sealed record GameBananaSource(GameBananaMod Page, GameBananaFile? File, PreviewImageSource? Picture, bool Fill);

    /// <summary>Copies in the mods whose rows are still ticked.</summary>
    [RelayCommand]
    private Task InstallAsync()
    {
        if (_plan is not { } plan || game.Data is not { } data || SelectedCount == 0)
        {
            return Task.CompletedTask;
        }

        var choices = Rows.Where(row => row.IsSelected).Select(row => row.ToChoice()).ToList();

        // Taken now: the card may be closed, or showing another source, before the copying ends.
        var opening = _opening;
        var download = _downloadId;

        return work.RunAsync(
            Heading,
            async ct =>
            {
                var switching = Switching == InstallSwitching.OnlyThis && !CanSwitchOnlyThis ? InstallSwitching.Off : Switching;
                var title = Rows.FirstOrDefault(row => row.IsSelected)?.FolderText ?? Heading;
                var result = await ApplyAsync(plan, choices, data, switching, ct).ConfigureAwait(true);

                if (download is { Length: > 0 })
                {
                    await downloads
                        .MarkInstalledAsync(
                            download,
                            result.Outcomes.FirstOrDefault(outcome => outcome.Succeeded)?.InstalledPath,
                            ct)
                        .ConfigureAwait(true);
                }

                if (opening == _opening)
                {
                    Close();
                }

                await rescan(ct).ConfigureAwait(true);

                notifications.Add(
                    result.Failures.Count > 0 ? NotificationSeverity.Warning : NotificationSeverity.Information,
                    text[nameof(Strings.ModInstall_Heading)],
                    text.Format(
                        switching == InstallSwitching.Off ? nameof(Strings.ModInstall_Done_Off) : nameof(Strings.ModInstall_Done),
                        text.Mods(result.InstalledCount)));

                if (result.SwitchedOff is { ChangedCount: > 0 } run)
                {
                    switchNotices.Report(plan.ModsDirectory, run, title);
                }

                foreach (var failure in result.Failures)
                {
                    notifications.Add(
                        NotificationSeverity.Error, failure.Choice.Candidate.Name, failure.Error!);
                }

                foreach (var partial in result.MetadataFailures)
                {
                    notifications.Add(
                        NotificationSeverity.Warning,
                        text[nameof(Strings.ModInstall_Heading)],
                        text.Format(
                            nameof(Strings.ModInstall_MetadataFailed),
                            partial.Choice.Candidate.Name,
                            partial.MetadataError!));
                }
            },
            CancellationToken.None);
    }

    /// <summary>Copies the mods in, keeping what was unpacked until that is over even if the card closes first.</summary>
    private async Task<InstallResult> ApplyAsync(
        InstallPlan plan,
        IReadOnlyList<InstallChoice> choices,
        GameData data,
        InstallSwitching switching,
        CancellationToken cancellationToken)
    {
        _installing = plan;

        try
        {
            return await installer.ApplyAsync(plan, choices, data, switching, cancellationToken).ConfigureAwait(true);
        }
        finally
        {
            _installing = null;

            // The card let go of the plan while it was in use, so nothing else will dispose it.
            if (!ReferenceEquals(_plan, plan))
            {
                plan.Dispose();
            }
        }
    }

    /// <summary>Closes the panel, stopping its read and discarding what was unpacked; a running download or install is
    /// not stopped.</summary>
    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        Reset();
        RaiseCounts();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Reset();
        GC.SuppressFinalize(this);
    }

    private void ClearRows()
    {
        _filling++;

        var rows = Rows.ToList();

        foreach (var row in rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        Rows.Clear();

        // After the rows leave the screen, never before: disposing a drawn bitmap crashes the renderer.
        foreach (var row in rows)
        {
            row.Dispose();
        }

        StrandedFiles.Clear();
    }

    /// <summary>Empties the card for whatever comes next, stopping its read and no longer watching its download.</summary>
    private void Reset()
    {
        _opening++;

        // Forgotten before it is cancelled, since cancelling can run the reader's continuation at once.
        var reading = _reading;
        _reading = null;
        reading?.Cancel();

        IsReading = false;
        Detach();
        Switching = InstallSwitching.Off;
        ClearRows();

        // Disposing the plan deletes the staging the rows point at, so only once they are gone, and never while an
        // install is copying from it.
        if (!ReferenceEquals(_plan, _installing))
        {
            _plan?.Dispose();
        }

        _plan = null;
        _shown = null;
        _from = null;
        RaiseGrouping();
        _pending = null;
        _pendingFile = null;
        _pendingPicture = null;
        AttachedDownloadId = null;

        SourceName = null;
        TargetName = null;
        GameBananaNote = null;
        BlockedPageUrl = null;
        IsAskingForAddress = false;
        IsListingDownloads = false;
        IsAlreadyInstalled = false;
        _alreadyModId = null;
        InstalledCopies.Clear();
        IsChoosingFile = false;
        _choosingPage = null;
        FileChooser.Clear();
        ClearOtherGame();
        AddressProblem = null;
        IsDownloading = false;
        DownloadName = null;
        DownloadPercent = 0;
        IsDownloadUnmeasured = false;
        DownloadProgressText = null;
        DownloadRateText = null;
        DownloadRemainingText = null;
        _askTargetVariantId = null;
    }

    partial void OnIsReadingChanged(bool value)
    => OnPropertiesChanged(nameof(CanInstall), nameof(IsEmpty), nameof(HasSummary));

    partial void OnSourceNameChanged(string? value) => OnPropertyChanged(nameof(SummaryText));

    partial void OnTargetNameChanged(string? value) => OnPropertyChanged(nameof(Heading));
}
