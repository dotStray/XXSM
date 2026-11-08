namespace Xxsm.Desktop.ViewModels;

/// <summary>The Character Manager's panel for creating or editing a character; only the name is required.</summary>
public sealed partial class CharacterEditorViewModel : ObservableState, IDisposable
{
    /// <summary>Twice the editor picture's 132px, for a sharp picture on a high-density screen.</summary>
    private const int DecodeWidthPixels = 264;

    private readonly ITextCatalogue _text;
    private readonly MergedVariant? _existing;
    private readonly GameData? _data;
    private readonly IPortraitCache? _portraits;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _loadCts = new();

    private IBitmapLease? _portraitHandle;
    private Bitmap? _ownedBitmap;
    private bool _disposed;

    /// <summary>Creates the editor for a new character.</summary>
    /// <param name="text">The interface's wording.</param>
    /// <param name="data">The merged game data, for the characters that may be a base.</param>
    /// <param name="suggestedName">A name to start with, from a mod folder, or null.</param>
    /// <param name="portraits">Decodes a character's existing portrait, or null to show none.</param>
    /// <param name="logger">Where a picture that would not decode is logged in full.</param>
    public CharacterEditorViewModel(
        ITextCatalogue text,
        GameData? data,
        string? suggestedName = null,
        IPortraitCache? portraits = null,
        ILogger? logger = null)
        : this(text, data, existing: null, portraits, logger)
    {
        Name = suggestedName ?? string.Empty;
    }

    /// <summary>Creates the editor for an existing character.</summary>
    /// <param name="text">The interface's wording.</param>
    /// <param name="data">The merged game data, for the characters that may be a base.</param>
    /// <param name="existing">The variant to edit, or null to create one.</param>
    /// <param name="portraits">Decodes the character's existing portrait, or null to show none.</param>
    /// <param name="logger">Where a picture that would not decode is logged in full.</param>
    public CharacterEditorViewModel(
        ITextCatalogue text,
        GameData? data,
        MergedVariant? existing,
        IPortraitCache? portraits = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        _text = text;
        _existing = existing;
        _data = data;
        _portraits = portraits;
        _logger = (logger ?? Serilog.Core.Logger.None).ForContext<CharacterEditorViewModel>();

        CollectionItems.Append(BaseCharacterChoices, (data?.VisibleVariants ?? [])
                 .Where(variant => existing is null
                                   || !string.Equals(
                                       variant.InternalName, existing.InternalName, StringComparison.OrdinalIgnoreCase))
                 .OrderBy(variant => variant.DisplayName, StringComparer.CurrentCultureIgnoreCase), choice => new CharacterChoiceViewModel(choice.InternalName, choice.DisplayName));

        if (existing is null)
        {
            _name = string.Empty;
            _internalName = string.Empty;
            _modFilesName = string.Empty;
            _aliases = string.Empty;
            _notes = string.Empty;
            return;
        }

        _name = existing.DisplayName;
        _internalName = existing.InternalName;
        _modFilesName = existing.ModFilesName;
        _aliases = string.Join(", ", existing.Aliases);
        _notes = existing.Notes ?? string.Empty;
        _imagePath = existing.Image;
        _hidden = existing.Hidden;

        _selectedBaseCharacter = existing.BaseCharacterId is { Length: > 0 } baseId
            ? BaseCharacterChoices.FirstOrDefault(choice =>
                string.Equals(choice.InternalName, baseId, StringComparison.OrdinalIgnoreCase))
            : null;

        CollectionItems.Append(
            Hashes,
            existing.Hashes.OrderBy(hash => hash.Kind).ThenBy(hash => hash.Hash, StringComparer.Ordinal),
            hash => new HashRowViewModel(hash.Hash, hash.Kind));
    }

    /// <summary>Whether this is creating a character rather than editing one.</summary>
    public bool IsNew => _existing is null;

    /// <summary>The variant being edited, or null while creating one.</summary>
    public MergedVariant? Existing => _existing;

    /// <summary>The panel's title.</summary>
    public string Heading => IsNew
        ? _text[nameof(Strings.CharacterEditor_New_Heading)]
        : _text.Format(nameof(Strings.CharacterEditor_Edit_Heading), _existing!.DisplayName);

    /// <summary>The label on the save button.</summary>
    public string SaveText => IsNew
        ? _text[nameof(Strings.CharacterEditor_Create)]
        : _text[nameof(Strings.CharacterEditor_Save)];

    /// <summary>The name the user typed. The only thing that is required.</summary>
    [ObservableProperty]
    private string _name;

    /// <summary>The id, prefilled from the name while it is being created and untouched.</summary>
    [ObservableProperty]
    private string _internalName;

    /// <summary>The Mods sub-folder name.</summary>
    [ObservableProperty]
    private string _modFilesName;

    /// <summary>The aliases the sorter accepts, comma-separated.</summary>
    [ObservableProperty]
    private string _aliases;

    /// <summary>Free-text notes.</summary>
    [ObservableProperty]
    private string _notes;

    /// <summary>The portrait, or null for the initials tile.</summary>
    [ObservableProperty]
    private string? _imagePath;

    /// <summary>The picture in the editor: the character's own, or one just given; null for none or not yet.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortrait))]
    private Bitmap? _portrait;

    /// <summary>Whether there is a picture to show.</summary>
    public bool HasPortrait => Portrait is not null;

    /// <summary>A picture given here and not yet stored; copied in on save, so cancelling leaves nothing.</summary>
    public PreviewImageSource? PendingPortrait { get; private set; }

    /// <summary>Why the last picture offered could not be used, or null.</summary>
    [ObservableProperty]
    private string? _portraitError;

    /// <summary>Whether there is a portrait to remove, saved or not yet saved.</summary>
    public bool CanRemovePortrait => ImagePath is not null || PendingPortrait is not null;

    /// <summary>Completes once the most recent picture has decoded, or been refused.</summary>
    public Task PictureReady { get; private set; } = Task.CompletedTask;

    /// <summary>Whether the character is hidden from the grid.</summary>
    [ObservableProperty]
    private bool _hidden;

    /// <summary>The character this is an outfit of, or null for a base character.</summary>
    [ObservableProperty]
    private CharacterChoiceViewModel? _selectedBaseCharacter;

    /// <summary>Whether the optional fields are showing.</summary>
    [ObservableProperty]
    private bool _isExpanded;

    /// <summary>The field the view should put the caret in once showing, or null; the view clears it.</summary>
    [ObservableProperty]
    private string? _focusField;

    /// <summary>Asks for a field to be focused, opening the optional fields when it is one of them.</summary>
    /// <param name="field">The field: a display name, internal name or Mods folder name.</param>
    public void RequestFocus(string field)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);

        if (field != Xxsm.Packs.Loading.PackDiagnosticFields.DisplayName)
        {
            IsExpanded = true;
        }

        FocusField = field;
    }

    /// <summary>Free text the user has pasted hashes into.</summary>
    /// <remarks>Not named <c>HashPaste</c> on purpose: that would silently shadow the parser class here.</remarks>
    [ObservableProperty]
    private string _pastedHashes = string.Empty;

    /// <summary>What the parser made of <see cref="PastedHashes"/>, or null before it was read.</summary>
    [ObservableProperty]
    private string? _hashPasteSummary;

    /// <summary>Whether the editor has anything to complain about, and what.</summary>
    [ObservableProperty]
    private string? _notice;

    /// <summary>The characters that could be this one's base.</summary>
    public ObservableCollection<CharacterChoiceViewModel> BaseCharacterChoices { get; } = [];

    /// <summary>The hashes the character will have when saved.</summary>
    public ObservableCollection<HashRowViewModel> Hashes { get; } = [];

    /// <summary>Whether there are any hashes to show.</summary>
    public bool HasHashes => Hashes.Count > 0;

    /// <summary>The line under the hash list — a count, or that there are none.</summary>
    public string HashesText => Hashes.Count == 0
        ? _text[nameof(Strings.CharacterEditor_Hashes_None)]
        : _text.Format(nameof(Strings.CharacterEditor_Hashes_Count), _text.Hashes(Hashes.Count));

    /// <summary>Whether the character can be deleted, which only a custom one can.</summary>
    public bool CanDelete => _existing is { Origin: VariantOrigin.Custom };

    /// <summary>Whether there is anything to reset, which there is once the user has edited it.</summary>
    public bool CanReset => _existing is { Origin: VariantOrigin.Modified };

    /// <summary>Whether the character is locked against pack updates, so unlocking is offered.</summary>
    public bool CanUnlock => _existing is { Origin: VariantOrigin.Modified, IsLocked: true };

    /// <summary>Whether the name box holds something that can be saved.</summary>
    public bool CanSave => Name.Trim().Length > 0;

    /// <summary>The id that would be used, derived from the name when the box is empty.</summary>
    public string EffectiveInternalName => InternalName.Trim() is { Length: > 0 } typed
        ? typed
        : CharacterNames.Slugify(Name);

    /// <summary>The folder mods will be filed under, for the line beneath the name box.</summary>
    public string FolderText => _text.Format(
        nameof(Strings.CharacterEditor_Folder),
        ModFilesName.Trim() is { Length: > 0 } typed ? typed : EffectiveInternalName);

    /// <summary>Whether there is a folder name worth showing under the name box, not the empty fallback.</summary>
    public bool HasFolderText => Name.Trim().Length > 0 || ModFilesName.Trim().Length > 0;

    /// <summary>Releases the picture the editor is showing.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _loadCts.Cancel();
        _loadCts.Dispose();
        ReleasePortrait();
    }

    /// <summary>Detaches the character from the family it is an outfit of.</summary>
    [RelayCommand]
    private void ClearBaseCharacter() => SelectedBaseCharacter = null;

    /// <summary>What creating this character asks for.</summary>
    public NewCharacter ToNewCharacter() => new()
    {
        DisplayName = Name.Trim(),
        InternalName = InternalName.Trim() is { Length: > 0 } typed ? typed : null,
        BaseCharacterId = SelectedBaseCharacter?.InternalName,
        ModFilesName = ModFilesName.Trim() is { Length: > 0 } folder ? folder : null,
        Image = ImagePath,
        Aliases = SplitAliases(),
        Notes = Notes.Trim() is { Length: > 0 } notes ? notes : null,
        Hidden = Hidden,
        Hashes = HashEntries(),
    };

    /// <summary>Only the fields that differ from the variant now, since each named field becomes an override.</summary>
    /// <returns>The edit. Empty when nothing was changed.</returns>
    public CharacterEdit ToEdit()
    {
        if (_existing is null)
        {
            return new CharacterEdit();
        }

        var aliases = SplitAliases();

        return new CharacterEdit
        {
            DisplayName = Changed(Name.Trim(), _existing.DisplayName)
                ? EditField<string>.To(Name.Trim())
                : EditField<string>.Unchanged,

            ModFilesName = Changed(ModFilesName.Trim(), _existing.ModFilesName)
                ? EditField<string>.To(ModFilesName.Trim())
                : EditField<string>.Unchanged,

            Notes = Changed(Notes.Trim(), _existing.Notes ?? string.Empty)
                ? EditField<string>.To(Notes.Trim() is { Length: > 0 } notes ? notes : null)
                : EditField<string>.Unchanged,

            Image = Changed(ImagePath ?? string.Empty, _existing.Image ?? string.Empty)
                ? EditField<string>.To(ImagePath)
                : EditField<string>.Unchanged,

            BaseCharacterId = Changed(
                SelectedBaseCharacter?.InternalName ?? string.Empty, _existing.BaseCharacterId ?? string.Empty)
                ? EditField<string>.To(SelectedBaseCharacter?.InternalName)
                : EditField<string>.Unchanged,

            Aliases = aliases.SequenceEqual(_existing.Aliases, StringComparer.Ordinal)
                ? EditField<IReadOnlyList<string>>.Unchanged
                : EditField<IReadOnlyList<string>>.To(aliases),

            Hidden = Hidden == _existing.Hidden
                ? EditField<bool>.Unchanged
                : EditField<bool>.To(Hidden),
        };
    }

    private static bool Same(PackHashEntry left, PackHashEntry right) =>
        string.Equals(left.Hash, right.Hash, StringComparison.OrdinalIgnoreCase) && left.Kind == right.Kind;

    private static bool Changed(string typed, string current) => !string.Equals(typed, current, StringComparison.Ordinal);

    private IReadOnlyList<string> SplitAliases() =>
    [
        .. Aliases
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase),
    ];

    partial void OnNameChanged(string value)
    {
        OnPropertiesChanged(nameof(CanSave), nameof(EffectiveInternalName), nameof(FolderText), nameof(HasFolderText));
        Notice = null;
    }

    partial void OnInternalNameChanged(string value)
    => OnPropertiesChanged(nameof(EffectiveInternalName), nameof(FolderText));

    partial void OnModFilesNameChanged(string value) => OnPropertiesChanged(nameof(FolderText), nameof(HasFolderText));
}
