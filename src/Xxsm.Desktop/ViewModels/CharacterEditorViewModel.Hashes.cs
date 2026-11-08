using Xxsm.Packs.Hashes;

namespace Xxsm.Desktop.ViewModels;

public sealed partial class CharacterEditorViewModel
{

    /// <summary>Removes one hash from the list. Nothing is written until the editor is saved.</summary>
    [RelayCommand]
    private void RemoveHash(HashRowViewModel? row)
    {
        if (row is not null && Hashes.Remove(row))
        {
            RaiseHashesChanged();
        }
    }

    /// <summary>Reads the paste box, adds what it understood, and says so; an unknown kind is kept.</summary>
    [RelayCommand]
    private void ReadHashPaste()
    {
        var result = HashPaste.Parse(PastedHashes);

        if (result.IsEmpty && result.Rejected.Count == 0)
        {
            HashPasteSummary = _text[nameof(Strings.CharacterEditor_Paste_Nothing)];
            return;
        }

        var added = Add(result.Entries);

        HashPasteSummary = Describe(added, result.Hashes.Count - added, result.Rejected.Count);

        if (added > 0)
        {
            PastedHashes = string.Empty;
        }
    }

    /// <summary>Makes these the character's whole hash list, as the text editor saves; the paste box adds.</summary>
    public void ReplaceHashes(IReadOnlyList<PackHashEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        Hashes.Clear();

        foreach (var entry in entries)
        {
            if (!Hashes.Any(row =>
                    string.Equals(row.Hash, entry.Hash, StringComparison.OrdinalIgnoreCase)
                    && row.Kind == entry.Kind))
            {
                Hashes.Add(new HashRowViewModel(entry.Hash, entry.Kind));
            }
        }

        RaiseHashesChanged();
    }

    /// <summary>Adds hashes the editor was handed, from a paste or from a mod, skipping duplicates.</summary>
    public int Add(IReadOnlyList<PackHashEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        var added = 0;

        foreach (var entry in entries)
        {
            if (Hashes.Any(row =>
                    string.Equals(row.Hash, entry.Hash, StringComparison.OrdinalIgnoreCase)
                    && row.Kind == entry.Kind))
            {
                continue;
            }

            Hashes.Add(new HashRowViewModel(entry.Hash, entry.Kind));
            added++;
        }

        if (added > 0)
        {
            RaiseHashesChanged();
        }

        return added;
    }

    /// <summary>Says what a read of hashes produced, for the line under the paste box.</summary>
    /// <param name="added">How many were added.</param>
    /// <param name="duplicates">How many were already there.</param>
    /// <param name="rejected">How many were not hashes.</param>
    public string Describe(int added, int duplicates, int rejected)
    {
        var parts = new List<string>
        {
            _text.Format(nameof(Strings.CharacterEditor_Paste_Added), _text.Hashes(added)),
        };

        if (duplicates > 0)
        {
            parts.Add(_text.Format(nameof(Strings.CharacterEditor_Paste_Duplicates), duplicates));
        }

        if (rejected > 0)
        {
            parts.Add(_text.Format(nameof(Strings.CharacterEditor_Paste_Rejected), rejected));
        }

        return string.Join(" ", parts);
    }

    /// <summary>The hashes the editor holds, as entries for the Character Manager.</summary>
    public IReadOnlyList<PackHashEntry> HashEntries() =>
        [.. Hashes.Select(row => new PackHashEntry { Kind = row.Kind, Hash = row.Hash })];

    /// <summary>The hashes the user added that the variant does not already have.</summary>
    public IReadOnlyList<PackHashEntry> AddedHashes() =>
    [
        .. HashEntries().Where(entry => _existing is null
                                        || !_existing.Hashes.Any(existing => Same(existing, entry))),
    ];

    /// <summary>The hashes the variant has that the user removed from the list.</summary>
    public IReadOnlyList<string> RemovedHashes() =>
    [
        .. (_existing?.Hashes ?? [])
            .Where(existing => !Hashes.Any(row =>
                string.Equals(row.Hash, existing.Hash, StringComparison.OrdinalIgnoreCase)
                && row.Kind == existing.Kind))
            .Select(existing => existing.Hash)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    private void RaiseHashesChanged() => OnPropertiesChanged(nameof(HasHashes), nameof(HashesText));
}
