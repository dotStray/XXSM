namespace Xxsm.Core.Text;

/// <summary>Identifies word boundaries within names that join letters, digits and acronyms.</summary>
public static class WordBoundary
{
    /// <summary>Whether a token starts at an interior position: a case step up, a letter-digit switch, or an acronym's end.</summary>
    /// <param name="index">A position after the first character and before the end of the name.</param>
    public static bool IsStart(string value, int index)
    {
        ArgumentNullException.ThrowIfNull(value);

        var previous = value[index - 1];
        var current = value[index];

        if (char.IsAsciiDigit(current) != char.IsAsciiDigit(previous))
        {
            return true;
        }

        if (char.IsAsciiLetterUpper(current) && char.IsAsciiLetterLower(previous))
        {
            return true;
        }

        return char.IsAsciiLetterUpper(current)
            && char.IsAsciiLetterUpper(previous)
            && index + 1 < value.Length
            && char.IsAsciiLetterLower(value[index + 1]);
    }
}
