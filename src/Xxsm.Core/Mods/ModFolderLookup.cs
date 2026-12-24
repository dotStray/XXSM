namespace Xxsm.Core.Mods;

/// <summary>Finds a remembered mod after a switch, without following a move or a rename.</summary>
public static class ModFolderLookup
{
    /// <summary>Returns the current sibling spelling, or null for a missing, replaced or ambiguous mod. Without an ID only the recorded path is eligible.</summary>
    public static async Task<string?> FindAsync(
        string folder, string? id, Func<string, CancellationToken, Task<ModConfig?>> read,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(id))
        {
            return Directory.Exists(folder) ? folder : null;
        }

        return await FindMatchingAsync(folder, async path =>
            string.Equals((await read(path, cancellationToken).ConfigureAwait(false))?.Id, id, StringComparison.Ordinal),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the recorded folder first, then accepts only one matching sibling with the same switch name.</summary>
    public static async Task<string?> FindMatchingAsync(
        string folder, Func<string, Task<bool>> matches, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (Directory.Exists(folder) && await matches(folder).ConfigureAwait(false))
        {
            return folder;
        }

        var parent = Path.GetDirectoryName(folder);
        if (!Directory.Exists(parent))
        {
            return null;
        }

        var name = ModsFolderLayout.StripDisabledPrefix(Path.GetFileName(folder));
        string? found = null;
        try
        {
            foreach (var candidate in Directory.EnumerateDirectories(parent))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var bare = ModsFolderLayout.StripDisabledPrefix(Path.GetFileName(candidate));
                if (!PathComparer.AreNamesEqual(name, bare) || !await matches(candidate).ConfigureAwait(false))
                {
                    continue;
                }

                if (found is not null)
                {
                    return null;
                }

                found = candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not look for '{PathDisplay.Show(folder)}': {ex.Message}", folder, ex);
        }

        return found;
    }
}
