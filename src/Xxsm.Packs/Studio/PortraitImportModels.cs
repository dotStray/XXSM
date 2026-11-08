namespace Xxsm.Packs.Studio;

/// <summary>How a picture's file name was matched to a character.</summary>
public enum PortraitMatch
{
    /// <summary>Nothing matched, or more than one character did. Listed for a person to assign.</summary>
    None = 0,

    /// <summary>A character's name was found inside a longer file name.</summary>
    Partial = 1,

    /// <summary>The file name is a character's name, alias or folder name, compared as names match.</summary>
    Name = 2,

    /// <summary>The file name is a character's internal name.</summary>
    Exact = 3,
}

/// <summary>One picture found, and the character it would become the portrait of.</summary>
public sealed record PortraitImportRow
{
    /// <summary>The picture's absolute path. The row's key.</summary>
    public required string SourceFile { get; init; }

    /// <summary>The picture's file name.</summary>
    public required string FileName { get; init; }

    /// <summary>The file's size, so a large picture can be pointed out before it goes into a pack.</summary>
    public long Bytes { get; init; }

    /// <summary>The character it matched, or null.</summary>
    public string? InternalName { get; init; }

    /// <summary>How it matched.</summary>
    public required PortraitMatch Match { get; init; }

    /// <summary>The portrait that character has now, when it has one and this would replace it.</summary>
    public string? CurrentImage { get; init; }

    /// <summary>Whether the row starts ticked: a picture matched to a character with no portrait yet.</summary>
    public required bool SelectedByDefault { get; init; }

    /// <summary>A sentence about the row worth showing beside it, or null.</summary>
    public string? Note { get; init; }
}

/// <summary>What importing a folder of pictures would do. Reading it changed nothing.</summary>
public sealed record PortraitImportPlan
{
    /// <summary>The folder that was read.</summary>
    public required string Source { get; init; }

    /// <summary>One row per picture, in file-name order.</summary>
    public required IReadOnlyList<PortraitImportRow> Rows { get; init; }

    /// <summary>Anything noticed about the folder as a whole.</summary>
    public required IReadOnlyList<Diagnostic> Diagnostics { get; init; }

    /// <summary>The pictures nothing matched, for a person to assign by hand.</summary>
    public IEnumerable<PortraitImportRow> Unmatched => Rows.Where(r => r.Match == PortraitMatch.None);
}

/// <summary>What a person decided about one picture.</summary>
public sealed record PortraitImportChoice
{
    /// <summary>The row, by <see cref="PortraitImportRow.SourceFile"/>.</summary>
    public required string SourceFile { get; init; }

    /// <summary>Whether to use it.</summary>
    public required bool Include { get; init; }

    /// <summary>The character to give it to, or null to keep the match.</summary>
    public string? InternalName { get; init; }
}

