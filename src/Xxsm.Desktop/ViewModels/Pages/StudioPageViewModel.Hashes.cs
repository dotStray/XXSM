using Xxsm.Packs.Hashes;

namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <inheritdoc />
    public void EditHashes(StudioCharacterRowViewModel row, string text) => ReplaceHashes(row, text, nameof(Strings.Studio_Cell_NoHashes));

    // The hashes panel

    /// <summary>One character's hashes as text: the same editor the Character Manager opens.</summary>
    public HashListEditorViewModel HashList { get; }

    /// <summary>The character whose hashes the editor is showing, or null when it is closed.</summary>
    public StudioCharacterRowViewModel? HashesRow { get; private set; }

    /// <summary>Opens the hashes editor on a character, one hash per line.</summary>
    public void OpenHashes(StudioCharacterRowViewModel row) => OpenHashes(row, []);

    /// <summary>Opens the hashes editor on a character, with some of them marked for a look.</summary>
    /// <param name="row">The character.</param>
    /// <param name="marks">The hashes to point out, and why.</param>
    public void OpenHashes(StudioCharacterRowViewModel row, IReadOnlyList<StudioMarkedHashViewModel> marks)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(marks);

        HashesRow = row;
        OnPropertyChanged(nameof(HashesRow));

        HashList.Open(
            Text.Format(nameof(Strings.Studio_Hashes_Title), row.DisplayName),
            row.Hashes,
            text => ReplaceHashes(row, text, nameof(Strings.HashList_NoHashes)),
            [.. marks, .. IgnoredMarks(row)],
            StopIgnoring);
    }

    /// <summary>A mark on each of a character's hashes the pack ignores, with an offer to count it again.</summary>
    internal IReadOnlyList<StudioMarkedHashViewModel> IgnoredMarks(StudioCharacterRowViewModel row)
    {
        ArgumentNullException.ThrowIfNull(row);

        if (Session?.Current.Hashes.IgnoredHashes is not { Count: > 0 } ignored)
        {
            return [];
        }

        var set = ignored.ToHashSet(StringComparer.OrdinalIgnoreCase);

        return
        [
            .. row.Hashes
                .Where(set.Contains)
                .Select(hash => new StudioMarkedHashViewModel(hash, Text[nameof(Strings.Studio_Hashes_Mark_Ignored)])
                {
                    IsIgnored = true,
                }),
        ];
    }

    /// <summary>Takes one hash off the pack's list of hashes to ignore, so the sorter scores it again.</summary>
    /// <returns>True when the draft took it.</returns>
    internal bool StopIgnoring(string hash)
    {
        if (!Edit(draft => DraftEdits.UnignoreHashes(draft, [hash]).Draft))
        {
            return false;
        }

        _notifications.Add(
            NotificationSeverity.Information,
            DraftTitle,
            Text.Format(nameof(Strings.Studio_Sharing_StoppedIgnoring), hash));

        return true;
    }

    /// <summary>Makes what was typed the character's whole hash list.</summary>
    /// <param name="row">The character.</param>
    /// <param name="text">What was typed.</param>
    /// <param name="noHashes">What to say when it holds no hash, naming the cell or the box.</param>
    private bool ReplaceHashes(StudioCharacterRowViewModel row, string? text, string noHashes)
    {
        ArgumentNullException.ThrowIfNull(row);

        var parsed = HashPaste.Parse(text);

        // Text that holds no hash is a mistake, not a request to remove them all.
        if (parsed.IsEmpty && !string.IsNullOrWhiteSpace(text))
        {
            Refuse(parsed.Rejected.Count > 0
                ? Text.Format(nameof(Strings.Studio_Cell_NotAHash), parsed.Rejected[0].Text, parsed.Rejected[0].Reason)
                : Text[noHashes]);
            return false;
        }

        if (!Edit(draft => DraftEdits.ReplaceHashes(draft, row.InternalName, parsed.Entries).Draft))
        {
            return false;
        }

        foreach (var rejected in parsed.Rejected)
        {
            _notifications.Add(
                NotificationSeverity.Warning,
                row.DisplayName,
                Text.Format(nameof(Strings.Studio_Cell_NotAHash), rejected.Text, rejected.Reason));
        }

        return true;
    }
}
