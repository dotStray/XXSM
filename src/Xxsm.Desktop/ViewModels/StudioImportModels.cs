namespace Xxsm.Desktop.ViewModels;

/// <summary>Where a Studio import reads from.</summary>
public enum StudioImportKind
{
    /// <summary>A model-importer assets repository, as a folder or an archive.</summary>
    Assets,

    /// <summary>A populated Mods folder.</summary>
    ModsFolder,

    /// <summary>A folder of pictures.</summary>
    Pictures,

    /// <summary>A CSV or TSV spreadsheet.</summary>
    Spreadsheet,

    /// <summary>The corrections a user made in the Character Manager.</summary>
    Corrections,
}

/// <summary>The Core services behind the import panel, as one dependency.</summary>
/// <param name="Assets">Reads an assets repository.</param>
/// <param name="ModsFolder">Reads a Mods folder.</param>
/// <param name="Pictures">Matches a folder of pictures.</param>
/// <param name="Spreadsheet">Reads a spreadsheet.</param>
/// <param name="Corrections">Promotes the user's corrections.</param>
public sealed record StudioImportServices(
    IHashAssetsImporter Assets,
    IModsFolderImporter ModsFolder,
    IPortraitFolderImporter Pictures,
    ISpreadsheetImporter Spreadsheet,
    IOverlayPromotion Corrections);

/// <summary>One row of an import preview, with its tick box.</summary>
/// <param name="name">What the row is about.</param>
/// <param name="detail">What importing it would do.</param>
/// <param name="include">Whether it starts ticked.</param>
/// <param name="link">The outfit link the importer guessed, in words, or null.</param>
/// <param name="notes">Anything worth saying beside it, or null.</param>
/// <param name="assignTo">For a picture, the character it matched, or null.</param>
/// <param name="characters">For a picture, the characters it could be given to; empty otherwise.</param>
public sealed partial class StudioImportRowViewModel(
    string name,
    string detail,
    bool include,
    string? link = null,
    string? notes = null,
    string? assignTo = null,
    IReadOnlyList<string>? characters = null) : ObservableObject
{
    /// <summary>What the row is about.</summary>
    public string Name { get; } = name;

    /// <summary>What importing it would do.</summary>
    public string Detail { get; } = detail;

    /// <summary>The outfit link the importer guessed, in words, or null.</summary>
    public string? LinkText { get; } = link;

    /// <summary>Whether there is a guessed outfit link to keep or drop.</summary>
    public bool HasLink => LinkText is not null;

    /// <summary>Anything worth saying beside the row, or null.</summary>
    public string? Notes { get; } = notes;

    /// <summary>Whether there are notes.</summary>
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);

    /// <summary>For a picture, the characters it could be given to.</summary>
    public IReadOnlyList<string> Characters { get; } = characters ?? [];

    /// <summary>Whether a character can be chosen for the row.</summary>
    public bool CanAssign => Characters.Count > 0;

    /// <summary>Whether to import the row.</summary>
    [ObservableProperty]
    private bool _include = include;

    /// <summary>Whether to keep the guessed outfit link. Unticked, the character is not an outfit of anyone.</summary>
    [ObservableProperty]
    private bool _keepLink = true;

    /// <summary>For a picture, the character to give it to.</summary>
    [ObservableProperty]
    private string? _assignTo = assignTo;

    partial void OnAssignToChanged(string? value)
    {
        // Choosing a character for a picture is saying to use it.
        if (value is not null)
        {
            Include = true;
        }
    }
}

/// <summary>A choice of what a spreadsheet column is for.</summary>
/// <param name="Label">The words shown for it.</param>
/// <param name="Field">The field.</param>
/// <param name="AttributeId">For an attribute, which one.</param>
public sealed record StudioSheetFieldOption(string Label, SpreadsheetField Field, string? AttributeId);

/// <summary>One spreadsheet column, and what it is used for.</summary>
/// <param name="index">The 0-based column.</param>
/// <param name="header">Its header.</param>
/// <param name="options">What it could be used for.</param>
/// <param name="selected">What it is used for now.</param>
public sealed partial class StudioSheetColumnViewModel(
    int index,
    string header,
    IReadOnlyList<StudioSheetFieldOption> options,
    StudioSheetFieldOption selected) : ObservableObject
{
    /// <summary>The 0-based column.</summary>
    public int Index { get; } = index;

    /// <summary>Its header.</summary>
    public string Header { get; } = header;

    /// <summary>What it could be used for.</summary>
    public IReadOnlyList<StudioSheetFieldOption> Options { get; } = options;

    /// <summary>What it is used for.</summary>
    [ObservableProperty]
    private StudioSheetFieldOption? _selected = selected;
}

