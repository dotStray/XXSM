namespace Xxsm.Desktop.ViewModels;

/// <summary>One field the comparison panel offers, with its tick box.</summary>
public sealed partial class GameBananaFillRowViewModel : ObservableObject
{
    /// <summary>Creates the row.</summary>
    /// <param name="entry">What the mod has and what the page says.</param>
    /// <param name="label">The field's name, in the interface's own words.</param>
    /// <param name="empty">What to show where the mod has nothing.</param>
    public GameBananaFillRowViewModel(ModEnrichmentEntry entry, string label, string empty)
    {
        ArgumentNullException.ThrowIfNull(entry);

        Entry = entry;
        FieldLabel = label;
        CurrentText = entry.Current is { Length: > 0 } current ? OneLine(current) : empty;
        ProposedText = entry.Proposed is { Length: > 0 } proposed ? OneLine(proposed) : string.Empty;
        _isTaken = entry.Selected;
    }

    /// <summary>What the mod has and what the page says.</summary>
    public ModEnrichmentEntry Entry { get; }

    /// <summary>Which field this row is about.</summary>
    public ModEnrichmentField Field => Entry.Field;

    /// <summary>The field's name.</summary>
    public string FieldLabel { get; }

    /// <summary>What the mod has now, on one line.</summary>
    public string CurrentText { get; }

    /// <summary>What the page says, on one line.</summary>
    public string ProposedText { get; }

    /// <summary>Whether this row is ticked; it starts ticked only where the mod has nothing.</summary>
    [ObservableProperty]
    private bool _isTaken;

    private static string OneLine(string value)
    {
        var flat = value.ReplaceLineEndings(" ").Trim();

        return flat.Length <= 90 ? flat : flat[..89] + "…";
    }
}

/// <summary>A mod's GameBanana page beside what the mod has, taking only what is ticked.</summary>
/// <remarks>How <see cref="LinkAsync"/> behaves follows the paste setting; every way links the mod.</remarks>
public sealed partial class GameBananaFillViewModel(
    IGameBananaClient client,
    IModEnrichment enrichment,
    IAppSettingsStore settings,
    INotificationService notifications,
    ViewModelWorkRunner runner,
    ITextCatalogue text,
    IUrlLauncher urls,
    Func<CancellationToken, Task> rescan) : ObservableObject
{
    private readonly IAppSettingsStore _settings = settings;

    private ModEnrichmentPlan? _plan;
    private CancellationTokenSource? _lookup;

    /// <summary>Whether the panel is on screen.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>Whether the page is being read.</summary>
    [ObservableProperty]
    private bool _isReading;

    /// <summary>The mod page's title, for the subtitle.</summary>
    [ObservableProperty]
    private string? _modName;

    /// <summary>The mod's page, for the link.</summary>
    [ObservableProperty]
    private string? _pageUrl;

    /// <summary>What happened, or is happening, or null.</summary>
    [ObservableProperty]
    private string? _note;

    /// <summary>One row per field the page has something for.</summary>
    public ObservableCollection<GameBananaFillRowViewModel> Rows { get; } = [];

    /// <summary>Whether there is anything to tick.</summary>
    public bool HasRows => Rows.Count > 0;

    /// <summary>Links a mod to its GameBanana page and does whatever the settings say about filling it in.</summary>
    /// <param name="modFolder">The mod's own folder.</param>
    /// <param name="modId">The mod id its address named.</param>
    /// <param name="cancellationToken">Cancels the look-up.</param>
    /// <returns>A task that completes when the panel is up, or the writing is done.</returns>
    public async Task LinkAsync(string modFolder, long modId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modFolder);

        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(true);

        if (!settings.GameBanana.Enabled)
        {
            notifications.Add(
                NotificationSeverity.Warning,
                text[nameof(Strings.GameBanana_Fill_Heading)],
                text[nameof(Strings.ModInstall_Url_Off)]);

            return;
        }

        Close();
        using var lookup = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _lookup = lookup;
        IsReading = true;
        IsOpen = settings.GameBanana.PasteIntoExisting == GameBananaPasteAction.Ask;
        Note = text[nameof(Strings.GameBanana_Prompt_Reading)];

        ModEnrichmentPlan? plan = null;

        var ran = await runner.RunAsync(
            text[nameof(Strings.GameBanana_Fill_Heading)],
            async ct =>
            {
                var page = await client.GetModAsync(modId, cancellationToken: ct).ConfigureAwait(true);
                ct.ThrowIfCancellationRequested();
                plan = await enrichment.PlanAsync(modFolder, page, ct).ConfigureAwait(true);
            },
            lookup.Token).ConfigureAwait(true);

        if (!ReferenceEquals(_lookup, lookup))
        {
            return;
        }

        _lookup = null;
        IsReading = false;

        if (!ran || lookup.IsCancellationRequested || plan is null)
        {
            Close();

            return;
        }

        _plan = plan;
        ModName = plan.Mod.Name;
        PageUrl = plan.Mod.PageUrl.AbsoluteUri;

        switch (settings.GameBanana.PasteIntoExisting)
        {
            case GameBananaPasteAction.SaveOnly:
                await WriteAsync([], cancellationToken).ConfigureAwait(true);

                return;

            case GameBananaPasteAction.FillBlanks:
                await WriteAsync(plan.BlankFields, cancellationToken).ConfigureAwait(true);

                return;

            default:
                CollectionItems.Append(Rows, plan.Differences, entry => new GameBananaFillRowViewModel(
                        entry, LabelOf(entry.Field), text[nameof(Strings.GameBanana_Fill_Empty)]));

                Note = HasRows ? null : text[nameof(Strings.GameBanana_Fill_Nothing)];
                OnPropertyChanged(nameof(HasRows));

                // Nothing to choose between: link it and say so.
                if (!HasRows)
                {
                    await WriteAsync([], cancellationToken).ConfigureAwait(true);
                }

                return;
        }
    }

    /// <summary>Writes the ticked fields into the mod.</summary>
    [RelayCommand]
    public Task ApplyAsync() =>
        WriteAsync(
            [.. Rows.Where(row => row.IsTaken).Select(row => row.Field)],
            CancellationToken.None);

    /// <summary>Closes the panel and writes nothing.</summary>
    [RelayCommand]
    public void Close()
    {
        var lookup = _lookup;
        _lookup = null;
        lookup?.Cancel();
        IsReading = false;
        IsOpen = false;
        Reset();
    }

    /// <summary>Opens the mod's GameBanana page in the browser.</summary>
    [RelayCommand]
    public Task OpenPageAsync() => PageUrl is { Length: > 0 } address
        ? urls.OpenAsync(address, CancellationToken.None)
        : Task.CompletedTask;

    private async Task WriteAsync(
        IReadOnlyCollection<ModEnrichmentField> take, CancellationToken cancellationToken)
    {
        if (_plan is not { } plan)
        {
            return;
        }

        ModEnrichmentResult? result = null;

        var ran = await runner.RunAsync(
            text[nameof(Strings.GameBanana_Fill_Heading)],
            async ct => result = await enrichment.ApplyAsync(plan, take, ct).ConfigureAwait(true),
            cancellationToken).ConfigureAwait(true);

        if (ReferenceEquals(_plan, plan))
        {
            Close();
        }

        if (!ran || result is null)
        {
            return;
        }

        notifications.Add(
            NotificationSeverity.Information,
            text[nameof(Strings.GameBanana_Fill_Heading)],
            result.Changed
                ? text.Format(nameof(Strings.GameBanana_Fill_Applied), text.Fields(result.Applied.Count))
                : text[nameof(Strings.GameBanana_Fill_Linked)]);

        if (result.PictureError is { Length: > 0 } pictureError)
        {
            notifications.Add(
                NotificationSeverity.Warning,
                text[nameof(Strings.GameBanana_Fill_Heading)],
                text.Format(nameof(Strings.GameBanana_Fill_PictureFailed), pictureError));
        }

        await rescan(cancellationToken).ConfigureAwait(true);
    }

    private string LabelOf(ModEnrichmentField which) => which switch
    {
        ModEnrichmentField.Name => text[nameof(Strings.GameBanana_Field_Name)],
        ModEnrichmentField.Author => text[nameof(Strings.GameBanana_Field_Author)],
        ModEnrichmentField.Version => text[nameof(Strings.GameBanana_Field_Version)],
        ModEnrichmentField.Description => text[nameof(Strings.GameBanana_Field_Description)],
        _ => text[nameof(Strings.GameBanana_Field_Picture)],
    };

    private void Reset()
    {
        Rows.Clear();
        _plan = null;
        ModName = null;
        PageUrl = null;
        Note = null;
        OnPropertyChanged(nameof(HasRows));
    }
}
