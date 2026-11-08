using Xxsm.Packs.Hashes;

namespace Xxsm.Desktop.ViewModels;

public sealed partial class CharacterManagerViewModel
{

    /// <summary>Opens the whole hash list in a box, one per line, so twenty of them can be fixed at once.</summary>
    [RelayCommand]
    private void OpenHashList()
    {
        if (Editor is not { } editor)
        {
            return;
        }

        IReadOnlySet<string> ignored = _target?.IgnoredHashes ?? System.Collections.Immutable.ImmutableHashSet<string>.Empty;

        HashList.Open(
            Text.Format(nameof(Strings.Studio_Hashes_Title), editor.Name),
            editor.Hashes.Select(row => row.Hash),
            text => ReadHashList(editor, text),
            [
                .. editor.Hashes
                    .Where(row => ignored.Contains(row.Hash))
                    .Select(row => new StudioMarkedHashViewModel(row.Hash, Text[nameof(Strings.Studio_Hashes_Mark_Ignored)])
                    {
                        IsIgnored = true,
                    }),
            ],
            _target is { } target ? target.StopIgnoring : null);
    }

    /// <summary>Makes the box the editor's whole hash list; the character changes only when the editor saves.</summary>
    /// <returns>True when the box was taken, so the editor can close.</returns>
    private bool ReadHashList(CharacterEditorViewModel editor, string text)
    {
        var parsed = HashPaste.Parse(text);

        // Text that holds no hash is a mistake, not a request to remove them all.
        if (parsed.IsEmpty && !string.IsNullOrWhiteSpace(text))
        {
            editor.HashPasteSummary = parsed.Rejected.Count > 0
                ? Text.Format(nameof(Strings.Studio_Cell_NotAHash), parsed.Rejected[0].Text, parsed.Rejected[0].Reason)
                : Text[nameof(Strings.HashList_NoHashes)];

            return false;
        }

        editor.ReplaceHashes(parsed.Entries);
        editor.HashPasteSummary = Text.Format(nameof(Strings.CharacterEditor_Hashes_Count), Text.Hashes(editor.Hashes.Count));

        return true;
    }

    /// <summary>Shows every mod in the Mods folder to learn hashes from, the edited character's own first.</summary>
    [RelayCommand]
    private Task LearnFromModAsync()
    {
        if (Editor is not { } editor || Data is not { } data)
        {
            return Task.CompletedTask;
        }

        var own = editor.Existing?.ModFilesName;

        List<(InstalledMod Mod, string? Character)> candidates =
        [
            .. (game.Inventory?.AllMods ?? [])
                .Select(mod => (Mod: mod, Character: UnsortedMods.CharacterFor(mod.VariantFolderName, data)?.DisplayName))
                .OrderBy(pair => own is not null && PathComparer.AreNamesEqual(pair.Mod.VariantFolderName, own) ? 0 : 1)
                .ThenBy(pair => pair.Character ?? pair.Mod.VariantFolderName ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(pair => pair.Mod.DisplayName, StringComparer.CurrentCultureIgnoreCase),
        ];

        return Picker.OpenAsync(new ModPickerRequest(
            Text.Format(nameof(Strings.CharacterEditor_Learn_Heading), editor.Name.Trim().Length > 0 ? editor.Name.Trim() : Text[nameof(Strings.CharacterEditor_Learn_ThisCharacter)]),
            Text[nameof(Strings.CharacterEditor_Learn_Body)],
            Text[nameof(Strings.CharacterEditor_Learn_NoMods)],
            SingleChoice: true,
            _ => Text[nameof(Strings.CharacterEditor_Learn_Confirm)],
            candidates,
            picked => LearnFromAsync(editor, data, picked[0].Path),
            Text[nameof(Strings.CharacterEditor_Learn_Outside)],
            () => LearnFromOutsideAsync(editor, data)));
    }

    /// <summary>Asks for a mod folder anywhere, and learns from it.</summary>
    private Task<bool> LearnFromOutsideAsync(CharacterEditorViewModel editor, GameData data) =>
        runner.RunAsync(
            Heading,
            async ct =>
            {
                var folder = await picker
                    .PickFolderAsync(Text[nameof(Strings.CharacterEditor_Learn_PickerTitle)], cancellationToken: ct)
                    .ConfigureAwait(true);

                if (folder is { Length: > 0 })
                {
                    await LearnAsync(editor, data, folder, ct).ConfigureAwait(true);
                }
            },
            CancellationToken.None);

    /// <summary>Reads every hash out of a mod folder into the editor's list.</summary>
    private Task<bool> LearnFromAsync(CharacterEditorViewModel editor, GameData data, string folder) =>
        runner.RunAsync(Heading, ct => LearnAsync(editor, data, folder, ct), CancellationToken.None);

    private async Task LearnAsync(CharacterEditorViewModel editor, GameData data, string folder, CancellationToken cancellationToken)
    {
        var learned = await learner.LearnAsync(folder, data, default, null, cancellationToken).ConfigureAwait(true);

        if (!learned.HasHashes)
        {
            editor.HashPasteSummary = Text[nameof(Strings.CharacterEditor_Learn_Nothing)];
            return;
        }

        var added = editor.Add([.. learned.Hashes.Select(hash => hash.Entry)]);

        editor.HashPasteSummary = Text.Format(
            nameof(Strings.CharacterEditor_Learn_Found),
            Text.Hashes(added),
            Path.GetFileName(PathComparer.Normalize(folder).TrimEnd('/')));

        if (editor.IsNew && editor.Name.Trim().Length == 0)
        {
            editor.Name = learned.SuggestedName;
        }
    }
}
