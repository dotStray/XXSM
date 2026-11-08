namespace Xxsm.Packs.Studio;

/// <summary>What a spreadsheet column is used for.</summary>
public enum SpreadsheetField
{
    /// <summary>Not used.</summary>
    Ignore = 0,

    /// <summary>The character's internal name.</summary>
    InternalName,

    /// <summary>The name shown in the grid.</summary>
    DisplayName,

    /// <summary>The character this is an outfit of, by internal or display name.</summary>
    BaseCharacter,

    /// <summary>Whether this is its family's default outfit.</summary>
    IsDefault,

    /// <summary>Other names, separated by semicolons or bars.</summary>
    Aliases,

    /// <summary>The folder mods are filed in.</summary>
    ModFilesName,

    /// <summary>The release date.</summary>
    ReleaseDate,

    /// <summary>Free-text notes.</summary>
    Notes,

    /// <summary>Whether it is hidden from the grid.</summary>
    Hidden,

    /// <summary>A portrait: a web address, a picture already in the pack, or a picture file on this computer.</summary>
    Image,

    /// <summary>One of the game's attributes, named by <see cref="SpreadsheetColumn.AttributeId"/>.</summary>
    Attribute,
}

/// <summary>What one column of a spreadsheet is used for.</summary>
/// <param name="Index">The 0-based column.</param>
/// <param name="Header">The column's header text.</param>
/// <param name="Field">What it fills in.</param>
/// <param name="AttributeId">For <see cref="SpreadsheetField.Attribute"/>, which attribute.</param>
public sealed record SpreadsheetColumn(int Index, string Header, SpreadsheetField Field, string? AttributeId = null);

/// <summary>What importing one spreadsheet row would do.</summary>
public enum SpreadsheetRowAction
{
    /// <summary>A character the draft does not have yet.</summary>
    Create,

    /// <summary>A character the draft has, with values that differ.</summary>
    Update,

    /// <summary>A character the draft has, already exactly as the row says.</summary>
    Unchanged,

    /// <summary>A row that cannot become a character; <see cref="SpreadsheetImportRow.Notes"/> says why.</summary>
    Invalid,
}

/// <summary>One row of a spreadsheet, and what importing it would do.</summary>
public sealed record SpreadsheetImportRow
{
    /// <summary>The line the row starts on in the file. The row's key.</summary>
    public required int Line { get; init; }

    /// <summary>The character it is about, or null when the row has no usable name.</summary>
    public string? InternalName { get; init; }

    /// <summary>What importing it would do.</summary>
    public required SpreadsheetRowAction Action { get; init; }

    /// <summary>The character as it would be after the import, or null for an invalid row.</summary>
    public PackVariant? Variant { get; init; }

    /// <summary>For an update, the fields that would change, by their pack names.</summary>
    public IReadOnlyList<string> ChangedFields { get; init; } = [];

    /// <summary>A picture file on this computer to copy into the pack as its portrait, or null.</summary>
    public string? ImageFile { get; init; }

    /// <summary>Whether the row starts ticked: rows that create or change a character.</summary>
    public required bool SelectedByDefault { get; init; }

    /// <summary>Sentences about the row: why it is invalid, or which cells were not understood.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];
}

/// <summary>What importing a spreadsheet would do. Reading it changed nothing.</summary>
public sealed record SpreadsheetImportPlan
{
    /// <summary>The file that was read.</summary>
    public required string Source { get; init; }

    /// <summary>The table as read, so a different column mapping can be tried without reading again.</summary>
    public required DelimitedTable Table { get; init; }

    /// <summary>What each column is used for in this plan.</summary>
    public required IReadOnlyList<SpreadsheetColumn> Columns { get; init; }

    /// <summary>One row per spreadsheet row.</summary>
    public required IReadOnlyList<SpreadsheetImportRow> Rows { get; init; }

    /// <summary>Anything noticed about the file as a whole.</summary>
    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }

    /// <summary>How many rows would create a character.</summary>
    public int CreateCount => Rows.Count(r => r.Action == SpreadsheetRowAction.Create);

    /// <summary>How many rows would change a character.</summary>
    public int UpdateCount => Rows.Count(r => r.Action == SpreadsheetRowAction.Update);

    /// <summary>How many rows cannot be used.</summary>
    public int InvalidCount => Rows.Count(r => r.Action == SpreadsheetRowAction.Invalid);
}

/// <summary>Whether to import one spreadsheet row.</summary>
/// <param name="Line">The row, by <see cref="SpreadsheetImportRow.Line"/>.</param>
/// <param name="Include">Whether to import it.</param>
public sealed record SpreadsheetImportChoice(int Line, bool Include);

