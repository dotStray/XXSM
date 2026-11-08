using Xxsm.Packs.Portraits;

namespace Xxsm.Desktop.ViewModels;

/// <summary>The Character Manager: the editor panel, and the question before a custom character is deleted.</summary>
/// <remarks>Never activated: its work runs to completion rather than being cancelled with a page.</remarks>
public sealed partial class CharacterManagerViewModel(
    GameContext game,
    ICharacterEditor characters,
    IModHashLearner learner,
    IStoragePicker picker,
    IClipboardImageReader clipboard,
    ICharacterPortraitStore portraitStore,
    IPictureDownloader downloader,
    IPortraitCache portraits,
    INotificationService notifications,
    ViewModelWorkRunner runner,
    ITextCatalogue text,
    ILogger logger,
    Func<CancellationToken, Task> rescan,
    Func<CancellationToken, Task> reload,
    IModThumbnailCache thumbnails) : ViewModelBase
{
    private readonly ILogger _logger = logger.ForContext<CharacterManagerViewModel>();

    /// <summary>Where the open editor writes, when it is not the selected game's overlay.</summary>
    private ICharacterEditTarget? _target;

    private ITextCatalogue Text { get; } = text;

    /// <summary>What a failure or a recorded conflict is titled: the page it has always belonged to.</summary>
    private string Heading => Text[nameof(Strings.Characters_Heading)];

    /// <summary>The editor panel, or null when it is closed.</summary>
    [ObservableProperty]
    private CharacterEditorViewModel? _editor;

    /// <summary>Whether the editor panel is open.</summary>
    public bool IsEditorOpen => Editor is not null;

    /// <summary>Whether the editor panel is on screen; the delete question and the mod picker replace it rather than
    /// stacking.</summary>
    public bool IsEditorShowing => IsEditorOpen && !IsDeleting && !IsPicking;

    /// <summary>The mods <em>Learn from a mod…</em> chooses from, in the editor's place.</summary>
    public ModPickerViewModel Picker => _modPicker ??= CreatePicker();

    private ModPickerViewModel? _modPicker;

    /// <summary>Whether the mod picker is showing.</summary>
    public bool IsPicking => _modPicker?.IsOpen == true;

    private ModPickerViewModel CreatePicker()
    {
        var created = new ModPickerViewModel(Text, thumbnails);
        created.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ModPickerViewModel.IsOpen))
            {
                OnPropertiesChanged(nameof(IsPicking), nameof(IsEditorShowing));
            }
        };

        return created;
    }

    /// <summary>What the delete panel is asking about, or null when it is closed.</summary>
    [ObservableProperty]
    private CharacterDeleteViewModel? _deleting;

    /// <summary>Whether the delete panel is showing.</summary>
    public bool IsDeleting => Deleting is not null;

    /// <summary>Whether the editor or the delete question is on screen.</summary>
    public bool IsOpen => IsEditorOpen || IsDeleting;

    /// <summary>Whether the open editor writes somewhere other than the selected game — a Studio draft.</summary>
    public bool IsEditingElsewhere => _target is not null;

    /// <summary>The game data the open editor reads from.</summary>
    private GameData? Data => _target?.Data ?? game.Data;

    /// <summary>Opens the editor for a new character. Only a name is required.</summary>
    [RelayCommand]
    private void NewCharacter() =>
        OpenEditor(null, new CharacterEditorViewModel(Text, game.Data, suggestedName: null, portraits, _logger));

    /// <summary>Opens the editor for a new character with its name already typed in.</summary>
    /// <param name="suggestedName">The name to start from — a tag the import did not know.</param>
    public void NewCharacter(string suggestedName) =>
        OpenEditor(null, new CharacterEditorViewModel(Text, game.Data, suggestedName, portraits, _logger));

    /// <summary>Opens the editor for an existing character. On the tile's context menu.</summary>
    [RelayCommand]
    private void EditCharacter(CharacterTileViewModel? tile)
    {
        if (tile?.Variant is { } variant)
        {
            Edit(variant);
        }
    }

    /// <summary>Opens the editor for a character or one of its skins, from the detail view's menu.</summary>
    /// <param name="variant">The character or skin to edit.</param>
    public void Edit(MergedVariant variant)
    {
        ArgumentNullException.ThrowIfNull(variant);

        var editor = new CharacterEditorViewModel(Text, game.Data, variant, portraits, _logger);
        OpenEditor(null, editor);
        Track(editor.LoadPortraitAsync());
    }

    /// <summary>Opens the editor on a character in a Pack Studio draft; saving writes there, not to the game.</summary>
    /// <param name="target">Where the character is read from and written to.</param>
    /// <param name="internalName">The character.</param>
    /// <exception cref="Xxsm.Core.ModOperationException">The target has no such character.</exception>
    public void Edit(ICharacterEditTarget target, string internalName)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(internalName);

        var variant = target.Data.Variants.FirstOrDefault(v =>
                          string.Equals(v.InternalName, internalName, StringComparison.OrdinalIgnoreCase))
                      ?? throw new Xxsm.Core.ModOperationException(
                          $"'{internalName}' cannot be opened in the Character Manager until its internal name is fixed.");

        var editor = new CharacterEditorViewModel(Text, target.Data, variant, portraits, _logger);
        OpenEditor(target, editor);
        Track(editor.LoadPortraitAsync());
    }

    /// <summary>Opens the editor for a new character in a Pack Studio draft, with <em>More</em> showing.</summary>
    /// <param name="target">Where the character is written, and what its outfit choices come from.</param>
    /// <param name="suggestedName">The name typed so far, or empty.</param>
    public void NewCharacter(ICharacterEditTarget target, string suggestedName)
    {
        ArgumentNullException.ThrowIfNull(target);

        OpenEditor(target, new CharacterEditorViewModel(Text, target.Data, suggestedName, portraits, _logger)
        {
            IsExpanded = true,
        });
    }

    private void OpenEditor(ICharacterEditTarget? target, CharacterEditorViewModel editor)
    {
        _target = target;
        Editor = editor;
        OnPropertyChanged(nameof(IsEditingElsewhere));
    }

    /// <summary>Closes the editor and the delete question without saving, as the page under it leaves.</summary>
    public void Close() => Editor = null;

    /// <summary>Closes the editor without saving.</summary>
    [RelayCommand]
    private void CancelEdit() => Editor = null;

    /// <summary>Writes whatever the editor holds, then reloads the grid.</summary>
    [RelayCommand]
    private Task SaveEditAsync()
    {
        if (Editor is not { CanSave: true } editor)
        {
            return Task.CompletedTask;
        }

        if (_target is { } target)
        {
            return runner.RunAsync(
                Heading,
                async ct =>
                {
                    var saved = await target.SaveAsync(editor, ct).ConfigureAwait(true);

                    // Only the editor that was saved is closed: one opened since stays.
                    if (ReferenceEquals(Editor, editor))
                    {
                        Editor = null;
                    }

                    foreach (var note in saved.Distinct(StringComparer.Ordinal))
                    {
                        notifications.Add(NotificationSeverity.Information, Heading, note);
                    }
                },
                CancellationToken.None);
        }

        if (game.Data is not { } data)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                var notes = new List<string>();

                // A picture given in the editor is copied in only now, so a cancel leaves nothing.
                if (editor.PendingPortrait is { } picture)
                {
                    editor.MarkPortraitStored(
                        await portraitStore.StoreAsync(data.GameId, picture, ct).ConfigureAwait(true));
                }

                if (editor.IsNew)
                {
                    var created = await characters.CreateAsync(data, editor.ToNewCharacter(), ct)
                        .ConfigureAwait(true);

                    notes.AddRange(created.Diagnostics.Select(diagnostic => diagnostic.Message));
                }
                else
                {
                    var edit = editor.ToEdit();

                    if (!edit.IsEmpty)
                    {
                        var edited = await characters
                            .EditAsync(data, editor.Existing!.InternalName, edit, ct).ConfigureAwait(true);

                        notes.AddRange(edited.Diagnostics.Select(diagnostic => diagnostic.Message));
                    }

                    // The editor's list is the whole truth: a hash taken out of it is taken out of the variant too.
                    if (editor.RemovedHashes() is { Count: > 0 } removed)
                    {
                        await characters
                            .RemoveHashesAsync(data, editor.Existing!.InternalName, removed, ct)
                            .ConfigureAwait(true);
                    }

                    if (editor.AddedHashes() is { Count: > 0 } added)
                    {
                        var result = await characters
                            .AddHashesAsync(data, editor.Existing!.InternalName, added, ct).ConfigureAwait(true);

                        notes.AddRange(result.Diagnostics.Select(diagnostic => diagnostic.Message));
                    }
                }

                Editor = null;
                await reload(ct).ConfigureAwait(true);

                foreach (var note in notes.Distinct(StringComparer.Ordinal))
                {
                    notifications.Add(NotificationSeverity.Information, Heading, note);
                }
            },
            CancellationToken.None);
    }

    /// <summary>The character's hashes as text, the same editor Studio's table opens.</summary>
    public HashListEditorViewModel HashList { get; } = new HashListEditorViewModel(text);

    partial void OnEditorChanged(CharacterEditorViewModel? value)
    {
        _modPicker?.Cancel();

        OnPropertiesChanged(nameof(IsEditorOpen), nameof(IsEditorShowing), nameof(IsOpen));

        if (value is null)
        {
            Deleting = null;
            _target = null;
            OnPropertyChanged(nameof(IsEditingElsewhere));
        }
    }

    partial void OnEditorChanged(CharacterEditorViewModel? oldValue, CharacterEditorViewModel? newValue) =>
        oldValue?.Dispose();
}
