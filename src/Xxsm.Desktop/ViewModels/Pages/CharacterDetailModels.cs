namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>How the mod grid's rows are narrowed, beyond the skin filter.</summary>
public enum ModStatusFilter
{
    /// <summary>Every mod. The default.</summary>
    All = 0,

    /// <summary>Only what 3DMigoto will load.</summary>
    Enabled,

    /// <summary>Only what will not.</summary>
    Disabled,
}

/// <summary>What the mod grid's rows are ordered by.</summary>
public enum ModSortMode
{
    /// <summary>The name shown in the grid. The default.</summary>
    Name = 0,

    /// <summary>Whether 3DMigoto will load the mod.</summary>
    Status,

    /// <summary>Who made the mod, when its metadata says.</summary>
    Author,

    /// <summary>When the user got the mod, from its own metadata; mods without one sort last either way.</summary>
    DateAdded,

    /// <summary>When the mod folder's contents last changed, from the filesystem.</summary>
    DateModified,
}

/// <summary>One tab of the skin selector, or the "All" entry, with a portrait or an initial.</summary>
public sealed partial class SkinFilterViewModel : ObservableObject
{
    /// <summary>Creates a tab.</summary>
    /// <param name="internalName">The skin's id, or null for the "All" entry.</param>
    /// <param name="displayName">The tab's label.</param>
    public SkinFilterViewModel(string? internalName, string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);

        InternalName = internalName;
        DisplayName = displayName;
        Initial = displayName[..1].ToUpper(System.Globalization.CultureInfo.CurrentCulture);
    }

    /// <summary>The skin's id, or null for "All".</summary>
    public string? InternalName { get; }

    /// <summary>The tab's label.</summary>
    public string DisplayName { get; }

    /// <summary>The stand-in shown until the portrait decodes, and for a skin with none.</summary>
    public string Initial { get; }

    /// <summary>Whether this is the "All" entry rather than a real skin.</summary>
    public bool IsAll => InternalName is null;

    /// <summary>The decoded portrait, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortrait))]
    private Bitmap? _portrait;

    /// <summary>Whether <see cref="Portrait"/> has a bitmap to show.</summary>
    public bool HasPortrait => Portrait is not null;
}

