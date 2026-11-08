namespace Xxsm.Desktop.ViewModels;

/// <summary>The import panel: every importer's preview, ticked rows applied to the draft as one change.</summary>
public sealed partial class StudioImportViewModel : ObservableState
{
    private static readonly string[] ArchiveExtensions = [".zip", ".rar", ".7z", ".tar", ".gz"];
    private static readonly string[] SheetExtensions = [".csv", ".tsv", ".txt"];

    private readonly StudioImportServices _importers;
    private readonly IStoragePicker _picker;
    private readonly ITextCatalogue _text;
    private readonly TimeProvider _time;
    private readonly Func<StudioDraftSession?> _session;
    private readonly Func<Func<CancellationToken, Task>, Task<bool>> _run;
    private readonly Func<string, Func<CancellationToken, Task>, Task<bool>> _runBusy;

    private CharacterImportPlan? _characterPlan;
    private PortraitImportPlan? _portraitPlan;
    private SpreadsheetImportPlan? _sheetPlan;
    private OverlayPromotionPlan? _promotionPlan;
    private bool _buildingColumns;

    /// <summary>Creates the panel.</summary>
    /// <param name="importers">The importers.</param>
    /// <param name="picker">Chooses the source.</param>
    /// <param name="text">The interface's wording.</param>
    /// <param name="time">Stamps the draft's import history.</param>
    /// <param name="session">The open draft, or null.</param>
    /// <param name="run">Runs work so a failure becomes a notice.</param>
    /// <param name="runBusy">The same, with the page's busy message showing.</param>
    public StudioImportViewModel(
        StudioImportServices importers,
        IStoragePicker picker,
        ITextCatalogue text,
        TimeProvider time,
        Func<StudioDraftSession?> session,
        Func<Func<CancellationToken, Task>, Task<bool>> run,
        Func<string, Func<CancellationToken, Task>, Task<bool>> runBusy)
    {
        ArgumentNullException.ThrowIfNull(importers);
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(runBusy);

        _importers = importers;
        _picker = picker;
        _text = text;
        _time = time;
        _session = session;
        _run = run;
        _runBusy = runBusy;
    }

    /// <summary>Whether the panel is showing.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>Which importer the panel is for.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Heading), nameof(Intro), nameof(NeedsSource), nameof(SourceIsFile))]
    [NotifyPropertyChangedFor(nameof(SourceIsFolder), nameof(CanChooseArchive))]
    private StudioImportKind _kind;

    /// <summary>The folder or file to import from.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSource))]
    private string? _source;

    /// <summary>The panel's heading.</summary>
    public string Heading => _text[Kind switch
    {
        StudioImportKind.Assets => nameof(Strings.Studio_Import_Assets_Heading),
        StudioImportKind.ModsFolder => nameof(Strings.Studio_Import_Mods_Heading),
        StudioImportKind.Pictures => nameof(Strings.Studio_Import_Pictures_Heading),
        StudioImportKind.Spreadsheet => nameof(Strings.Studio_Import_Sheet_Heading),
        _ => nameof(Strings.Studio_Import_Corrections_Heading),
    }];

    /// <summary>What this import does, in a sentence or two.</summary>
    public string Intro => _text[Kind switch
    {
        StudioImportKind.Assets => nameof(Strings.Studio_Import_Assets_Intro),
        StudioImportKind.ModsFolder => nameof(Strings.Studio_Import_Mods_Intro),
        StudioImportKind.Pictures => nameof(Strings.Studio_Import_Pictures_Intro),
        StudioImportKind.Spreadsheet => nameof(Strings.Studio_Import_Sheet_Intro),
        _ => nameof(Strings.Studio_Import_Corrections_Intro),
    }];

    /// <summary>Whether a source has been chosen.</summary>
    public bool HasSource => !string.IsNullOrWhiteSpace(Source);

    /// <summary>Whether this import reads a folder or file. Corrections need none.</summary>
    public bool NeedsSource => Kind != StudioImportKind.Corrections;

    /// <summary>Whether the source is a file.</summary>
    public bool SourceIsFile => Kind == StudioImportKind.Spreadsheet;

    /// <summary>Whether the source can be a folder.</summary>
    public bool SourceIsFolder => Kind is StudioImportKind.Assets or StudioImportKind.ModsFolder or StudioImportKind.Pictures;

    /// <summary>Whether the source can be an archive, as GitHub's <em>Download ZIP</em> gives.</summary>
    public bool CanChooseArchive => Kind == StudioImportKind.Assets;

    /// <summary>The preview's rows.</summary>
    public ObservableCollection<StudioImportRowViewModel> Rows { get; } = [];

    /// <summary>A spreadsheet's columns, and what each is for.</summary>
    public ObservableCollection<StudioSheetColumnViewModel> SheetColumns { get; } = [];

    /// <summary>Sentences about the source as a whole, or about rows an import skipped.</summary>
    public ObservableCollection<string> Messages { get; } = [];

    /// <summary>Whether there are rows.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>Whether there are columns to map.</summary>
    public bool HasSheetColumns => SheetColumns.Count > 0;

    /// <summary>Whether there are messages.</summary>
    public bool HasMessages => Messages.Count > 0;

    /// <summary>"135 items found, 120 ticked", or null before anything is read.</summary>
    public string? Summary => HasPlan
        ? _text.Format(nameof(Strings.Studio_Import_Summary), _text.Items(Rows.Count), _text.Items(Rows.Count(r => r.Include)))
        : null;

    /// <summary>Whether there is a summary.</summary>
    public bool HasSummary => HasPlan;

    /// <summary>What the last import did, or null.</summary>
    public string? Outcome { get; private set; }

    /// <summary>Whether there is an outcome to show.</summary>
    public bool HasOutcome => Outcome is not null;

    /// <summary>Whether anything is ticked to import.</summary>
    public bool CanApply => HasPlan && Rows.Any(r => r.Include);

    private bool HasPlan => _characterPlan is not null || _portraitPlan is not null || _sheetPlan is not null || _promotionPlan is not null;

    /// <summary>Opens the panel for an importer. Corrections are read at once; the rest wait for a source.</summary>
    public Task OpenAsync(StudioImportKind kind)
    {
        if (_session() is not { } session)
        {
            return Task.CompletedTask;
        }

        Close();
        Kind = kind;
        Source = kind == StudioImportKind.ModsFolder ? session.Current.Info.ModsDirectory : null;
        IsOpen = true;

        return kind == StudioImportKind.Corrections ? PlanAsync() : Task.CompletedTask;
    }

    /// <summary>Closes the panel and forgets the preview. The draft is not touched.</summary>
    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        ClearPlan();
        Messages.Clear();
        Outcome = null;
        NotifyAll();
    }

    /// <summary>Chooses a folder to import from, and reads it.</summary>
    [RelayCommand]
    public Task BrowseFolderAsync() =>
        _run(async ct =>
        {
            var title = _text[Kind == StudioImportKind.Assets
                ? nameof(Strings.Studio_Import_PickAssets)
                : nameof(Strings.Studio_Import_PickFolder)];

            if (await _picker.PickFolderAsync(title, Source, ct).ConfigureAwait(true) is { } folder)
            {
                Source = folder;
                await PlanAsync().ConfigureAwait(true);
            }
        });

    /// <summary>Chooses a file to import from — an archive or a spreadsheet — and reads it.</summary>
    [RelayCommand]
    public Task BrowseFileAsync() =>
        _run(async ct =>
        {
            var (title, filter) = Kind == StudioImportKind.Spreadsheet
                ? (_text[nameof(Strings.Studio_Import_PickSheet)],
                   new FileTypeFilter(_text[nameof(Strings.Studio_Import_Sheets)], SheetExtensions))
                : (_text[nameof(Strings.Studio_Import_PickAssets)],
                   new FileTypeFilter(_text[nameof(Strings.Studio_Import_Archives)], ArchiveExtensions));

            if (await _picker.PickFileAsync(title, [filter], null, ct).ConfigureAwait(true) is { } file)
            {
                Source = file;
                await PlanAsync().ConfigureAwait(true);
            }
        });

    /// <summary>Reads the source again and shows what importing it would do. Changes nothing.</summary>
    [RelayCommand]
    public Task PlanAsync()
    {
        if (_session() is not { } session || (NeedsSource && Source is not { Length: > 0 }))
        {
            return Task.CompletedTask;
        }

        var draft = session.Current;
        var source = Source ?? string.Empty;
        var kind = Kind;

        return _runBusy(
            _text[nameof(Strings.Studio_Import_Reading)],
            async ct =>
            {
                ClearPlan();
                Outcome = null;

                switch (kind)
                {
                    case StudioImportKind.Assets:
                        _characterPlan = await _importers.Assets.PlanAsync(draft, source, ct).ConfigureAwait(true);
                        break;
                    case StudioImportKind.ModsFolder:
                        _characterPlan = await _importers.ModsFolder.PlanAsync(draft, source, ct).ConfigureAwait(true);
                        break;
                    case StudioImportKind.Pictures:
                        _portraitPlan = await _importers.Pictures.PlanAsync(draft, source, ct).ConfigureAwait(true);
                        break;
                    case StudioImportKind.Spreadsheet:
                        _sheetPlan = await _importers.Spreadsheet.PlanAsync(draft, source, cancellationToken: ct).ConfigureAwait(true);
                        BuildColumns(draft);
                        break;
                    default:
                        _promotionPlan = await _importers.Corrections.PlanAsync(draft, ct).ConfigureAwait(true);
                        break;
                }

                ShowRows(draft);
            });
    }

    /// <summary>Ticks every row.</summary>
    [RelayCommand]
    public void SelectAll()
    {
        foreach (var row in Rows)
        {
            row.Include = true;
        }
    }

    /// <summary>Unticks every row.</summary>
    [RelayCommand]
    public void SelectNone()
    {
        foreach (var row in Rows)
        {
            row.Include = false;
        }
    }

    /// <summary>Adds the ticked rows to the draft, as one change that Undo takes back.</summary>
    [RelayCommand]
    public Task ApplyAsync()
    {
        if (_session() is not { } session || !CanApply)
        {
            return Task.CompletedTask;
        }

        var picks = Rows.ToList();

        return _runBusy(
            _text[nameof(Strings.Studio_Import_Applying)],
            async ct =>
            {
                var draft = session.Current;
                var now = _time.GetUtcNow();
                StudioImportOutcome outcome;

                if (_characterPlan is { } characters)
                {
                    List<CharacterImportChoice> choices =
                    [
                        .. characters.Rows.Select((row, i) => new CharacterImportChoice
                        {
                            SourcePath = row.SourcePath,
                            Include = picks[i].Include,
                            BaseCharacterId = picks[i].HasLink && !picks[i].KeepLink
                                ? EditField<string>.Cleared()
                                : EditField<string>.Unchanged,
                        }),
                    ];

                    outcome = Kind == StudioImportKind.Assets
                        ? _importers.Assets.Apply(draft, characters, choices, now)
                        : _importers.ModsFolder.Apply(draft, characters, choices, now);
                }
                else if (_portraitPlan is { } pictures)
                {
                    List<PortraitImportChoice> choices =
                    [
                        .. pictures.Rows.Select((row, i) => new PortraitImportChoice
                        {
                            SourceFile = row.SourceFile,
                            Include = picks[i].Include,
                            InternalName = picks[i].AssignTo is { } to
                                           && !string.Equals(to, row.InternalName, StringComparison.OrdinalIgnoreCase)
                                ? to
                                : null,
                        }),
                    ];

                    outcome = await _importers.Pictures.ApplyAsync(draft, pictures, choices, now, ct).ConfigureAwait(true);
                }
                else if (_sheetPlan is { } sheet)
                {
                    List<SpreadsheetImportChoice> choices =
                        [.. sheet.Rows.Select((row, i) => new SpreadsheetImportChoice(row.Line, picks[i].Include))];

                    outcome = await _importers.Spreadsheet.ApplyAsync(draft, sheet, choices, now, ct).ConfigureAwait(true);
                }
                else if (_promotionPlan is { } promotion)
                {
                    List<OverlayPromotionChoice> choices =
                        [.. promotion.Rows.Select((row, i) => new OverlayPromotionChoice(row.InternalName, picks[i].Include))];

                    outcome = await _importers.Corrections.ApplyAsync(draft, promotion, choices, now, ct).ConfigureAwait(true);
                }
                else
                {
                    return;
                }

                if (outcome.Changed)
                {
                    session.Apply(outcome.Draft);
                }

                ClearPlan();
                CollectionItems.Replace(Messages, () => outcome.Skipped);

                Outcome = _text.Format(
                    nameof(Strings.Studio_Import_Done),
                    _text.Characters(outcome.Created.Count),
                    _text.Characters(outcome.Updated.Count));

                NotifyAll();
            });
    }

    private void ClearPlan()
    {
        _characterPlan = null;
        _portraitPlan = null;
        _sheetPlan = null;
        _promotionPlan = null;
        ClearRows();
        ClearColumns();
    }

    private void NotifyAll()
    {
        OnPropertiesChanged(
            nameof(HasRows), nameof(HasSheetColumns), nameof(HasMessages), nameof(Summary), nameof(HasSummary),
            nameof(Outcome), nameof(HasOutcome), nameof(CanApply));
    }
}
