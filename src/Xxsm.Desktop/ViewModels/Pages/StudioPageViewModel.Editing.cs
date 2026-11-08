namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <summary>Opens one character of the draft in the Character Manager; saving is one Undo step.</summary>
    /// <param name="row">The character.</param>
    [RelayCommand]
    public void EditCharacter(StudioCharacterRowViewModel? row)
    {
        if (Session is not { } session || row is null)
        {
            return;
        }

        try
        {
            _manager.Edit(new DraftCharacterTarget(this, session), row.InternalName);
        }
        catch (ModOperationException ex)
        {
            Refuse(ex.Message);
        }
    }

    /// <summary>Opens the first selected character in the Character Manager.</summary>
    [RelayCommand]
    public void EditSelected() => EditCharacter(SelectedRows.Count > 0 ? SelectedRows[0] : null);

    /// <summary>Turns <em>Select</em> off again.</summary>
    [RelayCommand]
    public void EndSelectMode() => IsSelectMode = false;

    // Table commands

    /// <summary>Steps back one change.</summary>
    [RelayCommand]
    public void Undo() => Session?.Undo();

    /// <summary>Steps forward one undone change.</summary>
    [RelayCommand]
    public void Redo() => Session?.Redo();

    /// <summary>Tells the page which rows the table has selected.</summary>
    public void UpdateSelection(IReadOnlyList<StudioCharacterRowViewModel> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        // Rebuilding empties the table, which reports nothing selected.
        if (_rebuilding)
        {
            return;
        }

        _selected.Clear();
        _selected.UnionWith(rows.Select(r => r.InternalName));
        ApplySelection();
    }

    /// <summary>Remembers the choice; the box is the only thing that changes it.</summary>
    partial void OnIsFastAddChanged(bool value)
    {
        if (_loadingFastAdd)
        {
            return;
        }

        // Runs to the end whether or not the page stays on screen: it is one small write.
        Track(_runner.RunAsync(
            Heading,
            ct => _settings.UpdateAsync(settings => settings with { StudioAddOpensEditor = !value }, ct),
            CancellationToken.None));
    }

    /// <summary>Adds a character with the typed name, or opens the Character Manager on it with Fast add off.</summary>
    [RelayCommand]
    public void AddCharacter()
    {
        var name = NewCharacterName.Trim();

        if (!IsFastAdd)
        {
            if (Session is { } session)
            {
                _manager.NewCharacter(new DraftCharacterTarget(this, session), name);
            }

            return;
        }

        if (name.Length == 0)
        {
            return;
        }

        string? added = null;

        Edit(draft =>
        {
            var result = DraftEdits.AddCharacter(draft, new NewCharacter { DisplayName = name });
            added = result.InternalName;
            return result.Draft;
        });

        if (added is not null)
        {
            NewCharacterName = string.Empty;
            Select(added);
        }
    }

    /// <summary>Sets <see cref="BulkAttribute"/> to <see cref="BulkAttributeValue"/> on the selection.</summary>
    [RelayCommand]
    public void SetAttribute()
    {
        var names = SelectedNames();
        var value = BulkAttributeValue;

        if (names.Count == 0 || BulkAttribute?.Id is not { } attribute)
        {
            return;
        }

        Edit(draft => DraftEdits.SetAttribute(draft, names, attribute, DraftEdits.ParseAttributeValue(draft, attribute, value)));
    }

    /// <summary>Clears <see cref="BulkAttribute"/> on the selection.</summary>
    [RelayCommand]
    public void ClearAttribute()
    {
        var names = SelectedNames();

        if (names.Count == 0 || BulkAttribute?.Id is not { } attribute)
        {
            return;
        }

        Edit(draft => DraftEdits.SetAttribute(draft, names, attribute, null));
    }

    /// <summary>Makes the selection outfits of <see cref="BulkBase"/>.</summary>
    [RelayCommand]
    public void LinkSelected()
    {
        var names = SelectedNames();

        if (names.Count > 0 && !string.IsNullOrWhiteSpace(BulkBase))
        {
            var baseId = BulkBase;
            EditWithNotes(draft => DraftEdits.SetBase(draft, names, baseId));
        }
    }

    /// <summary>Makes the selection characters in their own right — the fix for a wrong guessed link.</summary>
    [RelayCommand]
    public void UnlinkSelected()
    {
        var names = SelectedNames();

        if (names.Count > 0)
        {
            EditWithNotes(draft => DraftEdits.SetBase(draft, names, null));
        }
    }

    /// <summary>Adds an alias to each selected character: prefix, its name, suffix.</summary>
    [RelayCommand]
    public void AddAlias()
    {
        var names = SelectedNames();
        var prefix = AliasPrefix;
        var suffix = AliasSuffix;

        if (names.Count > 0)
        {
            Edit(draft => DraftEdits.AddAlias(draft, names, prefix, suffix));
        }
    }

    /// <summary>Deletes the selection. Undo brings it back.</summary>
    [RelayCommand]
    public void DeleteSelected()
    {
        var names = SelectedNames();

        if (names.Count > 0)
        {
            EditWithNotes(draft => DraftEdits.DeleteCharacters(draft, names));
        }
    }

    partial void OnBulkAttributeChanged(StudioAttributeColumn? oldValue, StudioAttributeColumn? newValue)
    {
        if (!_isReplacingAttributeChoices)
        {
            OnBulkAttributeChosen(oldValue, newValue);
        }
    }

    /// <summary>Choosing another attribute empties the value; the same one found after an edit keeps it.</summary>
    private void OnBulkAttributeChosen(StudioAttributeColumn? oldValue, StudioAttributeColumn? newValue)
    {
        if (!string.Equals(oldValue?.Id, newValue?.Id, StringComparison.OrdinalIgnoreCase))
        {
            BulkAttributeValue = string.Empty;
        }

        if (!(oldValue?.Suggestions ?? []).SequenceEqual(newValue?.Suggestions ?? [], StringComparer.Ordinal))
        {
            OnPropertiesChanged(nameof(BulkValueChoices), nameof(HasBulkValueChoices));
        }
    }

    private List<string> SelectedNames() => [.. SelectedRows.Select(r => r.InternalName)];

    private void Select(string internalName)
    {
        _selected.Clear();
        _selected.Add(internalName);
        ApplySelection();
    }

    private bool Edit(Func<PackDraft, PackDraft> change)
    {
        if (Session is not { } session)
        {
            return false;
        }

        try
        {
            session.Apply(change(session.Current));
            return true;
        }
        catch (ModOperationException ex)
        {
            // A refused inline edit: putting the rows back shows what the draft still says.
            Refuse(ex.Message);
            return false;
        }
    }

    private void EditWithNotes(Func<PackDraft, DraftChange> change)
    {
        IReadOnlyList<string> notes = [];

        Edit(draft =>
        {
            var result = change(draft);
            notes = result.Notes;
            return result.Draft;
        });

        foreach (var note in notes)
        {
            _notifications.Add(NotificationSeverity.Information, DraftTitle, note);
        }
    }

    // The table's cells

    /// <inheritdoc />
    public void EditName(StudioCharacterRowViewModel row, string text)
    {
        ArgumentNullException.ThrowIfNull(row);

        EditWithNotes(draft => DraftEdits.EditCharacter(
            draft, row.InternalName, new CharacterEdit { DisplayName = EditField<string>.To(text ?? string.Empty) }));
    }

    /// <inheritdoc />
    public void EditInternalName(StudioCharacterRowViewModel row, string text)
    {
        ArgumentNullException.ThrowIfNull(row);

        var from = row.InternalName;
        var to = (text ?? string.Empty).Trim();

        if (to.Length == 0)
        {
            Refuse(Text[nameof(Strings.Studio_Cell_IdBlank)]);
            return;
        }

        if (!Edit(draft => DraftEdits.RenameCharacter(draft, from, to)))
        {
            return;
        }

        // The selection is kept by id, so a renamed row stays selected.
        if (_selected.Remove(from))
        {
            _selected.Add(to);
            ApplySelection();
        }
    }

    /// <inheritdoc />
    public void EditAliases(StudioCharacterRowViewModel row, string text)
    {
        ArgumentNullException.ThrowIfNull(row);

        IReadOnlyList<string> aliases = (text ?? string.Empty)
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        EditWithNotes(draft => DraftEdits.EditCharacter(
            draft, row.InternalName, new CharacterEdit { Aliases = EditField<IReadOnlyList<string>>.To(aliases) }));
    }

    /// <inheritdoc />
    public void EditOutfitOf(StudioCharacterRowViewModel row, string text)
    {
        ArgumentNullException.ThrowIfNull(row);

        var typed = (text ?? string.Empty).Trim();

        if (string.Equals(typed, row.OutfitOf, StringComparison.Ordinal))
        {
            return;
        }

        string? baseId = null;

        if (typed.Length > 0)
        {
            baseId = FindOutfitChoice(typed);

            if (baseId is null)
            {
                Refuse(Text.Format(nameof(Strings.Studio_Cell_NoSuchCharacter), typed));
                return;
            }
        }

        EditWithNotes(draft => DraftEdits.SetBase(draft, [row.InternalName], baseId));
    }

    /// <inheritdoc />
    public void EditAttribute(StudioCharacterRowViewModel row, string attributeId, string text)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentException.ThrowIfNullOrWhiteSpace(attributeId);

        if (string.Equals((text ?? string.Empty).Trim(), row.AttributeText(attributeId), StringComparison.Ordinal))
        {
            return;
        }

        Edit(draft => DraftEdits.SetAttribute(
            draft, [row.InternalName], attributeId, DraftEdits.ParseAttributeValue(draft, attributeId, text)));
    }

    private string? FindOutfitChoice(string typed)
    {
        var choices = OutfitChoices;

        return (choices.FirstOrDefault(c => string.Equals(c.Label, typed, StringComparison.OrdinalIgnoreCase))
                ?? choices.FirstOrDefault(c => string.Equals(c.InternalName, typed, StringComparison.OrdinalIgnoreCase))
                ?? SingleByName(choices, typed))?.InternalName;

        StudioOutfitChoice? SingleByName(IReadOnlyList<StudioOutfitChoice> all, string name)
        {
            if (Session is not { } session)
            {
                return null;
            }

            var named = session.Current.Variants
                .Where(v => string.Equals(v.DisplayName, name, StringComparison.OrdinalIgnoreCase))
                .Take(2)
                .ToList();

            return named.Count == 1
                ? all.FirstOrDefault(c => string.Equals(c.InternalName, named[0].InternalName, StringComparison.OrdinalIgnoreCase))
                : null;
        }
    }

    /// <summary>Says why a cell was not changed, and puts the table back to what the draft says.</summary>
    private void Refuse(string reason)
    {
        _notifications.Add(NotificationSeverity.Error, Text[nameof(Strings.Studio_Edit_Failed)], reason);
        Rebuild();
    }

    /// <summary>The open draft as somewhere the Character Manager writes, each save one Undo step.</summary>
    private sealed class DraftCharacterTarget(StudioPageViewModel page, StudioDraftSession session) : ICharacterEditTarget
    {
        public GameData Data { get; } = page._trial.ToGameData(session.Current);

        public IReadOnlySet<string> IgnoredHashes =>
            (session.Current.Hashes.IgnoredHashes ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

        public bool StopIgnoring(string hash) => page.StopIgnoring(hash);

        public async Task<IReadOnlyList<string>> SaveAsync(CharacterEditorViewModel editor, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(editor);

            if (!ReferenceEquals(page.Session, session))
            {
                throw new ModOperationException(page.Text[nameof(Strings.Studio_Manager_DraftClosed)]);
            }

            if (editor.Existing is not { } existing)
            {
                await CreateAsync(editor, cancellationToken).ConfigureAwait(true);
                return [];
            }

            var id = existing.InternalName;

            if (editor.PendingPortrait is { } picture)
            {
                editor.MarkPortraitStored(
                    await page._store.StoreImageAsync(session.Current.GameId, id, picture, cancellationToken).ConfigureAwait(true));
            }

            var draft = session.Current;
            var notes = new List<string>();
            var edit = editor.ToEdit();

            if (!edit.IsEmpty)
            {
                var edited = DraftEdits.EditCharacter(draft, id, edit);
                draft = edited.Draft;
                notes.AddRange(edited.Notes);
            }

            if (editor.RemovedHashes() is { Count: > 0 } removed)
            {
                draft = DraftEdits.RemoveHashes(draft, id, removed).Draft;
            }

            if (editor.AddedHashes() is { Count: > 0 } added)
            {
                draft = DraftEdits.AddHashes(draft, id, added).Draft;
            }

            session.Apply(draft);
            return notes;
        }

        /// <summary>A new character from the editor as one Undo step: added, then given its stored picture.</summary>
        private async Task CreateAsync(CharacterEditorViewModel editor, CancellationToken cancellationToken)
        {
            var added = DraftEdits.AddCharacter(session.Current, editor.ToNewCharacter() with { Image = null });
            var draft = added.Draft;

            if (editor.PendingPortrait is { } picture)
            {
                editor.MarkPortraitStored(await page._store
                    .StoreImageAsync(session.Current.GameId, added.InternalName, picture, cancellationToken)
                    .ConfigureAwait(true));
            }

            if (editor.ImagePath is { Length: > 0 } image)
            {
                draft = DraftEdits.EditCharacter(draft, added.InternalName, new CharacterEdit { Image = EditField<string>.To(image) }).Draft;
            }

            session.Apply(draft);
            page.NewCharacterName = string.Empty;
            page.Select(added.InternalName);
        }
    }
}
