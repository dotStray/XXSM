namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>The settings page: every change is written as it is made, and all of it is in <c>xxsm config</c>.</summary>
public sealed partial class SettingsPageViewModel : PageViewModel
{
    private readonly IGameIconProvider _icons;
    private readonly GameContext _game;
    private readonly IAppSettingsStore _settings;
    private readonly IPackPreferencesStore _packPreferences;
    private readonly IPackService _packs;
    private readonly IModsFolderProbe _probe;
    private readonly IStoragePicker _folders;
    private readonly IThemeApplier _themeApplier;
    private readonly INotificationService _notifications;
    private readonly ViewModelWorkRunner _runner;
    private readonly IAppPaths _paths;
    private readonly Func<CancellationToken, Task> _rescan;
    private readonly IDownloadManager _downloads;
    private readonly UpdateCheckRun _updates;
    private readonly Func<CancellationToken, Task> _reloadGame;
    private readonly StudioVisibility _studio;
    private readonly IFactoryReset _reset;
    private readonly IApplicationRestarter _restarter;

    /// <summary>Serialises this page's writes, so two quick changes cannot both read the old file.</summary>
    private readonly SemaphoreSlim _saveLock = new(1, 1);

    private readonly ITextOverrideStore _textOverrides;
    private readonly IFolderLauncher _launcher;

    private bool _isLoading;

    /// <summary>Creates the page.</summary>
    public SettingsPageViewModel(
        GameContext game,
        IAppSettingsStore settings,
        IPackPreferencesStore packPreferences,
        IPackService packs,
        IModsFolderProbe probe,
        IStoragePicker folders,
        IThemeApplier theme,
        INotificationService notifications,
        ViewModelWorkRunner runner,
        IAppPaths paths,
        ITextCatalogue text,
        ITextOverrideStore textOverrides,
        IFolderLauncher launcher,
        IGameIconProvider icons,
        StudioVisibility studio,
        UpdateCheckRun updates,
        IDownloadManager downloads,
        IFactoryReset reset,
        IApplicationRestarter restarter,
        Func<CancellationToken, Task> reloadGame,
        Func<CancellationToken, Task> rescan)
        : base(text)
    {
        ArgumentNullException.ThrowIfNull(rescan);
        _rescan = rescan;
        ArgumentNullException.ThrowIfNull(reset);
        _reset = reset;
        ArgumentNullException.ThrowIfNull(restarter);
        _restarter = restarter;
        ArgumentNullException.ThrowIfNull(updates);
        _updates = updates;
        ArgumentNullException.ThrowIfNull(downloads);
        _downloads = downloads;
        ArgumentNullException.ThrowIfNull(icons);
        _icons = icons;
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(packPreferences);
        ArgumentNullException.ThrowIfNull(packs);
        ArgumentNullException.ThrowIfNull(probe);
        ArgumentNullException.ThrowIfNull(folders);
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(textOverrides);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(studio);
        ArgumentNullException.ThrowIfNull(reloadGame);

        _game = game;
        _studio = studio;
        _settings = settings;
        _packPreferences = packPreferences;
        _packs = packs;
        _probe = probe;
        _folders = folders;
        _themeApplier = theme;
        _notifications = notifications;
        _runner = runner;
        _paths = paths;
        _textOverrides = textOverrides;
        _launcher = launcher;
        _reloadGame = reloadGame;

        SettingsPath = settings.SettingsPath;
        PacksPath = packPreferences.PreferencesPath;
        PacksDirectory = paths.PacksDirectory;
        OverlaysDirectory = paths.OverlaysDirectory;
        LogsDirectory = paths.LogsDirectory;
        CacheDirectory = paths.CacheDirectory;
    }

    /// <inheritdoc />
    public override string Heading => Text[nameof(Strings.Settings_Heading)];

    // Appearance

    /// <summary>The chosen colour scheme.</summary>
    [ObservableProperty]
    private AppTheme _theme = AppTheme.System;

    // Pack Studio

    /// <summary>Whether Pack Studio is in the rail. Off by default: it is for making or publishing a pack.</summary>
    [ObservableProperty]
    private bool _showPackStudio;

    /// <summary>Whether XXSM asks at start and daily if a newer version is out. On by default.</summary>
    [ObservableProperty]
    private bool _checkForAppUpdates;

    // This game

    /// <summary>Whether a game is selected, so the per-game section has a subject.</summary>
    public bool HasGame => _game.HasGame;

    /// <summary>The selected game's name.</summary>
    public string? GameDisplayName => _game.DisplayName;

    /// <summary>The selected game's icon, before its name.</summary>
    public GameIconViewModel? GameIcon => _game.GameId is { Length: > 0 } id
        ? _icons.Installed(id, _game.DisplayName ?? id)
        : null;

    /// <summary>The saved Mods folder, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasModsDirectory))]
    private string? _modsDirectory;

    /// <summary>Whether a Mods folder has been chosen for this game.</summary>
    public bool HasModsDirectory => ModsDirectory is { Length: > 0 };

    /// <summary>What the last probe of that folder said, for display under the path.</summary>
    [ObservableProperty]
    private string? _modsDirectoryNote;

    /// <summary>How this game's families are shown.</summary>
    [ObservableProperty]
    private SkinDisplayMode _skinDisplayMode = SkinDisplayMode.Grouped;

    // Registries

    /// <summary>The registries the user has configured, in order.</summary>
    public ObservableCollection<RegistrySourceViewModel> Registries { get; } = [];

    /// <summary>Whether the user has configured any, or is on the built-in default.</summary>
    public bool UsesDefaultRegistry => Registries.Count == 0;

    /// <summary>The built-in default, shown when the user has configured none.</summary>
    public static string DefaultRegistry => AppInfo.DefaultRegistryUrl;

    /// <summary>The registry being typed into the add box.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddOrBrowseLabel))]
    private string _newRegistry = string.Empty;

    /// <summary>The button beside the box: <em>Browse…</em> while empty, <em>Add</em> once there is text.</summary>
    public string AddOrBrowseLabel =>
        NewRegistry.Trim().Length == 0
            ? Text[nameof(Strings.Settings_Registries_Browse)]
            : Text[nameof(Strings.Settings_Registries_Add)];

    // Auto-sort

    /// <summary>How many characters a hash may match before it is ignored.</summary>
    [ObservableProperty]
    private decimal? _ambiguityThreshold;

    /// <summary>How much evidence is needed before a mod is filed at all.</summary>
    [ObservableProperty]
    private decimal? _minScore;

    /// <summary>How far the best match must beat the runner-up.</summary>
    [ObservableProperty]
    private decimal? _marginRatio;

    /// <summary>The most confident XXSM will claim to be when it guessed the outfit.</summary>
    [ObservableProperty]
    private decimal? _confidenceCeiling;

    /// <summary>Whether any of the four differs from its measured default.</summary>
    [ObservableProperty]
    private bool _sortIsOverridden;

    // GameBanana

    /// <summary>Whether XXSM may contact GameBanana at all; off until switched on, hiding the other switches.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameBananaCanCheckNow))]
    private bool _gameBananaEnabled;

    /// <summary>Whether a mod installed from an address is filled in from its page.</summary>
    [ObservableProperty]
    private bool _gameBananaFetchOnInstall = true;

    /// <summary>Whether <em>Add mod</em> offers <em>From GameBanana…</em>.</summary>
    [ObservableProperty]
    private bool _gameBananaAddFromUrl = true;

    /// <summary>Whether a paste on a character page starts a look-up.</summary>
    [ObservableProperty]
    private bool _gameBananaPasteStartsLookup = true;

    /// <summary>What a look-up on a mod that is already installed does.</summary>
    [ObservableProperty]
    private GameBananaPasteAction _gameBananaPasteIntoExisting = GameBananaPasteAction.Ask;

    /// <summary>Whether a mod's preview picture is fetched along with its words.</summary>
    [ObservableProperty]
    private bool _gameBananaDownloadPictures = true;

    /// <summary>How many days a finished download stays on the list.</summary>
    [ObservableProperty]
    private decimal? _gameBananaKeepDownloadsDays = 7;

    /// <summary>Whether the background update check runs.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(GameBananaCanCheckNow))]
    private bool _gameBananaCheckForUpdates;

    /// <summary>How many hours between update checks.</summary>
    [ObservableProperty]
    private decimal? _gameBananaCheckIntervalHours = 24;

    /// <summary>How many hours a fetched page stays usable from disk.</summary>
    [ObservableProperty]
    private decimal? _gameBananaCacheHours = 6;

    /// <summary>How many seconds XXSM waits between two requests.</summary>
    [ObservableProperty]
    private decimal? _gameBananaSecondsBetweenRequests = 1;

    /// <summary>The API address, so a future API version is a settings change.</summary>
    [ObservableProperty]
    private string _gameBananaApiBaseUrl = GameBananaSettings.DefaultApiBaseUrl;

    /// <summary>What the last <em>Check now</em> found, or null when it has not been pressed.</summary>
    [ObservableProperty]
    private string? _gameBananaCheckNote;

    /// <summary>Whether <em>Check now</em> can run: GameBanana is on and this game has a Mods folder.</summary>
    public bool GameBananaCanCheckNow => GameBananaEnabled && _game.ModsDirectory is { Length: > 0 } && !_updates.IsRunning;

    // Where things are

    /// <summary>Where the settings file is.</summary>
    public string SettingsPath { get; }

    /// <summary>The folder the settings file is in, which its row's <em>Open</em> shows.</summary>
    public string SettingsFolder => _paths.ConfigDirectory;

    /// <summary>Where the registries and pins are.</summary>
    public string PacksPath { get; }

    /// <summary>Where installed packs are.</summary>
    public string PacksDirectory { get; }

    /// <summary>Where the user's own corrections are. The irreplaceable ones.</summary>
    public string OverlaysDirectory { get; }

    /// <summary>Where the logs are.</summary>
    public string LogsDirectory { get; }

    /// <summary>Where downloads and thumbnails are cached.</summary>
    public string CacheDirectory { get; }

    // Reset

    /// <summary>Whether the reset card is asking to be sure, and showing what would go.</summary>
    [ObservableProperty]
    private bool _isConfirmingReset;

    /// <summary>How much would go to the Trash, in words: "15 items will go to the Trash."</summary>
    [ObservableProperty]
    private string? _resetSummary;

    /// <summary>The folders a reset empties, so it is plain where the files come from.</summary>
    [ObservableProperty]
    private IReadOnlyList<string> _resetDirectories = [];

    // Wording

    /// <summary>Whether this build reads <c>text.json</c>; the wording card shows only when it does.</summary>
    public bool CanEditText => _textOverrides.IsEnabled;

    /// <summary>The line of a reset's list that covers settings, naming the wording only when it can be changed.</summary>
    public string ResetSettingsLine => CanEditText
        ? Text[nameof(Strings.Settings_Reset_Goes_Settings)]
        : Text[nameof(Strings.Settings_Reset_Goes_SettingsOnly)];

    /// <summary>Where the editable wording file is, whether or not there is one.</summary>
    public string TextPath => Text.OverridesPath;

    /// <summary>Whether there is a file there yet.</summary>
    public bool HasTextFile => Text.OverridesExist;

    /// <summary>How many entries the file replaces, in words. Empty when it replaces none.</summary>
    public string TextSummary => Text.OverridesExist
        ? Text.Format(
            nameof(Strings.Settings_Text_Replaced), Text.ReplacedKeys.Count, Text.BuiltIn.Count)
        : Text[nameof(Strings.Settings_Text_None)];

    /// <summary>Names in the file that match nothing, or empty when they all match.</summary>
    public string TextUnknown => Text.UnknownKeys.Count is 0
        ? string.Empty
        : Text.Format(nameof(Strings.Settings_Text_Unknown), string.Join(", ", Text.UnknownKeys));

    /// <summary>Why the file could not be fully used, or null when it could.</summary>
    public string? TextProblem => Text.Problem;

    /// <summary>What happened the last time the Create button was pressed.</summary>
    [ObservableProperty]
    private string? _textNote;

    /// <summary>Shown briefly after a change is written.</summary>
    [ObservableProperty]
    private bool _showSaved;

    /// <inheritdoc />
    protected override void OnActivated()
    {
        _game.PropertyChanged += OnGameChanged;
        _updates.PropertyChanged += OnCheckChanged;
        OnPropertyChanged(nameof(GameBananaCanCheckNow));
        Track(ReloadAsync());
    }

    /// <summary>A check started anywhere greys Check now until it ends.</summary>
    private void OnCheckChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        OnPropertyChanged(nameof(GameBananaCanCheckNow));

    /// <inheritdoc />
    protected override void OnDeactivated()
    {
        _game.PropertyChanged -= OnGameChanged;
        _updates.PropertyChanged -= OnCheckChanged;

        IsConfirmingReset = false;
    }

    /// <summary>Reloads every value from disk.</summary>
    internal Task ReloadAsync() =>
        _runner.RunAsync(
            Text[nameof(Strings.Settings_Heading)],
            async ct =>
            {
                var settings = await _settings.ReadAsync(ct).ConfigureAwait(true);
                var packs = await _packPreferences.ReadAsync(ct).ConfigureAwait(true);
                var sort = settings.Sort.ToSortSettings();

                _isLoading = true;

                Theme = settings.Theme;
                ShowPackStudio = settings.ShowPackStudio;
                CheckForAppUpdates = !settings.UpdateCheckOff;
                AutoUpdatePacks = packs.AutoUpdate;

                var gameBanana = settings.GameBanana;
                GameBananaEnabled = gameBanana.Enabled;
                GameBananaFetchOnInstall = gameBanana.FetchOnInstallOrDefault;
                GameBananaAddFromUrl = gameBanana.AddFromUrlOrDefault;
                GameBananaPasteStartsLookup = gameBanana.PasteStartsLookupOrDefault;
                GameBananaPasteIntoExisting = gameBanana.PasteIntoExisting;
                GameBananaDownloadPictures = gameBanana.DownloadPicturesOrDefault;
                GameBananaCheckForUpdates = gameBanana.CheckForUpdates;
                GameBananaCheckIntervalHours = (decimal)gameBanana.CheckInterval.TotalHours;
                GameBananaKeepDownloadsDays = (decimal)gameBanana.KeepDownloads.TotalDays;
                GameBananaCacheHours = (decimal)gameBanana.CacheLifetime.TotalHours;
                GameBananaSecondsBetweenRequests = (decimal)gameBanana.RequestGap.TotalSeconds;
                GameBananaApiBaseUrl = gameBanana.ApiBase.AbsoluteUri;

                SortIsOverridden = !settings.Sort.IsDefault;
                AmbiguityThreshold = sort.AmbiguityThreshold;
                MinScore = sort.MinScore;
                MarginRatio = (decimal)sort.MarginRatio;
                ConfidenceCeiling = (decimal)sort.DefaultVariantConfidenceCeiling;

                if (_game.GameId is { Length: > 0 } gameId)
                {
                    var forGame = settings.ForGame(gameId);
                    ModsDirectory = forGame.ModsDirectory;
                    SkinDisplayMode = forGame.SkinDisplayMode;
                }
                else
                {
                    ModsDirectory = null;
                    SkinDisplayMode = SkinDisplayMode.Grouped;
                }

                CollectionItems.Replace(
                    Registries,
                    () => packs.Registries,
                    registry => new RegistrySourceViewModel(registry));

                _isLoading = false;

                OnPropertiesChanged(
                    nameof(HasGame), nameof(GameDisplayName), nameof(GameIcon), nameof(UsesDefaultRegistry),
                    nameof(GameBananaCanCheckNow));
            },
            ActivationToken);

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        if (disposing)
        {
            _saveLock.Dispose();
        }
    }

    /// <summary>Whether newer Game Packs install by themselves: one switch, kept in <c>packs.json</c>.</summary>
    [ObservableProperty]
    private bool _autoUpdatePacks;

    private void OnGameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(GameContext.GameId) or nameof(GameContext.DisplayName))
        {
            Track(ReloadAsync());
        }
    }
}
