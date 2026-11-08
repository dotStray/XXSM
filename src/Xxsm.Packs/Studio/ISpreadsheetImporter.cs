namespace Xxsm.Packs.Studio;
/// <summary>Imports characters from a CSV or TSV file with a header row, mapped column by column.</summary>
public interface ISpreadsheetImporter
{
    /// <summary>Reads a spreadsheet and works out what importing it would do. Changes nothing.</summary>
    /// <param name="draft">The draft it would be imported into.</param>
    /// <param name="file">The CSV or TSV file.</param>
    /// <param name="columns">What each column is for, or null to have it suggested from the header.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">The file does not exist, is too large to be a roster, or cannot be
    /// read.</exception>
    Task<SpreadsheetImportPlan> PlanAsync(
        PackDraft draft,
        string file,
        IReadOnlyList<SpreadsheetColumn>? columns = null,
        CancellationToken cancellationToken = default);

    /// <summary>Applies the chosen rows, copying any portrait files into the draft's folder.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="plan">The preview.</param>
    /// <param name="choices">Which rows to import; a row with no choice takes its default.</param>
    /// <param name="now">When, for the draft's history.</param>
    /// <param name="cancellationToken">Cancels between rows.</param>
    /// <returns>The new draft and what changed; a portrait that cannot be copied is named as skipped.</returns>
    Task<StudioImportOutcome> ApplyAsync(
        PackDraft draft,
        SpreadsheetImportPlan plan,
        IReadOnlyList<SpreadsheetImportChoice>? choices,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

