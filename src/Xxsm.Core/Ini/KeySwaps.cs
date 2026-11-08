namespace Xxsm.Core.Ini;

/// <summary>Which part of a key binding a field is.</summary>
public enum KeySwapFieldKind
{
    /// <summary>A <c>key</c> line: the key that steps forward. There may be several.</summary>
    Key,

    /// <summary>A <c>back</c> line: the key that steps backward.</summary>
    Back,

    /// <summary>A <c>$variable</c> line: the values the binding cycles through or sets.</summary>
    Variable,
}

/// <summary>One editable line of a key binding.</summary>
/// <param name="Kind">Which part of the binding it is.</param>
/// <param name="Name">The setting's name as written: <c>key</c>, <c>back</c> or <c>$swapvar</c>.</param>
/// <param name="Line">Its line number in the file, from 1.</param>
/// <param name="Value">Its value as written, trimmed.</param>
public sealed record KeySwapField(KeySwapFieldKind Kind, string Name, int Line, string Value);

/// <summary>One key binding in a mod: a <c>[Key…]</c> section with a <c>key</c> line.</summary>
/// <param name="File">The INI, relative to the mod folder, with <c>/</c> separators.</param>
/// <param name="Section">The section's name, without brackets.</param>
/// <param name="Type">Its <c>type</c> (<c>cycle</c>, <c>toggle</c>, <c>hold</c>), or null.</param>
/// <param name="Fields">The <c>key</c>, <c>back</c> and <c>$variable</c> lines, in file order.</param>
public sealed record KeySwapSection(string File, string Section, string? Type, IReadOnlyList<KeySwapField> Fields);

/// <summary>A mod's key bindings, and the INIs that could not be read for them.</summary>
/// <param name="Sections">Every binding, file by file in name order, each file's in file order.</param>
/// <param name="Problems">INIs that were skipped, each with why.</param>
public sealed record KeySwapReadResult(IReadOnlyList<KeySwapSection> Sections, IReadOnlyList<string> Problems);

/// <summary>One change to a key binding's line.</summary>
/// <param name="File">The INI, relative to the mod folder, as <see cref="KeySwapSection.File"/> gave it.</param>
/// <param name="Line">The line number, as <see cref="KeySwapField.Line"/> gave it.</param>
/// <param name="ExpectedValue">The value the line had when it was read.</param>
/// <param name="Value">The value to write.</param>
public sealed record KeySwapEdit(string File, int Line, string ExpectedValue, string Value);
