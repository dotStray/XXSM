namespace Xxsm.Desktop.ViewModels;

/// <summary>"Update this mod?": downloads, lists every file change, and replaces the mod only on confirm.</summary>
/// <remarks>Runs on its own token, never a page's. The old version goes to the trash, with Undo.</remarks>
public sealed partial class ModUpdateViewModel : ObservableState, IDisposable
{
    private readonly IModUpdater _updater;
    private readonly IDownloadManager _downloads;
    private readonly GameContext _game;
    private readonly INotificationService _notifications;
    private readonly ViewModelWorkRunner _work;
    private readonly IUrlLauncher _urls;
    private readonly IUiDispatcher _ui;
    private readonly ITextCatalogue _text;
    private readonly Func<CancellationToken, Task> _rescan;
    private readonly IIniOriginalsService _iniOriginals;

    private ModUpdateSource? _source;
    private ModUpdatePlan? _plan;
    private DownloadJob? _job;
    private string? _modFolder;
    private string? _gameId;
    private CancellationTokenSource? _preparing;
    private Task _settled = Task.CompletedTask;

    /// <summary>Creates the panel.</summary>
    /// <param name="updater">Plans and applies the update.</param>
    /// <param name="downloads">Reports the download's progress.</param>
    /// <param name="game">The selected game, for its Mods folder.</param>
    /// <param name="notifications">Where the result, and its Undo, are said.</param>
    /// <param name="work">Turns an unexpected failure into a notice rather than a crash.</param>
    /// <param name="urls">Opens the mod's page when the site wants a browser.</param>
    /// <param name="ui">Brings the download's progress onto the window's thread.</param>
    /// <param name="text">The interface's wording.</param>
    /// <param name="rescan">Rescans the Mods folder after the mod changed.</param>
    /// <param name="iniOriginals">Says whether the mod has key or default changes to keep.</param>
    public ModUpdateViewModel(
        IModUpdater updater,
        IDownloadManager downloads,
        GameContext game,
        INotificationService notifications,
        ViewModelWorkRunner work,
        IUrlLauncher urls,
        IUiDispatcher ui,
        ITextCatalogue text,
        Func<CancellationToken, Task> rescan,
        IIniOriginalsService iniOriginals)
    {
        ArgumentNullException.ThrowIfNull(updater);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(urls);
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(rescan);
        ArgumentNullException.ThrowIfNull(iniOriginals);

        _updater = updater;
        _downloads = downloads;
        _game = game;
        _notifications = notifications;
        _work = work;
        _urls = urls;
        _ui = ui;
        _text = text;
        _rescan = rescan;
        _iniOriginals = iniOriginals;

        FileChooser = new GameBananaFileChooserViewModel(text);
        FileChooser.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GameBananaFileChooserViewModel.Selected))
            {
                OnPropertyChanged(nameof(CanContinue));
            }
        };
    }

    /// <summary>Whether the panel is on screen.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>The download owned by this update, kept through comparison and review.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanHide))]
    [NotifyCanExecuteChangedFor(nameof(HideCommand))]
    private string? _attachedDownloadId;

    /// <summary>Whether Downloads can bring this update back, and no replacement is in progress.</summary>
    public bool CanHide => AttachedDownloadId is not null && !IsApplying;

    /// <summary>Whether the installed version has key or default changes made in XXSM.</summary>
    [ObservableProperty]
    private bool _hasIniChanges;

    /// <summary>Whether those changes are made again in the new version. On unless deselected.</summary>
    [ObservableProperty]
    private bool _keepIniChanges = true;

    /// <summary>The lines not carried because the new version does not have them, in words; null when none.</summary>
    [ObservableProperty]
    private string? _iniMissingText;

    /// <summary>Each line of the new version's INI that becomes the user's value: the author's, then theirs.</summary>
    public ObservableCollection<ModUpdateIniLine> IniReplaced { get; } = [];

    /// <summary>Whether a line of the new version's INI becomes the user's value.</summary>
    public bool HasIniReplaced => IniReplaced.Count > 0;

    /// <summary>Whether the page is being read or the file downloaded and compared.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyPropertyChangedFor(nameof(CanChooseAnotherFile))]
    private bool _isPreparing;

    /// <summary>Whether the update is being applied.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanUpdate))]
    [NotifyPropertyChangedFor(nameof(CanChooseAnotherFile))]
    [NotifyPropertyChangedFor(nameof(CanHide))]
    [NotifyCanExecuteChangedFor(nameof(HideCommand))]
    private bool _isApplying;

    /// <summary>The mod's name, for the title.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitleText))]
    private string? _modName;

    /// <summary>"Update Frostdew Tail?"</summary>
    public string TitleText => ModName is { Length: > 0 } name
        ? _text.Format(nameof(Strings.ModUpdate_Title), name)
        : _text[nameof(Strings.ModUpdate_Heading)];

    /// <summary>Whether the new version's files are all the same as the installed ones.</summary>
    public bool IsIdentical => _plan is not null && Changes.Count == 0;

    /// <summary>What the panel is doing while it prepares: reading, downloading, comparing.</summary>
    [ObservableProperty]
    private string? _progressText;

    /// <summary>How far the download is, out of 100, or null before anything is known.</summary>
    [ObservableProperty]
    private double? _progressPercent;

    /// <summary>Why the update cannot go ahead, in the site's or the system's words, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    private string? _problem;

    /// <summary>The page to open when GameBanana wants a browser for the download, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBlocked))]
    private string? _blockedPageUrl;

    /// <summary>"1.3.1 → 1.4", or the one version known.</summary>
    [ObservableProperty]
    private string? _versionText;

    /// <summary>When the page last changed, in words, or null.</summary>
    [ObservableProperty]
    private string? _pageDateText;

    /// <summary>Said when the archive held several mods and the likeliest was taken.</summary>
    [ObservableProperty]
    private string? _fileNote;

    /// <summary>Which of the page's files the comparison is of, when it has several.</summary>
    [ObservableProperty]
    private string? _fileText;

    /// <summary>Said when a replaced .ini may hold the user's own edit.</summary>
    [ObservableProperty]
    private string? _editWarning;

    /// <summary>How many files stay as they are.</summary>
    [ObservableProperty]
    private string? _unchangedText;

    /// <summary>The page's files, when it has several, to choose one before anything downloads.</summary>
    public GameBananaFileChooserViewModel FileChooser { get; }

    /// <summary>Whether the panel is asking which of the page's files to update from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanContinue))]
    [NotifyPropertyChangedFor(nameof(CanChooseAnotherFile))]
    private bool _isChoosingFile;

    /// <summary>Every file added, replaced or removed.</summary>
    public ObservableCollection<ModUpdateChangeRowViewModel> Changes { get; } = [];

    /// <summary>Whether there is a list of changes to show.</summary>
    public bool HasPlan => _plan is not null;

    /// <summary>Whether the page has been read, so its version and date can be shown.</summary>
    public bool HasSource => _source is not null;

    /// <summary>Whether a file has been chosen and can be downloaded and compared.</summary>
    public bool CanContinue => IsChoosingFile && FileChooser.HasSelection;

    /// <summary>Whether the page has other files to go back to, after a comparison or a failed download.</summary>
    public bool CanChooseAnotherFile =>
        _source?.Page.HasFileChoice == true && !IsChoosingFile && !IsPreparing && !IsApplying;

    /// <summary>Whether there is something wrong to say.</summary>
    public bool HasProblem => Problem is { Length: > 0 };

    /// <summary>Whether the download was answered with a browser challenge.</summary>
    public bool IsBlocked => BlockedPageUrl is { Length: > 0 };

    /// <summary>Whether Update can be pressed.</summary>
    public bool CanUpdate => _plan is not null && !IsPreparing && !IsApplying;

    /// <summary>Completes when the panel has finished whatever it started last.</summary>
    /// <returns>A task that completes when the list, or the reason, is on screen.</returns>
    public Task WhenSettledAsync() => _settled;

    /// <summary>Opens the panel on a mod and starts preparing its update.</summary>
    /// <param name="modFolder">The mod, which must be linked to a GameBanana page.</param>
    /// <returns>A task that completes when the list of changes, or the reason, is on screen.</returns>
    public Task OpenAsync(string modFolder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolder);

        Close();

        _modFolder = modFolder;
        _gameId = _game.GameId;
        ModName = _game.Inventory?.AllMods.FirstOrDefault(mod => PathComparer.AreEqual(mod.Path, modFolder))?.DisplayName;
        IsOpen = true;

        return _settled = PrepareAsync(fileId: null);
    }

    /// <summary>Downloads the file chosen and lists what it would change.</summary>
    /// <returns>A task that completes when the list of changes, or the reason, is on screen.</returns>
    [RelayCommand]
    public Task ContinueAsync()
    {
        if (!CanContinue || FileChooser.Selected?.Id is not { } fileId)
        {
            return Task.CompletedTask;
        }

        return _settled = PrepareAsync(fileId);
    }

    /// <summary>Puts the comparison away and goes back to the page's files. The download stays on the list.</summary>
    [RelayCommand]
    public void ChooseAnotherFile()
    {
        if (!CanChooseAnotherFile)
        {
            return;
        }

        ClearPlan();
        IsChoosingFile = true;
        RaisePlanChanged();
    }

    /// <summary>Replaces the mod with the new version, then says so with an Undo.</summary>
    [RelayCommand]
    public async Task UpdateAsync()
    {
        if (_plan is not { } plan || _game.ModsDirectory is not { Length: > 0 } mods || !CanUpdate)
        {
            return;
        }

        IsApplying = true;
        ModUpdateResult? result = null;

        try
        {
            await _work.RunAsync(
                _text[nameof(Strings.ModUpdate_Heading)],
                async ct =>
                {
                    try
                    {
                        plan.KeepIniChanges = KeepIniChanges;
                        result = await _updater.ApplyAsync(plan, mods, ct).ConfigureAwait(true);
                    }
                    catch (XxsmException ex)
                    {
                        Problem = ex.Message;
                    }
                },
                CancellationToken.None).ConfigureAwait(true);
        }
        finally
        {
            IsApplying = false;
        }

        if (result is null)
        {
            return;
        }

        var name = ModName ?? plan.DisplayName;
        Close();

        _notifications.AddWithUndo(
            NotificationSeverity.Information,
            _text[nameof(Strings.ModUpdate_Heading)],
            (result.Version is { Length: > 0 } version
                ? _text.Format(nameof(Strings.ModUpdate_Done_Version), name, version)
                : _text.Format(nameof(Strings.ModUpdate_Done), name)) + Carried(result.Carried),
            undo: async () =>
            {
                var undone = await _work.RunAsync(
                    _text[nameof(Strings.ModUpdate_Heading)],
                    async ct =>
                    {
                        await _updater.UndoAsync(result, mods, ct).ConfigureAwait(true);
                        await _rescan(ct).ConfigureAwait(true);
                    },
                    CancellationToken.None).ConfigureAwait(true);

                return undone;
            },
            actionText: _text[nameof(Strings.Notifications_Undo)],
            afterDismiss: () =>
            {
                _notifications.Add(
                    NotificationSeverity.Information,
                    _text[nameof(Strings.ModUpdate_Heading)],
                    _text.Format(nameof(Strings.ModUpdate_Undone), name));
            });

        await _rescan(CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>Takes only the panel away; its download and comparison keep running.</summary>
    [RelayCommand(CanExecute = nameof(CanHide))]
    public void Hide()
    {
        if (CanHide)
        {
            IsOpen = false;
        }
    }

    /// <summary>Restores the existing update instead of opening an ordinary install for its archive.</summary>
    public bool TryShowDownload(string id)
    {
        if (AttachedDownloadId != id)
        {
            return false;
        }

        IsOpen = true;
        return true;
    }

    /// <summary>Retries this update's download with its original target and selected file, without showing the panel.</summary>
    public bool TryRetryDownload(string id)
    {
        if (AttachedDownloadId != id)
        {
            return false;
        }

        if (!IsPreparing && !IsApplying && _downloads.Jobs.FirstOrDefault(job => job.Id == id) is { } job)
        {
            _settled = PrepareAsync(job.Record.FileId);
        }

        return true;
    }

    /// <summary>Stops whatever is being prepared and takes the panel away. The download stays on the list.</summary>
    [RelayCommand]
    public void Close()
    {
        _preparing?.Cancel();
        _preparing = null;

        StopWatching();
        ClearPlan();
        _source = null;
        _modFolder = null;
        _gameId = null;
        AttachedDownloadId = null;

        IsOpen = false;
        IsPreparing = false;
        IsChoosingFile = false;
        FileChooser.Clear();
        ModName = null;
        ProgressText = null;
        ProgressPercent = null;
        VersionText = null;
        PageDateText = null;

        RaisePlanChanged();
    }

    /// <summary>Opens the mod's page, for fetching the file in a browser when the site asks for one.</summary>
    [RelayCommand]
    public Task OpenPageAsync() => BlockedPageUrl is { Length: > 0 } address
        ? _urls.OpenAsync(address, CancellationToken.None)
        : Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose() => Close();

    private void Watch(DownloadJob job)
    {
        _job = job;
        AttachedDownloadId = job.Id;
        _downloads.Progress += OnProgress;
        _ui.Post(() => ShowProgress(job));
    }

    private void StopWatching()
    {
        _downloads.Progress -= OnProgress;
        _job = null;
    }

    private void OnProgress(object? sender, DownloadChange change)
    {
        if (ReferenceEquals(change.Job, _job))
        {
            _ui.Post(() => ShowProgress(change.Job));
        }
    }

    private void ShowProgress(DownloadJob job)
    {
        if (!ReferenceEquals(job, _job))
        {
            return;
        }

        ProgressPercent = job.Fraction is { } fraction ? fraction * 100 : null;
        ProgressText = job.TotalBytes is { } total
            ? _text.Format(nameof(Strings.ModUpdate_Downloading), Megabytes(job.Bytes), Megabytes(total))
            : _text[nameof(Strings.ModUpdate_Reading)];
    }

    private static string Megabytes(long bytes) =>
        (bytes / 1_048_576d).ToString("0.0", System.Globalization.CultureInfo.CurrentCulture);

    private void RaisePlanChanged()
    {
        OnPropertiesChanged(
            nameof(HasPlan), nameof(HasSource), nameof(IsIdentical), nameof(CanUpdate), nameof(CanContinue),
            nameof(CanChooseAnotherFile));
    }
}
