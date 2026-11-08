namespace Xxsm.Desktop.ViewModels;

/// <summary>One line of the new version's INI that becomes the user's value.</summary>
/// <param name="Name">The INI, section and line: <c>mod.ini [KeyHat] key</c>.</param>
/// <param name="From">The new version's own value.</param>
/// <param name="To">The user's value, which it becomes.</param>
public sealed record ModUpdateIniLine(string Name, string From, string To);

/// <summary>One file an update changes, as the confirmation lists it.</summary>
/// <param name="change">The change.</param>
/// <param name="kindText">What happens to it, in words.</param>
public sealed class ModUpdateChangeRowViewModel(ModUpdateFileChange change, string kindText)
{
    /// <summary>Its path inside the mod.</summary>
    public string Path { get; } = change.RelativePath;

    /// <summary>Added, replaced or removed, in words.</summary>
    public string KindText { get; } = kindText;

    /// <summary>Whether it is added.</summary>
    public bool IsAdded { get; } = change.Kind == ModUpdateChangeKind.Added;

    /// <summary>Whether it is removed.</summary>
    public bool IsRemoved { get; } = change.Kind == ModUpdateChangeKind.Removed;

    /// <summary>Whether it is an .ini the user may have edited.</summary>
    public bool MayBeEdited { get; } = change.MayBeEdited;
}

