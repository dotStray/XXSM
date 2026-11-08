namespace Xxsm.Packs.Studio;
/// <summary>Attaches portraits in bulk from a folder of pictures, matched to characters by file name.</summary>
public interface IPortraitFolderImporter
{
    /// <summary>Matches every picture directly inside a folder to a character. Changes nothing.</summary>
    /// <param name="draft">The draft whose characters the pictures are for.</param>
    /// <param name="folder">The folder of pictures. Only its own files are read, not its subfolders.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="ModOperationException">The folder does not exist or cannot be listed.</exception>
    Task<PortraitImportPlan> PlanAsync(PackDraft draft, string folder, CancellationToken cancellationToken = default);

    /// <summary>Copies the chosen pictures into the draft's folder and points each character at its own.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="plan">The preview.</param>
    /// <param name="choices">What was decided per picture; a row with no choice takes its defaults.</param>
    /// <param name="now">When, for the draft's history.</param>
    /// <param name="cancellationToken">Cancels between pictures. Pictures already copied stay copied.</param>
    /// <returns>The new draft, for the caller to save, and what changed; a picture that fails is
    /// skipped.</returns>
    Task<StudioImportOutcome> ApplyAsync(
        PackDraft draft,
        PortraitImportPlan plan,
        IReadOnlyList<PortraitImportChoice>? choices,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

