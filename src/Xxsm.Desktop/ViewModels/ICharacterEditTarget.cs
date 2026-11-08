namespace Xxsm.Desktop.ViewModels;
/// <summary>Somewhere besides the selected game the Character Manager can edit in: a Pack Studio draft.</summary>
public interface ICharacterEditTarget
{
    /// <summary>What the character is read from, and what its outfit and hash choices come from.</summary>
    GameData Data { get; }

    /// <summary>Writes what the editor holds.</summary>
    /// <param name="editor">The editor, open on a character of <see cref="Data"/>.</param>
    /// <param name="cancellationToken">Cancels before anything is written.</param>
    /// <exception cref="Xxsm.Core.ModOperationException">The change was refused; the reason is the message.</exception>
    Task<IReadOnlyList<string>> SaveAsync(CharacterEditorViewModel editor, CancellationToken cancellationToken);

    /// <summary>The hashes being ignored where the character lives, to mark in the hash editor; often none.</summary>
    IReadOnlySet<string> IgnoredHashes => System.Collections.Immutable.ImmutableHashSet<string>.Empty;

    /// <summary>Takes one hash off that list, so the sorter scores it again.</summary>
    /// <returns>True when it was taken off; false when there is no list to take it off.</returns>
    bool StopIgnoring(string hash) => false;
}

