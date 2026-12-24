namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>The character detail view: the mod grid, multi-select, <c>SPACE</c> to toggle, pane and menus.</summary>
/// <remarks>A singleton page, shown by the shell outside the rail; <c>Show</c> rebuilds everything it shows.</remarks>
public sealed partial class CharacterDetailPageViewModel : PageViewModel, IRefreshablePage, ISearchablePage
{
    private readonly GameContext _game;
    private readonly IModFileOperations _modFiles;
    private readonly IModConfigStore _modConfigs;
    private readonly IModFiling _filing;
    private readonly IStoragePicker _picker;
    private readonly IFolderLauncher _folderLauncher;
    private readonly IUrlLauncher _urlLauncher;
    private readonly IPortraitCache _portraits;
    private readonly IModPreviewCache _previews;
    private readonly IModPreviewSource _previewSource;
    private readonly IModPreviewEditor _pictures;
    private readonly IClipboardImageReader _clipboard;
    private readonly IPictureDownloader _downloader;
    private readonly IAppSettingsStore _settings;
    private readonly IModUpdateChecker _updates;
    private readonly INotificationService _notifications;
    private readonly Xxsm.Core.Profiles.IProfileService _profiles;
    private readonly ViewModelWorkRunner _runner;
    private readonly ModInstallViewModel _install;
    private readonly SortReviewViewModel _sortReview;
    private readonly CharacterManagerViewModel _manager;
    private readonly GameBananaFillViewModel _fill;
    private readonly ModUpdateViewModel _update;
    private readonly Func<CancellationToken, Task> _rescan;
    private readonly Action _goBack;
    private readonly Xxsm.Core.Ini.ISavedSettingsService _savedSettings;
    private readonly Xxsm.Core.Ini.IIniOriginalsService _iniOriginals;

    private CharacterTileViewModel? _character;
    private IBitmapLease? _portraitHandle;
    private IBitmapLease? _previewLease;
    private CancellationTokenSource? _previewLoad;
    private string? _previewFor;
    private IReadOnlyList<ModRowViewModel> _selectedRows = [];
    private IReadOnlyList<ModRowViewModel> _movingRows = [];
    private Func<CancellationToken, Task>? _pendingConfirmation;
    private List<IBitmapLease> _skinPortraits = [];
    private string? _reselectPath;

    /// <summary>The mod whose values the edit boxes hold, by its selection key, which switching it on or off does not
    /// change; a rescan that selects it again keeps what was typed. The exact folder and metadata id distinguish
    /// namesakes and replacements.</summary>
    private (string Key, string Path, string? Id)? _editing;
    private bool _clearingRows;
    private bool _restoringSelection;
    private int _totalModCount;

    /// <summary>Creates the page.</summary>
    public CharacterDetailPageViewModel(
        GameContext game,
        IModFileOperations modFiles,
        IModConfigStore modConfigs,
        IModFiling filing,
        IStoragePicker picker,
        IFolderLauncher folderLauncher,
        IUrlLauncher urlLauncher,
        IPortraitCache portraits,
        IModPreviewCache previews,
        IModPreviewSource previewSource,
        IModPreviewEditor pictures,
        IClipboardImageReader clipboard,
        IPictureDownloader downloader,
        IAppSettingsStore settings,
        IModUpdateChecker updates,
        INotificationService notifications,
        ViewModelWorkRunner runner,
        ModInstallViewModel install,
        SortReviewViewModel sortReview,
        CharacterManagerViewModel manager,
        GameBananaFillViewModel fill,
        ModUpdateViewModel update,
        ITextCatalogue text,
        ColumnWidthMemory columnWidths,
        Func<CancellationToken, Task> rescan,
        Action goBack,
        Xxsm.Core.Ini.IKeySwapService keySwaps,
        Xxsm.Core.Profiles.IProfileService profiles,
        Xxsm.Core.Ini.ISavedSettingsService savedSettings,
        Xxsm.Core.Ini.IIniOriginalsService iniOriginals)
        : base(text)
    {
        ArgumentNullException.ThrowIfNull(columnWidths);
        ArgumentNullException.ThrowIfNull(keySwaps);
        ArgumentNullException.ThrowIfNull(profiles);
        ArgumentNullException.ThrowIfNull(savedSettings);
        ArgumentNullException.ThrowIfNull(iniOriginals);
        _savedSettings = savedSettings;
        _iniOriginals = iniOriginals;
        _profiles = profiles;
        ColumnWidths = columnWidths;

        KeySwaps = new KeySwapEditorViewModel(keySwaps, text);
        KeySwaps.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(KeySwapEditorViewModel.IsDirty))
            {
                OnPropertyChanged(nameof(IsEditDirty));
                SaveEditsCommand.NotifyCanExecuteChanged();
            }
        };

        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(modFiles);
        ArgumentNullException.ThrowIfNull(modConfigs);
        ArgumentNullException.ThrowIfNull(filing);
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(folderLauncher);
        ArgumentNullException.ThrowIfNull(urlLauncher);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(updates);
        ArgumentNullException.ThrowIfNull(fill);
        ArgumentNullException.ThrowIfNull(update);
        ArgumentNullException.ThrowIfNull(portraits);
        ArgumentNullException.ThrowIfNull(previews);
        ArgumentNullException.ThrowIfNull(previewSource);
        ArgumentNullException.ThrowIfNull(pictures);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(runner);
        ArgumentNullException.ThrowIfNull(install);
        ArgumentNullException.ThrowIfNull(sortReview);
        ArgumentNullException.ThrowIfNull(manager);
        ArgumentNullException.ThrowIfNull(rescan);
        ArgumentNullException.ThrowIfNull(goBack);

        _game = game;
        _modFiles = modFiles;
        _modConfigs = modConfigs;
        _filing = filing;
        _picker = picker;
        _folderLauncher = folderLauncher;
        _urlLauncher = urlLauncher;
        _portraits = portraits;
        _previews = previews;
        _previewSource = previewSource;
        _pictures = pictures;
        _clipboard = clipboard;
        _settings = settings;
        _updates = updates;
        _fill = fill;
        _update = update;
        _downloader = downloader;
        _notifications = notifications;
        _runner = runner;
        _install = install;
        _sortReview = sortReview;
        _manager = manager;
        _rescan = rescan;
        _goBack = goBack;
    }

    /// <inheritdoc />
    public override string Heading =>
        _character?.DisplayName ?? Text[nameof(Strings.CharacterDetail_Heading_Fallback)];

    /// <summary>The stand-in shown until the portrait decodes, and for a character with none.</summary>
    public string Initial => _character?.Initial ?? "?";

    /// <summary>The decoded portrait of the character the page opened on, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortrait))]
    [NotifyPropertyChangedFor(nameof(HeaderPortrait))]
    [NotifyPropertyChangedFor(nameof(HasHeaderPortrait))]
    private Bitmap? _portrait;

    /// <summary>Whether <see cref="Portrait"/> has a bitmap to show.</summary>
    public bool HasPortrait => Portrait is not null;

    /// <summary>The picture at the top: the selected skin tab's, else the opened character's.</summary>
    public Bitmap? HeaderPortrait => SelectedSkinFilter is { IsAll: false, Portrait: { } skin } ? skin : Portrait;

    /// <summary>Whether <see cref="HeaderPortrait"/> has a bitmap to show.</summary>
    public bool HasHeaderPortrait => HeaderPortrait is not null;

    /// <summary>The mods, after the skin filter, search, status filter and sort.</summary>
    public ObservableCollection<ModRowViewModel> Rows { get; } = [];

    /// <summary>Whether there is a character to show at all.</summary>
    public bool HasCharacter => _character is not null;

    /// <summary>Whether this page shows a place mods sit, Unsorted or Others, rather than a character's.</summary>
    public bool IsPlace => _character?.IsPlace == true;

    /// <summary>Whether the character has no mods filed under it yet.</summary>
    public bool HasNoMods => HasCharacter && _totalModCount == 0;

    /// <summary>Whether a search or filter matched nothing, though mods exist.</summary>
    public bool HasNoMatches => HasCharacter && _totalModCount > 0 && Rows.Count == 0;

    /// <summary>Whether there are rows to show.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>The skin tabs, or empty when the character has no skins.</summary>
    public ObservableCollection<SkinFilterViewModel> SkinFilters { get; } = [];

    /// <summary>The Character Manager, drawn over this view when it is opened from here.</summary>
    public CharacterManagerViewModel CharacterManager => _manager;

    /// <summary>The right-click menu's entries: edit the character, and each of its skins by name.</summary>
    public ObservableCollection<CharacterEditTargetViewModel> EditTargets { get; } = [];

    /// <summary>Whether there is more than one skin tab, including "All".</summary>
    public bool HasSkinFilters => SkinFilters.Count > 1;

    /// <summary>Whether the grid shows every skin of the family at once; each row then names its skin.</summary>
    public bool IsShowingAllSkins => HasSkinFilters && SelectedSkinFilter?.InternalName is null;

    /// <summary>The selected skin tab, or the "All" entry.</summary>
    [ObservableProperty]
    private SkinFilterViewModel? _selectedSkinFilter;

    /// <summary>What the user has typed into the mod search box.</summary>
    [ObservableProperty]
    private string _searchText = string.Empty;

    /// <summary>Which mods are shown, beyond the skin filter.</summary>
    [ObservableProperty]
    private ModStatusFilter _statusFilter;

    /// <summary>What the rows are ordered by.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortModeText))]
    private ModSortMode _sortMode;

    /// <summary>Whether the sort runs the other way.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SortDirectionText))]
    private bool _sortDescending;

    /// <summary>The current sort's name, shown on the toolbar's sort button.</summary>
    public string SortModeText => Text[SortMode switch
    {
        ModSortMode.Status => nameof(Strings.CharacterDetail_Sort_Status),
        ModSortMode.Author => nameof(Strings.CharacterDetail_Sort_Author),
        ModSortMode.DateAdded => nameof(Strings.CharacterDetail_Sort_DateAdded),
        ModSortMode.DateModified => nameof(Strings.CharacterDetail_Sort_DateModified),
        _ => nameof(Strings.CharacterDetail_Sort_Name),
    }];

    /// <summary>Which way the sort runs, for the direction button's label and tooltip.</summary>
    public string SortDirectionText => Text[SortDescending
        ? nameof(Strings.CharacterDetail_Sort_Descending)
        : nameof(Strings.CharacterDetail_Sort_Ascending)];

    /// <summary>Whether the search box is open; a search in force keeps it open.</summary>
    [ObservableProperty]
    private bool _isSearchOpen;

    /// <summary>Whether the status filter is narrowing the rows, so its icon can say so.</summary>
    public bool IsStatusFiltered => StatusFilter != ModStatusFilter.All;

    /// <summary>The current filter's name, for the filter button's tooltip.</summary>
    public string StatusFilterText => Text[StatusFilter switch
    {
        ModStatusFilter.Enabled => nameof(Strings.CharacterDetail_Filter_Enabled),
        ModStatusFilter.Disabled => nameof(Strings.CharacterDetail_Filter_Disabled),
        _ => nameof(Strings.CharacterDetail_Filter_All),
    }];

    /// <summary>The mod list's remembered column widths, which the view applies and reports to.</summary>
    public ColumnWidthMemory ColumnWidths { get; }

    /// <summary>How many rows are currently selected.</summary>
    public int SelectedCount => _selectedRows.Count;

    /// <summary>"3 selected", for the header. Only meaningful while <see cref="HasSelection"/>.</summary>
    public string SelectionCountText => SelectedCount == 1
        ? Text[nameof(Strings.CharacterDetail_Selection_Count_One)]
        : Text.Format(nameof(Strings.CharacterDetail_Selection_Count_Many), SelectedCount);

    /// <summary>Whether anything is selected. Gates the toolbar's bulk actions.</summary>
    public bool HasSelection => _selectedRows.Count > 0;

    /// <summary>The single selected row's detail, or null when zero or several are selected.</summary>
    public ModRowViewModel? SelectedRow => _selectedRows.Count == 1 ? _selectedRows[0] : null;

    /// <summary>Whether exactly one row is selected, so the detail pane has something to show.</summary>
    public bool HasSelectedRow => SelectedRow is not null;

    /// <summary>Raised when a rescan rebuilt the rows and several should be selected again; the view does it.</summary>
    public event EventHandler<IReadOnlyList<ModRowViewModel>>? SelectionRestoreRequested;

    /// <summary>Whether the grid shows a tick box on every row.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectionBarVisible))]
    private bool _isSelectMode;

    /// <summary>The actions that apply to several mods at once, on the bar above the grid.</summary>
    public bool IsSelectionBarVisible => IsSelectMode || SelectedCount > 1;

    /// <summary>The selected mod's own preview image, or null while it loads or when it has none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreviewImage))]
    private Bitmap? _previewImage;

    /// <summary>Whether <see cref="PreviewImage"/> has a bitmap to show.</summary>
    public bool HasPreviewImage => PreviewImage is not null;

    /// <summary>The grid's current row, two-way, so a rescan can put the selection back.</summary>
    [ObservableProperty]
    private ModRowViewModel? _currentRow;

    /// <summary>The name the user is editing in the detail pane's "Mod name" box.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    private string _editName = string.Empty;

    /// <summary>The folder name the user is editing.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    private string _editFolderName = string.Empty;

    /// <summary>The mod's page address, as the user is editing it.</summary>
    [NotifyPropertyChangedFor(nameof(GameBananaLinkText))]
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyCanExecuteChangedFor(nameof(OpenModUrlCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    [NotifyPropertyChangedFor(nameof(CanFetchMod))]
    private string _editModUrl = string.Empty;

    /// <summary>Who made the mod, as the user is editing it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    private string _editAuthor = string.Empty;

    /// <summary>The mod's version, as the user is editing it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    private string _editVersion = string.Empty;

    /// <summary>What the mod is, as the user is editing it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    private string _editDescription = string.Empty;

    /// <summary>The user's own notes on the mod, as they are editing them.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveEditsCommand))]
    [NotifyPropertyChangedFor(nameof(IsEditDirty))]
    private string _editNotes = string.Empty;

    /// <summary>The note under the edit boxes: a clash and a free name, or why a name fails; else null.</summary>
    [ObservableProperty]
    private string? _editNotice;

    /// <summary>Why the folder column shows <c>DISABLED_</c> and the rename box does not, or null.</summary>
    public string? FolderNameNotice =>
        SelectedRow is { IsFolderPrefixed: true } row
            ? Text.Format(nameof(Strings.CharacterDetail_Edit_FolderName_Disabled), row.FolderName)
            : null;

    /// <summary>The selected mod's key bindings, edited in the pane and saved with it.</summary>
    public KeySwapEditorViewModel KeySwaps { get; }

    /// <summary>Whether any of the edit boxes differs from what is on disk.</summary>
    public bool IsEditDirty =>
        SelectedRow is { } row &&
        (KeySwaps.IsDirty ||
         HasPendingIni ||
         !string.Equals(EditName.Trim(), row.DisplayName, StringComparison.Ordinal) ||
         !string.Equals(EditFolderName.Trim(), row.BareFolderName, StringComparison.Ordinal) ||
         !string.Equals(EditModUrl.Trim(), row.ModUrl ?? string.Empty, StringComparison.Ordinal) ||
         !string.Equals(Detail(EditAuthor), row.Author, StringComparison.Ordinal) ||
         !string.Equals(Detail(EditVersion), row.Version, StringComparison.Ordinal) ||
         !string.Equals(Detail(EditDescription), row.Description, StringComparison.Ordinal) ||
         !string.Equals(Detail(EditNotes), row.Notes, StringComparison.Ordinal));

    /// <summary>A destructive action awaiting confirmation in place, or null.</summary>
    [ObservableProperty]
    private string? _pendingConfirmationMessage;

    /// <summary>The "Move to…" picker: the one character picker, shared with the import.</summary>
    public CharacterPickerViewModel MovePicker { get; } = new();

    /// <summary>Orders the rows by something else.</summary>
    [RelayCommand]
    private void SetSort(ModSortMode mode) => SortMode = mode;

    /// <summary>Shows all mods, or only the enabled or disabled ones.</summary>
    [RelayCommand]
    private void SetStatusFilter(ModStatusFilter filter) => StatusFilter = filter;

    /// <summary>Runs the current sort the other way.</summary>
    [RelayCommand]
    private void ToggleSortDirection() => SortDescending = !SortDescending;

    /// <summary>Opens the search box, leaving what was typed in it.</summary>
    public void OpenSearch() => IsSearchOpen = true;

    /// <summary>Opens the search box, or closes it and clears what was typed, so nothing is hidden unseen.</summary>
    [RelayCommand]
    private void ToggleSearch()
    {
        if (IsSearchOpen)
        {
            SearchText = string.Empty;
            IsSearchOpen = false;
            return;
        }

        IsSearchOpen = true;
    }

    /// <summary>Rescans the Mods folder, so the grid catches up with whatever happened outside XXSM.</summary>
    [RelayCommand]
    private async Task RefreshAsync() =>
        await _runner.RunAsync(Heading, _rescan, ActivationToken).ConfigureAwait(true);

    /// <summary>Turns the tick boxes on, or off again when they are already showing.</summary>
    [RelayCommand]
    private void ToggleSelectMode() => IsSelectMode = !IsSelectMode;

    /// <summary>Leaves <em>Select</em> mode. The bar's <em>Done</em>.</summary>
    [RelayCommand]
    private void EndSelectMode() => IsSelectMode = false;

    /// <summary>The install confirm step, shown over the mod grid.</summary>
    public ModInstallViewModel Install => _install;

    /// <summary>The sort preview, narrowed to this character.</summary>
    public SortReviewViewModel SortReview => _sortReview;

    /// <summary>Whether something is being dragged across the mod grid.</summary>
    [ObservableProperty]
    private bool _isDragOver;

    /// <summary>Whether anything is covering the page, so the scrim behind it should be drawn.</summary>
    public bool IsAnyPanelOpen =>
        _install.IsOpen
        || _sortReview.IsOpen
        || MovePicker.IsOpen
        || PendingConfirmationMessage is not null
        || _manager.IsOpen
        || _fill.IsOpen
        || _update.IsOpen;

    // GameBanana

    /// <summary>The panel that shows a page's fields beside the mod's own.</summary>
    public GameBananaFillViewModel GameBananaFill => _fill;

    /// <summary>"Update this mod?"</summary>
    public ModUpdateViewModel ModUpdate => _update;

    /// <summary>Whether <em>Add mod</em> should offer <em>From GameBanana…</em>.</summary>
    [ObservableProperty]
    private bool _canAddFromGameBanana;

    /// <summary>Whether a paste on this page should start a look-up.</summary>
    private bool _pasteStartsLookup;

    /// <summary>Whether looking a mod up from its address box is offered at all.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFetchMod))]
    private bool _canFetchModDetails;

    /// <summary>Whether the update mark is shown; off with GameBanana, but not when it is unreachable.</summary>
    [ObservableProperty]
    private bool _showsUpdates;

    /// <summary>Whether the selected mod is linked to GameBanana, in words, and what saving does; or null.</summary>
    public string? GameBananaLinkText
    {
        get
        {
            if (SelectedRow is not { } row)
            {
                return null;
            }

            var typed = EditModUrl.Trim();

            if (!string.Equals(typed, row.ModUrl ?? string.Empty, StringComparison.Ordinal))
            {
                var typedId = GameBananaUrl.FindModId(typed);

                if (typedId is not null && typedId != row.GameBananaModId)
                {
                    return Text[nameof(Strings.CharacterDetail_Link_WillLink)];
                }

                if (typedId is null && row.IsLinkedToGameBanana)
                {
                    return Text[nameof(Strings.CharacterDetail_Link_WillUnlink)];
                }
            }

            return !row.IsLinkedToGameBanana
                ? Text[nameof(Strings.CharacterDetail_Link_None)]
                : row.LastCheckedText is { } checkedOn
                    ? Text.Format(nameof(Strings.CharacterDetail_Link_Checked), checkedOn)
                    : Text[nameof(Strings.CharacterDetail_Link_Linked)];
        }
    }

    /// <summary>Whether a row's menu offers <em>Pretend this mod has an update</em>: developer tools only.</summary>
    [ObservableProperty]
    private bool _canPretendUpdate;

    /// <inheritdoc />
    protected override void OnActivated()
    {
        _game.PropertyChanged += OnGameChanged;

        Track(LoadProfilesAsync(ActivationToken));

        // Shared singletons: heard while on screen and let go of again, or they keep the page alive.
        _install.PropertyChanged += OnPanelChanged;
        _sortReview.PropertyChanged += OnPanelChanged;
        _manager.PropertyChanged += OnPanelChanged;
        _fill.PropertyChanged += OnPanelChanged;
        _update.PropertyChanged += OnPanelChanged;
        MovePicker.PropertyChanged += OnPanelChanged;

        Track(ReadGameBananaSettingsAsync());
    }

    private void OnPanelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ModInstallViewModel.IsOpen) or nameof(SortReviewViewModel.IsOpen)
            or nameof(GameBananaFillViewModel.IsOpen))
        {
            OnPropertyChanged(nameof(IsAnyPanelOpen));
        }
    }

    /// <inheritdoc />
    protected override void OnDeactivated()
    {
        _game.PropertyChanged -= OnGameChanged;
        _install.PropertyChanged -= OnPanelChanged;
        _sortReview.PropertyChanged -= OnPanelChanged;
        _manager.PropertyChanged -= OnPanelChanged;
        _fill.PropertyChanged -= OnPanelChanged;
        _update.PropertyChanged -= OnPanelChanged;
        MovePicker.PropertyChanged -= OnPanelChanged;
        _fill.Close();
        if (_update.AttachedDownloadId is not null)
        {
            _update.Hide();
        }
        else
        {
            _update.Close();
        }
        _manager.Close();
        ReleaseSkinPortraits();
        _portraitHandle?.Dispose();
        _portraitHandle = null;
        Portrait = null;

        _previewLoad?.Cancel();
        _previewLoad?.Dispose();
        _previewLoad = null;
        PreviewImage = null;
        _previewLease?.Dispose();
        _previewLease = null;
        _previewFor = null;
    }

    partial void OnSearchTextChanged(string value) => RebuildRows();

    partial void OnStatusFilterChanged(ModStatusFilter value)
    {
        OnPropertiesChanged(nameof(IsStatusFiltered), nameof(StatusFilterText));
        RebuildRows();
    }

    partial void OnSortDescendingChanged(bool value) => RebuildRows();

    partial void OnSortModeChanged(ModSortMode value) => RebuildRows();

    partial void OnSelectedSkinFilterChanged(SkinFilterViewModel? value)
    {
        OnPropertyChanged(nameof(IsShowingAllSkins));
        RaiseHeaderPortraitChanged();
        RebuildRows();
    }

    /// <summary>Keeps the selection in step when the view model moved the grid's current row, after a rescan.</summary>
    /// <remarks>Gated on purpose: when the grid drives, answering again would collapse a multi-row selection.</remarks>
    partial void OnCurrentRowChanged(ModRowViewModel? value)
    {
        if (_restoringSelection)
        {
            UpdateSelection(value is null ? [] : [value]);
        }
    }

    partial void OnPreviewImageChanged(Bitmap? value) => ClearModImageCommand.NotifyCanExecuteChanged();

    partial void OnPendingConfirmationMessageChanged(string? value) =>
        OnPropertyChanged(nameof(IsAnyPanelOpen));

    private void OnGameChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GameContext.Inventory))
        {
            RebuildRows();
            Track(LoadProfilesAsync(ActivationToken));
        }
        else if (e.PropertyName == nameof(GameContext.Data))
        {
            RefreshCharacter();
        }
    }
}
