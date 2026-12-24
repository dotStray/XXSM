namespace Xxsm.Core.Ini;

/// <summary>One setting a mod keeps between game sessions: a <c>global persist $name</c> line in <c>[Constants]</c>.</summary>
/// <param name="File">The INI, relative to the mod folder, with <c>/</c> separators.</param>
/// <param name="Line">The declaration's line number, from 1.</param>
/// <param name="Name">The setting's name as written, with its <c>$</c>.</param>
/// <param name="Default">The value the line gives it, or null when it gives none and the game starts it at 0.</param>
/// <param name="InGame">The value the game saved, as the shortest number that reads back the same; null when none.</param>
/// <param name="Original">The default in the mod's kept original, 0 when it gave none; null when there is no kept
/// original or it does not declare this setting.</param>
public sealed record SavedSetting(string File, int Line, string Name, string? Default, string? InGame, string? Original)
{
    /// <summary>The default as the game reads it: <c>0</c> when the line gives none.</summary>
    public string EffectiveDefault => Default ?? "0";

    /// <summary>Whether the game saved a value other than the default.</summary>
    public bool DiffersFromGame => InGame is not null && !SavedSettingValues.SameNumber(EffectiveDefault, InGame);

    /// <summary>Whether the default is no longer the one the mod came with.</summary>
    public bool DiffersFromOriginal => Original is not null && !SavedSettingValues.SameNumber(EffectiveDefault, Original);
}

/// <summary>A mod's saved settings, where the game keeps them, and what could not be read.</summary>
/// <param name="Settings">Every setting, file by file in name order, each file's in file order.</param>
/// <param name="GameSettingsFile">The game's <c>d3dx_user.ini</c>, whether or not it exists yet; null when no
/// <c>d3dx.ini</c> was found above the mod.</param>
/// <param name="Problems">What could not be read, each as a sentence.</param>
public sealed record SavedSettingsReadResult(
    IReadOnlyList<SavedSetting> Settings, string? GameSettingsFile, IReadOnlyList<string> Problems);

/// <summary>One new default for a saved setting.</summary>
/// <param name="File">The INI, as <see cref="SavedSetting.File"/> gave it.</param>
/// <param name="Line">The line, as <see cref="SavedSetting.Line"/> gave it.</param>
/// <param name="ExpectedDefault">The default as it was read, null for none.</param>
/// <param name="Value">The new default: a number.</param>
public sealed record SavedSettingEdit(string File, int Line, string? ExpectedDefault, string Value);

/// <summary>Numbers as the game reads and writes them.</summary>
public static class SavedSettingValues
{
    /// <summary>Reads a number the way a <c>[Constants]</c> default is read; false for anything else.</summary>
    public static bool TryParse(string? text, out float value) =>
        float.TryParse(text?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && float.IsFinite(value);

    /// <summary>Whether two texts are the same number to the game, which keeps 32-bit floats.</summary>
    public static bool SameNumber(string? left, string? right) =>
        TryParse(left, out var a) && TryParse(right, out var b) && a.Equals(b);

    /// <summary>The shortest plain decimal that reads back as <paramref name="value"/>: <c>0.7957</c>, not <c>0.795700014</c>.</summary>
    public static string Shortest(float value)
    {
        if (value == 0)
        {
            return "0";
        }

        var text = value.ToString(CultureInfo.InvariantCulture);

        var exponent = text.IndexOf('E', StringComparison.Ordinal);
        if (exponent < 0)
        {
            return text;
        }

        // Expand the exponent without rounding the float's shortest round-trip digits a second time.
        var sign = value < 0 ? "-" : string.Empty;
        var digits = text[sign.Length..exponent].Replace(".", string.Empty, StringComparison.Ordinal);
        var point = 1 + int.Parse(text.AsSpan(exponent + 1), CultureInfo.InvariantCulture);
        if (point <= 0)
        {
            return sign + "0." + new string('0', -point) + digits;
        }

        return sign + (point >= digits.Length ? digits.PadRight(point, '0') : digits.Insert(point, "."));
    }
}
