using Xxsm.Desktop.ViewModels.FirstRun;

namespace Xxsm.Desktop.ViewModels;

/// <summary>The shell: the rail, the game selector and the page on screen. It alone loads the game.</summary>
public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IGameIconProvider _icons;
    private readonly IAppSettingsStore _settings;
    private readonly IPackService _packs;
    private readonly IPackInstaller _installer;
    private readonly IGameDataService _gameData;
    private readonly IModRepository _mods;
    private readonly UpdateCheckRun _updates;
    private readonly IThemeApplier _themeApplier;
    private readonly INotificationService _notifications;
    private readonly ViewModelWorkRunner _runner;
    private readonly ITextCatalogue _text;
    private readonly ILogger _logger;
    private readonly NavigationItemViewModel _charactersItem;
    private readonly NavigationItemViewModel _notificationsItem;
    private readonly NavigationItemViewModel _modsItem;
    private readonly NavigationItemViewModel _packsItem;
    private readonly PackUpdateWatcher _packUpdates;
    private readonly AppUpdateWatcher _appUpdates;
    private readonly NavigationItemViewModel _settingsItem;
    private readonly StudioPageViewModel _studio;
    private readonly PacksPageViewModel _packsPage;
    private readonly NavigationItemViewModel _studioItem;
    private readonly StudioVisibility _studioVisibility;
    private readonly ColumnWidthMemory _columnWidths;
    private readonly IReadOnlyList<NavigationItemViewModel> _allItems;
    private readonly SortReviewViewModel _sortReview;
    private readonly ModInstallViewModel _install;

    /// <summary>What is downloading now, and what has been.</summary>
    public DownloadsViewModel Downloads { get; }

    /// <summary>The notices popped up over the window.</summary>
    public NoticePopupsViewModel NoticePopups { get; }

    private bool _isSwitchingGame;

    private bool _isDetailRemembered;

    /// <summary>Creates the shell.</summary>
    public MainWindowViewModel(
        GameContext game,
        IAppSettingsStore settings,
        IPackService packs,
        IPackInstaller installer,
        IGameDataService gameData,
        IModRepository mods,
        UpdateCheckRun updates,
        IThemeApplier themeApplier,
        INotificationService notifications,
        ViewModelWorkRunner runner,
        ITextCatalogue text,
        ShellPages pages,
        FirstRunViewModel firstRun,
        CharacterDetailPageViewModel detail,
        IGameIconProvider icons,
        StudioVisibility studioVisibility,
        ColumnWidthMemory columnWidths,
        DownloadsViewModel downloads,
        SortReviewViewModel sortReview,
        ModInstallViewModel install,
        PackUpdateWatcher packUpdates,
        AppUpdateWatcher appUpdates,
        NoticePopupsViewModel noticePopups,
        ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(gameData);
        ArgumentNullException.ThrowIfNull(mods);
        ArgumentNullException.ThrowIfNull(themeApplier);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(firstRun);
        ArgumentNullException.ThrowIfNull(detail);
        ArgumentNullException.ThrowIfNull(icons);
        ArgumentNullException.ThrowIfNull(studioVisibility);
        ArgumentNullException.ThrowIfNull(columnWidths);
        ArgumentNullException.ThrowIfNull(downloads);
        ArgumentNullException.ThrowIfNull(sortReview);
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(packUpdates);
        _packUpdates = packUpdates;
        ArgumentNullException.ThrowIfNull(appUpdates);
        _appUpdates = appUpdates;
        ArgumentNullException.ThrowIfNull(noticePopups);
        NoticePopups = noticePopups;
        ArgumentNullException.ThrowIfNull(logger);
        _logger = logger.ForContext<MainWindowViewModel>();
        _columnWidths = columnWidths;
        _sortReview = sortReview;
        _install = install;
        Downloads = downloads;

        Game = game;
        _icons = icons;
        _settings = settings;
        _packs = packs;
        _installer = installer;
        _gameData = gameData;
        _mods = mods;
        _updates = updates;
        _themeApplier = themeApplier;
        _notifications = notifications;
        _runner = runner;
        _text = text;
        FirstRun = firstRun;
        Detail = detail;
        _studio = pages.Studio;
        _packsPage = pages.Packs;

        Title = $"{AppInfo.DisplayName} {AppInfo.ShortVersion}";
        VersionText = text.Format(nameof(Strings.Common_Version), AppInfo.ShortVersion);

        _notificationsItem = new NavigationItemViewModel(
            _text[nameof(Strings.Nav_Notifications)], "notices", pages.Notifications);

        _modsItem = new NavigationItemViewModel(_text[nameof(Strings.Nav_Mods)], "mods", pages.Mods);

        _packsItem = new NavigationItemViewModel(_text[nameof(Strings.Nav_Packs)], "packs", pages.Packs);

        _studioItem = new NavigationItemViewModel(_text[nameof(Strings.Nav_Studio)], "studio", pages.Studio);

        _settingsItem = new NavigationItemViewModel(
            _text[nameof(Strings.Nav_Settings)], "settings", pages.Settings);

        _charactersItem = new NavigationItemViewModel(
            _text[nameof(Strings.Nav_Characters)], "characters", pages.Characters);

        _allItems =
        [
            _charactersItem,
            _modsItem,
            _packsItem,
            _studioItem,
            new NavigationItemViewModel(_text[nameof(Strings.Nav_Profiles)], "profiles", pages.Profiles),
            _notificationsItem,
            _settingsItem,
        ];

        _studioVisibility = studioVisibility;
        NavigationItems = [.. _allItems.Where(item => item != _studioItem || studioVisibility.IsShown)];

        // Both are singletons: this subscription lives as long as the shell.
        studioVisibility.PropertyChanged += OnStudioVisibilityChanged;

        game.PropertyChanged += OnGameChanged;

        _selectedNavigationItem = NavigationItems[0];
        _currentPage = NavigationItems[0].Page;
    }

    /// <summary>The window title. The short version: the full one carries a commit hash.</summary>
    public string Title { get; }

    /// <summary>"version 1.0.0", for the footer.</summary>
    public string VersionText { get; }

    /// <summary>The selected game and everything derived from it.</summary>
    public GameContext Game { get; }

    /// <summary>The setup flow.</summary>
    public FirstRunViewModel FirstRun { get; }

    /// <summary>The character detail view.</summary>
    public CharacterDetailPageViewModel Detail { get; }

    /// <summary>The rail's entries, in order. Pack Studio's is here only while it is switched on.</summary>
    public ObservableCollection<NavigationItemViewModel> NavigationItems { get; }

    /// <summary>The installed games, which is what the selector offers.</summary>
    public ObservableCollection<GameOptionViewModel> Games { get; } = [];

    /// <summary>Whether any game has a pack installed.</summary>
    public bool HasGames => Games.Count > 0;

    /// <summary>Whether the setup flow is showing instead of the shell.</summary>
    [ObservableProperty]
    private bool _isFirstRun;

    /// <summary>The rail entry that is selected.</summary>
    [ObservableProperty]
    private NavigationItemViewModel? _selectedNavigationItem;

    /// <summary>The page on screen.</summary>
    [ObservableProperty]
    private PageViewModel? _currentPage;

    /// <summary>Whether anything long-running is in flight, the shell's or the page's, as one answer.</summary>
    public bool IsWorking => IsBusy || CurrentPage is { IsBusy: true };

    /// <summary>What is happening, for the indicator. Never empty while it is showing.</summary>
    public string WorkingMessage =>
        BusyMessage ?? CurrentPage?.BusyMessage ?? _text[nameof(Strings.Shell_Busy)];

    /// <summary>The game the selector is showing.</summary>
    [ObservableProperty]
    private GameOptionViewModel? _selectedGame;

    /// <summary>Starts the shell: settings, theme, installed games; no network before the first frame.</summary>
    public Task InitializeAsync() =>
        _runner.RunAsync(
            AppInfo.DisplayName,
            async ct =>
            {
                var settings = await _settings.ReadAsync(ct).ConfigureAwait(true);

                _themeApplier.Apply(settings.Theme);
                _menuHiddenWhenWide = settings.MenuHidden;
                IsMenuOpen = !IsNarrow && !_menuHiddenWhenWide;
                _studioVisibility.IsShown = settings.ShowPackStudio;
                _columnWidths.Load(settings);
                IsFirstRun = !settings.FirstRunCompleted;

                await LoadGamesAsync(settings, SelectedGame?.GameId, ct).ConfigureAwait(true);

                await Downloads.LoadAsync(ct).ConfigureAwait(true);

                // Never the version in use, so nothing loaded above changes under the grid.
                await _packsPage.RemoveOldVersionsAsync(null, ct).ConfigureAwait(true);

                if (!IsFirstRun)
                {
                    _packUpdates.Start();
                }

                _appUpdates.Start();
            },
            ActivationToken);

    /// <summary>Runs the background update check when switched on and a mod is due; a failure only warns.</summary>
    private async Task CheckForUpdatesAsync(AppSettings settings, CancellationToken cancellationToken)
    {
        if (settings.GameBanana is not { Enabled: true, CheckForUpdates: true }
            || Game.ModsDirectory is not { Length: > 0 } directory)
        {
            return;
        }

        // Shared with the pages' Check now, and not cancelled by switching game.
        cancellationToken.ThrowIfCancellationRequested();
        await _updates.RunAsync(directory, force: false).ConfigureAwait(true);
    }

    /// <summary>Whether Pack Studio has a change that is not on disk yet.</summary>
    public bool HasUnsavedWork => _studio.HasUnsavedChanges;

    /// <summary>Says what a reset at this start did, on the first screen and in the notices.</summary>
    /// <param name="result">What the reset moved and could not move, or null when it could not run.</param>
    /// <param name="problem">Why it could not run, or null when it ran.</param>
    public void ReportReset(FactoryResetResult? result, string? problem)
    {
        var failures = result?.Failed ?? [];

        var note = result is null
            ? null
            : _text.Format(nameof(Strings.Reset_Done), _text.Items(result.Moved.Count));

        var trouble = problem is not null
            ? _text.Format(nameof(Strings.Reset_Problem), problem)
            : failures.Count > 0
                ? _text.Format(
                    nameof(Strings.Reset_Partial),
                    _text.Items(failures.Count),
                    string.Join(Environment.NewLine, failures.Select(failure => failure.Message)))
                : null;

        FirstRun.ResetNote = note;
        FirstRun.ResetProblem = trouble;

        _notifications.Add(
            trouble is null ? NotificationSeverity.Information : NotificationSeverity.Warning,
            _text[nameof(Strings.Settings_Reset_Heading)],
            string.Join(Environment.NewLine, new[] { note, trouble }.OfType<string>()));
    }

    /// <summary>Writes anything Pack Studio has not saved yet, before the window closes.</summary>
    /// <returns>A task that completes when Studio's work is on disk, or its write has failed.</returns>
    public Task PrepareToCloseAsync(CancellationToken cancellationToken) => _studio.FlushAsync(cancellationToken);

    /// <inheritdoc />
    protected override void OnActivated()
    {
        _notifications.PropertyChanged += OnNotificationsChanged;
        _packUpdates.PropertyChanged += OnPackUpdatesChanged;
        Downloads.OpenRequested += OnDownloadOpenRequested;
        NoticePopups.Activate();
        CurrentPage?.Activate();
    }

    /// <inheritdoc />
    protected override void OnDeactivated()
    {
        _notifications.PropertyChanged -= OnNotificationsChanged;
        _packUpdates.PropertyChanged -= OnPackUpdatesChanged;
        Downloads.OpenRequested -= OnDownloadOpenRequested;
        NoticePopups.Deactivate();

        foreach (var item in _allItems)
        {
            item.Page.Deactivate();
        }

        FirstRun.Deactivate();
    }

    private void OnStudioVisibilityChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not nameof(StudioVisibility.IsShown))
        {
            return;
        }

        if (_studioVisibility.IsShown)
        {
            if (!NavigationItems.Contains(_studioItem))
            {
                NavigationItems.Insert(NavigationItems.IndexOf(_packsItem) + 1, _studioItem);
            }

            return;
        }

        if (ReferenceEquals(SelectedNavigationItem, _studioItem) || ReferenceEquals(CurrentPage, _studio))
        {
            SelectedNavigationItem = NavigationItems[0];
        }

        NavigationItems.Remove(_studioItem);
    }

    private void OnPageBusyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(IsBusy) or nameof(BusyMessage))
        {
            RaiseWorkingChanged();
        }
    }

    /// <inheritdoc />
    /// <remarks>Watches <c>IsBusy</c>, declared on the base class, whose generated hooks are the base's.</remarks>
    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);

        if (e.PropertyName is nameof(IsBusy) or nameof(BusyMessage))
        {
            RaiseWorkingChanged();
        }
    }

    private void RaiseWorkingChanged() => OnPropertiesChanged(nameof(IsWorking), nameof(WorkingMessage));

    partial void OnIsFirstRunChanged(bool value)
    {
        if (value)
        {
            CurrentPage?.Deactivate();
            FirstRun.Activate();
        }
        else
        {
            FirstRun.Deactivate();

            if (IsActive)
            {
                CurrentPage?.Activate();
            }
        }
    }

    /// <summary>A window at least this wide has the menu beside the page; narrower opens it over the page.</summary>
    public const double MenuBesideWidth = 960;

    private bool _menuHiddenWhenWide;

    /// <summary>Whether the menu is showing, beside the page or over it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMenuBeside), nameof(IsMenuOver), nameof(MenuToggleText))]
    private bool _isMenuOpen = true;

    /// <summary>Whether the window is narrower than <see cref="MenuBesideWidth"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMenuBeside), nameof(IsMenuOver))]
    private bool _isNarrow;

    private bool _menuOpenedForGame;

    /// <summary>Whether the game selector's list is dropped down.</summary>
    [ObservableProperty]
    private bool _isGameListOpen;

    private void OnPackUpdatesChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PackUpdateWatcher.WaitingCount))
        {
            _packsItem.BadgeCount = _packUpdates.WaitingCount;
        }
    }

    private void OnNotificationsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(INotificationService.UnreadCount))
        {
            _notificationsItem.BadgeCount = _notifications.UnreadCount;
        }
    }
}
