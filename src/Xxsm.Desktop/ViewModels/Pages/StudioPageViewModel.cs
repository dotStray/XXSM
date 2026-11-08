namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>Pack Studio: the draft list, the new-game wizard, and an open draft's table and Problems panel.</summary>
/// <remarks>Every change is a <see cref="DraftEdits"/> call; the table is rebuilt from the draft after each.</remarks>
public sealed partial class StudioPageViewModel : PageViewModel, IStudioTableEdits
{
    private const int WizardSteps = 3;

    private readonly IStudioDraftStore _store;
    private readonly IPackInstaller _installer;
    private readonly IGamePackLoader _loader;
    private readonly IPackTrial _trial;
    private readonly IHashIgnoreCost _ignoreCosts;
    private readonly IPackExporter _exporter;
    private readonly IPackPublisher _publisher;
    private readonly IFolderLauncher _launcher;
    private readonly CharacterManagerViewModel _manager;
    private readonly IStoragePicker _picker;
    private readonly IClipboardImageReader _clipboard;
    private readonly INotificationService _notifications;
    private readonly ViewModelWorkRunner _runner;
    private readonly TimeProvider _time;
    private readonly IUiDispatcher _dispatcher;
    private readonly Func<CancellationToken, Task> _reloadGames;
    private readonly ILogger _logger;
    private readonly IAppSettingsStore _settings;
    private readonly IStudioThumbnailCache _thumbnails;
    private readonly IGameIconProvider _icons;
    private readonly Dictionary<string, StudioPictureViewModel> _pictures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _problemKindFilter = new(StringComparer.Ordinal);

    /// <summary>The character whose problems the panel is narrowed to, from its Problems cell.</summary>
    private string? _problemCharacterFilter;
    private readonly HashSet<string> _selected = new(StringComparer.OrdinalIgnoreCase);

    private bool _rebuilding;
    private bool _isReplacingAttributeChoices;

    /// <summary>Creates the page.</summary>
    public StudioPageViewModel(
        IStudioDraftStore store,
        IPackInstaller installer,
        IGamePackLoader loader,
        IPackTrial trial,
        IHashIgnoreCost ignoreCosts,
        IPackExporter exporter,
        IPackPublisher publisher,
        IFolderLauncher launcher,
        CharacterManagerViewModel manager,
        StudioImportServices imports,
        IStoragePicker picker,
        IClipboardImageReader clipboard,
        INotificationService notifications,
        ViewModelWorkRunner runner,
        TimeProvider time,
        IUiDispatcher dispatcher,
        ITextCatalogue text,
        IAppSettingsStore settings,
        IStudioThumbnailCache thumbnails,
        IGameIconProvider icons,
        PackInstallFollowUp followUp,
        ColumnWidthMemory columnWidths,
        Func<CancellationToken, Task> reloadGames,
        ILogger logger)
        : base(text)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(trial);
        ArgumentNullException.ThrowIfNull(exporter);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(imports);
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(thumbnails);
        ArgumentNullException.ThrowIfNull(icons);
        ArgumentNullException.ThrowIfNull(followUp);
        ArgumentNullException.ThrowIfNull(columnWidths);
        ColumnWidths = columnWidths;
        ArgumentNullException.ThrowIfNull(reloadGames);
        ArgumentNullException.ThrowIfNull(logger);

        _store = store;
        _installer = installer;
        _loader = loader;
        _trial = trial;
        _ignoreCosts = ignoreCosts;
        HashList = new HashListEditorViewModel(text);
        _exporter = exporter;
        _publisher = publisher;
        _launcher = launcher;
        _manager = manager;
        _picker = picker;
        _clipboard = clipboard;
        _notifications = notifications;
        _runner = runner;
        _reloadGames = reloadGames;
        _time = time;
        _dispatcher = dispatcher;
        _logger = logger;
        _settings = settings;
        _thumbnails = thumbnails;
        _icons = icons;
        FollowUp = followUp;

        Import = new StudioImportViewModel(
            imports,
            picker,
            text,
            time,
            () => Session,
            work => _runner.RunAsync(Heading, work, ActivationToken),
            RunBusyAsync);

        // A save the user pressed runs to the end even if the page leaves the screen.
        GameSettings = new StudioGameSettingsViewModel(
            store,
            picker,
            text,
            () => Session,
            work => _runner.RunAsync(Heading, work, CancellationToken.None));
    }

    /// <summary>The Game settings panel: the game's details and attributes.</summary>
    public StudioGameSettingsViewModel GameSettings { get; }

    /// <summary>The import panel: every importer's preview, applied to the open draft.</summary>
    public StudioImportViewModel Import { get; }

    /// <summary>The Character Manager, shown over the page while one character of the draft is edited.</summary>
    public CharacterManagerViewModel CharacterManager => _manager;

    /// <summary>Opens the import panel for an assets repository.</summary>
    [RelayCommand]
    public Task ImportAssetsAsync() => Import.OpenAsync(StudioImportKind.Assets);

    /// <summary>Opens the import panel for a Mods folder.</summary>
    [RelayCommand]
    public Task ImportModsFolderAsync() => Import.OpenAsync(StudioImportKind.ModsFolder);

    /// <summary>Opens the import panel for a folder of pictures.</summary>
    [RelayCommand]
    public Task ImportPicturesAsync() => Import.OpenAsync(StudioImportKind.Pictures);

    /// <summary>Opens the import panel for a spreadsheet.</summary>
    [RelayCommand]
    public Task ImportSpreadsheetAsync() => Import.OpenAsync(StudioImportKind.Spreadsheet);

    /// <summary>Opens the import panel for the user's own corrections, read at once.</summary>
    [RelayCommand]
    public Task ImportCorrectionsAsync() => Import.OpenAsync(StudioImportKind.Corrections);

    /// <inheritdoc />
    public override string Heading => Text[nameof(Strings.Studio_Heading)];

    // The list of drafts

    /// <summary>Every draft, including any that can no longer be read.</summary>
    public ObservableCollection<StudioDraftChoiceViewModel> Drafts { get; } = [];

    /// <summary>Installed packs that have no draft yet.</summary>
    public ObservableCollection<StudioPackChoiceViewModel> InstalledPacks { get; } = [];

    /// <summary>Whether there are drafts to list.</summary>
    public bool HasDrafts => Drafts.Count > 0;

    /// <summary>Whether there are installed packs to start from.</summary>
    public bool HasInstalledPacks => InstalledPacks.Count > 0;

    /// <summary>Whether the list's empty state should show.</summary>
    public bool IsListEmpty => !IsBusy && Drafts.Count == 0;

    // The open draft

    /// <summary>The open draft, or null while the list is showing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDraftOpen), nameof(IsListShowing), nameof(DraftTitle))]
    private StudioDraftSession? _session;

    /// <summary>Whether a draft is open.</summary>
    public bool IsDraftOpen => Session is not null;

    /// <summary>Whether the list of drafts is showing.</summary>
    public bool IsListShowing => Session is null;

    /// <summary>Whether the open draft has a change not yet on disk.</summary>
    public bool HasUnsavedChanges => Session is { HasUnsavedChanges: true };

    /// <summary>The open draft's game name.</summary>
    public string DraftTitle => Session?.Current.Game.DisplayName ?? string.Empty;

    /// <summary>The open draft's own icon, before its name in the heading; null with no draft open.</summary>
    public GameIconViewModel? DraftIcon => Session is { } session
        ? _icons.Draft(session.Current.GameId, DraftTitle, session.Current.Game.Icon)
        : null;

    /// <summary>The open draft's characters and objects.</summary>
    public ObservableCollection<StudioCharacterRowViewModel> Rows { get; } = [];

    /// <summary>The rows selected in the table.</summary>
    public IReadOnlyList<StudioCharacterRowViewModel> SelectedRows { get; private set; } = [];

    /// <summary>Whether any row is selected.</summary>
    public bool HasSelection => SelectedRows.Count > 0;

    /// <summary>Whether the table shows a tick box on every row and a click on a row picks it.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectionBarVisible))]
    private bool _isSelectMode;

    /// <summary>Whether the actions for several characters show: in <em>Select</em>, or with two rows picked.</summary>
    public bool IsSelectionBarVisible => IsSelectMode || SelectedRows.Count > 1;

    /// <summary>"3 characters selected".</summary>
    public string SelectionText => Text.Format(nameof(Strings.Studio_Selection), Text.Characters(SelectedRows.Count));

    /// <summary>Characters that are not outfits, which an outfit can be linked to.</summary>
    public IReadOnlyList<string> BaseChoices { get; private set; } = [];

    /// <summary>What <see cref="SetAttribute()"/> can set: the game's attributes, in the game's own order.</summary>
    public IReadOnlyList<StudioAttributeColumn> AttributeChoices { get; private set; } = [];

    /// <summary>Every character, which the Outfit of cell offers as you type.</summary>
    public IReadOnlyList<StudioOutfitChoice> OutfitChoices { get; private set; } = [];

    /// <summary>One table column per attribute; announced only when the columns themselves change.</summary>
    public IReadOnlyList<StudioAttributeColumn> AttributeColumns { get; private set; } = [];

    /// <summary>Whether the game has any attributes to set.</summary>
    public bool HasAttributeChoices => AttributeChoices.Count > 0;

    /// <summary>What the attribute chooser says with nothing chosen: where to add one, for a game with none.</summary>
    public string? AttributePlaceholder => HasAttributeChoices ? null : Text[nameof(Strings.Studio_Bulk_NoAttributes)];

    /// <summary>The name typed for a new character.</summary>
    [ObservableProperty]
    private string _newCharacterName = string.Empty;

    /// <summary>The attribute for <see cref="SetAttribute"/>.</summary>
    [ObservableProperty]
    private StudioAttributeColumn? _bulkAttribute;

    /// <summary>The value typed or picked for <see cref="SetAttribute"/>.</summary>
    [ObservableProperty]
    private string _bulkAttributeValue = string.Empty;

    /// <summary>The values <see cref="BulkAttribute"/> lists, for its drop-down; empty when it is typed.</summary>
    public IReadOnlyList<string> BulkValueChoices => BulkAttribute?.Suggestions ?? [];

    /// <summary>Whether the value is picked from <see cref="BulkValueChoices"/> rather than only typed.</summary>
    public bool HasBulkValueChoices => BulkValueChoices.Count > 0;

    /// <summary>The character <see cref="LinkSelected"/> makes the selection outfits of.</summary>
    [ObservableProperty]
    private string? _bulkBase;

    /// <summary>What goes before each name for <see cref="AddAlias"/>.</summary>
    [ObservableProperty]
    private string _aliasPrefix = string.Empty;

    /// <summary>What goes after each name for <see cref="AddAlias"/>.</summary>
    [ObservableProperty]
    private string _aliasSuffix = string.Empty;

    // The Problems panel

    /// <summary>Every problem with the open draft, errors first.</summary>
    public ObservableCollection<StudioProblemViewModel> Problems { get; } = [];

    /// <summary>The problems the panel lists: all of them, or the kinds picked in <see cref="ProblemKinds"/>.</summary>
    public ObservableCollection<StudioProblemViewModel> VisibleProblems { get; } = [];

    /// <summary>One filter chip per kind of problem the draft has; none picked shows everything.</summary>
    public ObservableCollection<StudioProblemKindViewModel> ProblemKinds { get; } = [];

    /// <summary>Whether the filter is worth showing: with one kind of problem there is nothing to narrow.</summary>
    public bool HasProblemKinds => ProblemKinds.Count > 1;

    /// <summary>Whether some problems are hidden by the filter.</summary>
    public bool IsProblemFilterOn => VisibleProblems.Count < Problems.Count;

    /// <summary>"Showing 5 of 145", and which character when the table's Problems cell narrowed it.</summary>
    public string ProblemFilterText =>
        _problemCharacterFilter is { } character
            ? Text.Format(
                nameof(Strings.Studio_Problems_ShowingAbout),
                VisibleProblems.Count,
                Problems.Count,
                RowFor(character)?.DisplayName ?? character)
            : Text.Format(nameof(Strings.Studio_Problems_Showing), VisibleProblems.Count, Problems.Count);

    /// <summary>Whether the Problems panel is folded to a strip, giving the table the room; remembered.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProblemsOver))]
    [NotifyPropertyChangedFor(nameof(IsProblemsArrowInRow))]
    private bool _isProblemsCollapsed;

    /// <summary>A page at least this wide has the Problems panel beside the table; narrower lays it over.</summary>
    public const double ProblemsBesideWidth = 880;

    private bool _problemsFoldedWhenRoomy;

    /// <summary>Whether the page is narrower than <see cref="ProblemsBesideWidth"/>.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProblemsOver))]
    [NotifyPropertyChangedFor(nameof(IsProblemsArrowInRow))]
    private bool _isPageNarrow;

    /// <summary>The Problems panel is open over the table rather than beside it.</summary>
    public bool IsProblemsOver => IsPageNarrow && !IsProblemsCollapsed;

    /// <summary>Whether the folded panel's arrow keeps its place in the button row, so the row never jumps.</summary>
    public bool IsProblemsArrowInRow => IsPageNarrow || IsProblemsCollapsed;

    /// <summary>The count on the folded panel's arrow: the errors when there are any, else the warnings.</summary>
    public string ProblemBadgeText => ErrorCount > 0
        ? ErrorCount.ToString(System.Globalization.CultureInfo.CurrentCulture)
        : WarningCount > 0 ? WarningCount.ToString(System.Globalization.CultureInfo.CurrentCulture) : string.Empty;

    /// <summary>Whether the folded panel's arrow carries a count.</summary>
    public bool HasProblemBadge => ErrorCount + WarningCount > 0;

    /// <summary>Whether that count is of errors, and so drawn red rather than amber.</summary>
    public bool IsProblemBadgeError => ErrorCount > 0;

    /// <summary>How many problems block export.</summary>
    public int ErrorCount { get; private set; }

    /// <summary>How many problems do not.</summary>
    public int WarningCount { get; private set; }

    /// <summary>Whether the draft may be exported. Warnings never stop it.</summary>
    public bool CanExport => ErrorCount == 0;

    /// <summary>Whether there is anything in the panel.</summary>
    public bool HasProblems => Problems.Count > 0;

    /// <summary>"2 errors, 14 warnings", or that there are none.</summary>
    public string ProblemsSummary => HasProblems
        ? Text.Format(nameof(Strings.Studio_Problems_Summary), Text.Errors(ErrorCount), Text.Warnings(WarningCount))
        : Text[nameof(Strings.Studio_Problems_None)];

    // The new-game wizard

    /// <summary>Whether the wizard is showing.</summary>
    [ObservableProperty]
    private bool _isNewGameOpen;

    /// <summary>Which of the wizard's steps is showing, from 1.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWizardStep1), nameof(IsWizardStep2), nameof(IsWizardStep3))]
    [NotifyPropertyChangedFor(nameof(WizardStepText), nameof(CanWizardNext), nameof(CanWizardBack))]
    private int _wizardStep = 1;

    /// <summary>The game's name. The only thing required.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCreateGame), nameof(CanWizardNext))]
    private string _newGameName = string.Empty;

    /// <summary>A short form of the name.</summary>
    [ObservableProperty]
    private string _newGameShortName = string.Empty;

    /// <summary>The folder name XXMI uses for the game.</summary>
    [ObservableProperty]
    private string _newGameImporter = string.Empty;

    /// <summary>A picture for the game's icon, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewGameIcon))]
    private string? _newGameIcon;

    /// <summary>The game's Mods folder, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNewGameModsFolder))]
    private string? _newGameModsFolder;

    // Deleting a draft

    /// <summary>The draft waiting on its "Delete it?" question, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDeleteDraftOpen), nameof(DeleteDraftQuestion))]
    private StudioDraftChoiceViewModel? _draftToDelete;

    /// <summary>Whether the question is showing.</summary>
    public bool IsDeleteDraftOpen => DraftToDelete is not null;

    /// <summary>"Delete the draft for 'My Game'? …".</summary>
    public string DeleteDraftQuestion => DraftToDelete is { } draft
        ? Text.Format(nameof(Strings.Studio_Delete_Question), draft.DisplayName)
        : string.Empty;

    /// <summary>Whether <em>Add character</em> adds just the name (on) or opens the Character Manager (off).</summary>
    [ObservableProperty]
    private bool _isFastAdd = true;

    private bool _loadingFastAdd;

    // Try it

    /// <summary>Whether the Try it panel is showing.</summary>
    [ObservableProperty]
    private bool _isTryOpen;

    /// <summary>The folder of mods to try the draft against.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTryFolder))]
    private string? _tryModsFolder;

    /// <summary>Whether to list every mod, not only the ones that would move.</summary>
    [ObservableProperty]
    private bool _tryShowEveryMod;

    private SortRunPlan? _tryPlan;

    /// <summary>The mods Try it found, and where each would go.</summary>
    public ObservableCollection<StudioTryRowViewModel> TryRows { get; } = [];

    // Export

    /// <summary>Whether the Export panel is showing.</summary>
    [ObservableProperty]
    private bool _isExportOpen;

    /// <summary>The folder to write the pack zip to.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportFolder), nameof(CanRunExport))]
    private string? _exportFolder;

    /// <summary>The version to export as, short or full; stored in full. Proposed when the panel opens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsExportVersionValid), nameof(CanRunExport))]
    private string _exportVersion = string.Empty;

    /// <summary>Whether to replace a pack zip of the same name.</summary>
    [ObservableProperty]
    private bool _exportOverwrite;

    /// <summary>A registry folder to add the pack to, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportRegistryFolder))]
    private string? _exportRegistryFolder;

    /// <summary>What changed in this version, for the registry.</summary>
    [ObservableProperty]
    private string _exportChangelog = string.Empty;

    /// <summary>A folder to write a contribution folder in, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasExportContributionFolder))]
    private string? _exportContributionFolder;

    /// <summary>The panels after <em>Install in XXSM</em>: What's new, Skipped updates, then the clean-up offer.</summary>
    public PackInstallFollowUp FollowUp { get; }

    /// <summary>The table's name among the remembered column widths.</summary>
    public const string ColumnWidthsTable = "studio";

    /// <summary>The table's remembered column widths, which the view applies and reports to.</summary>
    public ColumnWidthMemory ColumnWidths { get; }

    /// <summary>Forgets the column widths the user dragged, so each is fitted to what it holds again.</summary>
    [RelayCommand]
    public Task ResetColumnWidthsAsync() => ColumnWidths.Forget(ColumnWidthsTable);

    // Lifecycle

    /// <inheritdoc />
    protected override void OnActivated()
    {
        if (Session is null)
        {
            Track(RefreshAsync());
        }

        Track(_runner.RunAsync(
            Heading,
            async ct =>
            {
                var settings = await _settings.ReadAsync(ct).ConfigureAwait(true);
                _problemsFoldedWhenRoomy = settings.StudioProblemsCollapsed;
                IsProblemsCollapsed = IsPageNarrow || _problemsFoldedWhenRoomy;

                _loadingFastAdd = true;
                try
                {
                    IsFastAdd = !settings.StudioAddOpensEditor;
                }
                finally
                {
                    _loadingFastAdd = false;
                }
            },
            ActivationToken));
    }

    /// <inheritdoc />
    /// <remarks>Writes a pending change at once rather than a second later.</remarks>
    protected override void OnDeactivated()
    {
        if (_manager.IsEditingElsewhere)
        {
            _manager.Close();
        }

        if (Session is { } session)
        {
            Track(session.FlushAsync(CancellationToken.None));
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            CloseSession();
        }

        base.Dispose(disposing);
    }

    // Internals

    private static string? Blank(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
