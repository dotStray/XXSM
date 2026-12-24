namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>The Game Pack browser: what is on offer, what is installed, and moving between the two.</summary>
/// <remarks>Unlike the game selector, it reads the network; opening it is the refresh.</remarks>
public sealed partial class PacksPageViewModel : PageViewModel, IRefreshablePage
{
    private readonly IGameIconProvider _icons;
    private readonly IPackService _packs;
    private readonly IInstalledPacks _installed;
    private readonly INotificationService _notifications;
    private readonly IUiDispatcher _ui;
    private readonly ViewModelWorkRunner _runner;
    private readonly PackInstallFollowUp _followUp;
    private readonly ISkippedUpdatesStore _skippedStore;
    private readonly IPackChangesStore _changesStore;
    private readonly PackUpdateWatcher _packUpdates;
    private readonly IStoragePicker _picker;
    private readonly Func<CancellationToken, Task> _reloadGames;
    private readonly Func<string, Task> _editInStudio;
    private int _refreshNumber;

    /// <summary>Creates the page.</summary>
    public PacksPageViewModel(
        IPackService packs,
        IInstalledPacks installed,
        INotificationService notifications,
        ViewModelWorkRunner runner,
        PackInstallFollowUp followUp,
        ISkippedUpdatesStore skippedStore,
        IPackChangesStore changesStore,
        PackUpdateWatcher packUpdates,
        IStoragePicker picker,
        ITextCatalogue text,
        IGameIconProvider icons,
        StudioVisibility studio,
        IUiDispatcher ui,
        Func<CancellationToken, Task> reloadGames,
        Func<string, Task> editInStudio)
        : base(text)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _ui = ui;
        ArgumentNullException.ThrowIfNull(icons);
        _icons = icons;
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(installed);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentNullException.ThrowIfNull(skippedStore);
        ArgumentNullException.ThrowIfNull(changesStore);
        ArgumentNullException.ThrowIfNull(packUpdates);
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(reloadGames);
        ArgumentNullException.ThrowIfNull(editInStudio);
        ArgumentNullException.ThrowIfNull(studio);

        _packs = packs;
        _installed = installed;
        _notifications = notifications;
        _runner = runner;
        _followUp = followUp;
        _skippedStore = skippedStore;
        _changesStore = changesStore;
        _packUpdates = packUpdates;
        _picker = picker;
        _reloadGames = reloadGames;
        _editInStudio = editInStudio;
        Studio = studio;
    }

    /// <summary>Whether Pack Studio is switched on; <em>Edit in Studio</em> shows only then.</summary>
    public StudioVisibility Studio { get; }

    /// <inheritdoc />
    public override string Heading => Text[nameof(Strings.Packs_Heading)];

    /// <summary>Every game any configured source offers, plus anything already installed.</summary>
    public ObservableCollection<PackChoiceViewModel> Packs { get; } = [];

    /// <summary>Sources that could not be read, and why.</summary>
    public ObservableCollection<RegistryFailure> Failures { get; } = [];

    /// <summary>Whether there is anything to show.</summary>
    public bool HasPacks => Packs.Count > 0;

    /// <summary>Whether a source failed. Not an error on its own.</summary>
    public bool HasFailures => Failures.Count > 0;

    /// <summary>Whether the empty state should be shown instead of the list.</summary>
    public bool IsEmpty => !IsBusy && Packs.Count == 0;

    /// <summary>Fetches the catalogue from every configured source.</summary>
    [RelayCommand]
    public Task RefreshAsync()
    {
        var refresh = ++_refreshNumber;
        IsBusy = true;
        BusyMessage = Text[nameof(Strings.Packs_Loading)];
        Notify();

        return _runner.RunAsync(
            Text[nameof(Strings.Packs_Heading)],
            async ct =>
            {
                try
                {
                    var catalog = await _packs.GetCatalogAsync(cancellationToken: ct)
                        .ConfigureAwait(true);

                    var choices = new List<PackChoiceViewModel>();

                    foreach (var entry in catalog.Entries)
                    {
                        if (refresh != _refreshNumber)
                        {
                            return;
                        }

                        choices.Add(new PackChoiceViewModel(
                            entry,
                            Text,
                            await CountWithheldAsync(entry.GameId, ct).ConfigureAwait(true),
                            entry.IsInstalled && _installed.HasCorrections(entry.GameId),
                            catalog.RemoveOldVersionsAfterDays,
                            (row, keep) => Track(KeepVersionAsync(row, keep)))
                        {
                            Icon = _icons.Installed(entry.GameId, entry.DisplayName),
                            HasWhatsNew = await HasWhatsNewAsync(entry, ct).ConfigureAwait(true),
                            Contents = await ContentsAsync(entry, ct).ConfigureAwait(true),
                        });
                    }

                    if (refresh != _refreshNumber || ct.IsCancellationRequested)
                    {
                        return;
                    }

                    var expanded = Packs.Where(pack => pack.IsVersionsExpanded)
                        .Select(pack => pack.GameId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    foreach (var choice in choices)
                    {
                        choice.IsVersionsExpanded = expanded.Contains(choice.GameId);
                    }

                    _packUpdates.Recount(catalog);
                    CollectionItems.Replace(Packs, () => choices);
                    CollectionItems.Replace(Failures, () => catalog.Failures);
                }
                finally
                {
                    if (refresh == _refreshNumber)
                    {
                        IsBusy = false;
                        BusyMessage = null;
                        Notify();
                    }
                }
            },
            ActivationToken);
    }

    /// <summary><em>What's new</em>: what a game's last update changed.</summary>
    public WhatsNewViewModel WhatsNew => _followUp.WhatsNew;

    /// <summary>The <em>Skipped updates</em> review, after an update that withheld changes from an edit.</summary>
    public SkippedUpdatesViewModel SkippedUpdates => _followUp.SkippedUpdates;

    /// <summary>The offer to clear corrections an installed pack now makes itself.</summary>
    public CaughtUpCorrectionsViewModel CaughtUp => _followUp.CaughtUp;

    /// <summary>Whether a panel is over the page.</summary>
    public bool IsAnyPanelOpen => _followUp.IsAnyPanelOpen;

    /// <summary>Downloads, verifies and installs one game's pack.</summary>
    /// <param name="choice">The game to install or update.</param>
    [RelayCommand]
    public Task InstallAsync(PackChoiceViewModel? choice)
    {
        if (choice is null)
        {
            return Task.CompletedTask;
        }

        IsBusy = true;
        BusyMessage = Text.Format(nameof(Strings.Packs_Working_Game), choice.DisplayName);
        Notify();
        choice.ShowProgress(new PackInstallProgress(PackInstallStage.Downloading, 0, null), Text);

        return _runner.RunAsync(
            choice.DisplayName,
            async ct =>
            {
                try
                {
                    var result = await _packs
                        .InstallAsync(choice.GameId, progress: choice.ProgressOn(_ui, Text), cancellationToken: ct)
                        .ConfigureAwait(true);

                    _notifications.Add(NotificationSeverity.Information, choice.DisplayName, Describe(result, choice.DisplayName));

                    // The selector is built from what is installed: rebuild it before the new game can be chosen.
                    await _reloadGames(ct).ConfigureAwait(true);
                    await _followUp.AfterInstallAsync(result, choice.DisplayName, ct).ConfigureAwait(true);
                    await RemoveOldVersionsAsync(choice.GameId, ct).ConfigureAwait(true);
                }
                finally
                {
                    IsBusy = false;
                    BusyMessage = null;
                    choice.ClearProgress();
                    Notify();
                }

                await RefreshAsync().ConfigureAwait(true);
            },
            ActivationToken);
    }

    /// <summary>What an install did, naming the game as the card does rather than by its id.</summary>
    /// <param name="result">What happened.</param>
    /// <param name="displayName">The game's name.</param>
    /// <returns>The sentence.</returns>
    internal string Describe(PackOperationResult result, string displayName) => result switch
    {
        { Outcome: PackOperationOutcome.Installed, PreviousVersion: { Length: > 0 } from, PackVersion: { } to }
            when !string.Equals(from, to, StringComparison.Ordinal) =>
            Text.Format(nameof(Strings.Packs_Updated_Notice), displayName, PackVersionText.Display(from), PackVersionText.Display(to)),
        { Outcome: PackOperationOutcome.Installed, PackVersion: { } version } =>
            Text.Format(nameof(Strings.Packs_Installed_Notice), displayName, PackVersionText.Display(version)),
        _ => result.Message,
    };

    /// <summary>Installs a pack zip someone handed over, with the same checks as one from a registry.</summary>
    [RelayCommand]
    public Task ImportFromFileAsync() =>
        _runner.RunAsync(
            Heading,
            async ct =>
            {
                var file = await _picker
                    .PickFileAsync(
                        Text[nameof(Strings.Packs_ImportFile_Title)],
                        [new FileTypeFilter(Text[nameof(Strings.Packs_ImportFile_Type)], [".zip"])],
                        null,
                        ct)
                    .ConfigureAwait(true);

                if (file is null)
                {
                    return;
                }

                IsBusy = true;
                BusyMessage = Text[nameof(Strings.Packs_Working)];
                Notify();

                try
                {
                    var result = await _packs.ImportAsync(file, cancellationToken: ct).ConfigureAwait(true);
                    var name = Packs.FirstOrDefault(p => string.Equals(p.GameId, result.GameId, StringComparison.OrdinalIgnoreCase))?.DisplayName
                               ?? result.GameId;
                    _notifications.Add(NotificationSeverity.Information, name, Describe(result, name));
                    await _reloadGames(ct).ConfigureAwait(true);
                    await _followUp.AfterInstallAsync(result, name, ct).ConfigureAwait(true);
                }
                finally
                {
                    IsBusy = false;
                    BusyMessage = null;
                    Notify();
                }

                await RefreshAsync().ConfigureAwait(true);
            },
            ActivationToken);

    /// <summary>The game waiting on its "Remove it?" question, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRemoveOpen), nameof(RemoveQuestion), nameof(RemoveCorrectionsText), nameof(CanRemoveCorrections))]
    private PackChoiceViewModel? _packToRemove;

    /// <summary>Whether the user's corrections for the game go too. Unticked each time the question opens.</summary>
    [ObservableProperty]
    private bool _removeCorrections;

    /// <summary>Whether the question is showing.</summary>
    public bool IsRemoveOpen => PackToRemove is not null;

    /// <summary>"Remove the pack for Genshin Impact? …".</summary>
    public string RemoveQuestion => PackToRemove is { } choice
        ? Text.Format(nameof(Strings.Packs_Remove_Question), choice.DisplayName)
        : string.Empty;

    /// <summary>Whether there are corrections to offer to remove: the box shows only then.</summary>
    public bool CanRemoveCorrections => PackToRemove is { HasCorrections: true };

    /// <summary>"Also remove my corrections and characters for Genshin Impact".</summary>
    public string RemoveCorrectionsText => PackToRemove is { } choice
        ? Text.Format(nameof(Strings.Packs_Remove_Corrections), choice.DisplayName)
        : string.Empty;

    /// <inheritdoc />
    protected override void OnActivated()
    {
        _followUp.PropertyChanged += OnPanelChanged;
        _followUp.QueueChanged += OnQueueChanged;
        SkippedUpdates.PropertyChanged += OnSkippedUpdatesChanged;
        Track(RefreshAsync());

        _followUp.ShowQueued();
    }

    /// <inheritdoc />
    protected override void OnDeactivated()
    {
        _followUp.PropertyChanged -= OnPanelChanged;
        _followUp.QueueChanged -= OnQueueChanged;
        SkippedUpdates.PropertyChanged -= OnSkippedUpdatesChanged;
    }

    private void OnPanelChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PackInstallFollowUp.IsAnyPanelOpen))
        {
            OnPropertyChanged(nameof(IsAnyPanelOpen));

            if (!_followUp.IsAnyPanelOpen)
            {
                _followUp.ShowQueued();
            }
        }
    }

    private void OnQueueChanged(object? sender, EventArgs e)
    {
        if (_followUp.ShowQueued())
        {
            Track(RefreshAsync());
        }
    }

    private void OnSkippedUpdatesChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // Taking a field leaves fewer withheld: the card's button has to agree.
        if (e.PropertyName is nameof(SkippedUpdatesViewModel.IsOpen) && !SkippedUpdates.IsOpen)
        {
            Track(RefreshAsync());
        }
    }

    private void Notify() => OnPropertiesChanged(nameof(HasPacks), nameof(HasFailures), nameof(IsEmpty));
}
