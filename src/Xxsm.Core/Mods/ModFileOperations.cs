namespace Xxsm.Core.Mods;

/// <summary>The default <see cref="IModFileOperations"/>. Every change is logged with both paths.</summary>
public sealed partial class ModFileOperations(ITrashService trash, IVolumeResolver volumes, ILogger logger) : IModFileOperations
{
    private readonly ITrashService _trash = trash;
    private readonly ILogger _logger = logger.ForContext<ModFileOperations>();

    /// <inheritdoc />
    public Task<ModOperationResult> SetEnabledAsync(
        string modFolder, bool enabled, CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(modFolder, "mod folder");
        cancellationToken.ThrowIfCancellationRequested();

        var currentName = Path.GetFileName(source);
        var parent = Path.GetDirectoryName(source)
                     ?? throw new ModOperationException(
                         $"'{PathDisplay.Show(source)}' has no parent folder, so it cannot be a mod.", source);

        var targetName = enabled
            ? ModsFolderLayout.StripDisabledPrefix(currentName)
            : ModsFolderLayout.AddDisabledPrefix(currentName);

        var kind = enabled ? ModOperationKind.Enable : ModOperationKind.Disable;

        if (string.Equals(currentName, targetName, StringComparison.Ordinal))
        {
            return Task.FromResult(new ModOperationResult
            {
                Kind = kind,
                FromPath = source,
                ToPath = source,
                Changed = false,
                Method = ModMoveMethod.None,
            });
        }

        var target = PathComparer.Normalize(Path.Combine(parent, targetName));

        // Refused, not numbered: X beside DISABLED_X is two mods.
        if (Directory.Exists(target) || File.Exists(target))
        {
            throw new ModOperationException(
                $"Cannot {(enabled ? "enable" : "disable")} '{currentName}': " +
                $"'{targetName}' already exists in '{PathDisplay.Show(parent)}'. " +
                "Rename or remove one of them first — XXSM will not overwrite it.",
                target);
        }

        if (PathComparer.IsCaseCollision(parent, targetName, out var existing))
        {
            throw new ModOperationException(
                $"Cannot {(enabled ? "enable" : "disable")} '{currentName}': that would create " +
                $"'{targetName}' beside the existing '{PathDisplay.Show(existing)}', which differ only by " +
                "capitalisation. 3DMigoto under Wine would see them as one folder. " +
                "Rename one of them first.",
                target);
        }

        try
        {
            Directory.Move(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Never falls back to copy-then-delete: a half-copied mod is worse than a failed rename.
            throw new ModOperationException(
                $"Could not {(enabled ? "enable" : "disable")} '{currentName}': {ex.Message}",
                source,
                ex);
        }

        _logger.Information(
            "{Operation} mod: {From} -> {To}", kind, source, target);

        return Task.FromResult(new ModOperationResult
        {
            Kind = kind,
            FromPath = source,
            ToPath = target,
            Changed = true,
            Method = ModMoveMethod.Rename,
        });
    }

    /// <inheritdoc />
    public Task<ModOperationResult> RenameAsync(
        string modFolder, string newName, CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(modFolder, "mod folder");
        var currentName = Path.GetFileName(source);
        var parent = ParentOf(source);
        var targetName = TargetName(source, currentName, newName);

        cancellationToken.ThrowIfCancellationRequested();

        if (string.Equals(currentName, targetName, StringComparison.Ordinal))
        {
            return Task.FromResult(new ModOperationResult
            {
                Kind = ModOperationKind.Rename,
                FromPath = source,
                ToPath = source,
                Changed = false,
                Method = ModMoveMethod.None,
            });
        }

        // A taken name stops here: the caller proposes a free one and asks first.
        if (FindSiblingCollision(parent, currentName, targetName) is { } existing)
        {
            var free = ModNames.Propose(targetName, candidate =>
                FindSiblingCollision(parent, currentName, candidate));

            throw new ModOperationException(
                $"Cannot rename '{ModsFolderLayout.StripDisabledPrefix(currentName)}' to " +
                $"'{ModsFolderLayout.StripDisabledPrefix(targetName)}': " +
                $"'{ModsFolderLayout.StripDisabledPrefix(existing)}' is already here. " +
                $"'{ModsFolderLayout.StripDisabledPrefix(free.Name)}' is free.",
                PathComparer.Join(parent, targetName));
        }

        var target = PathComparer.Normalize(Path.Combine(parent, targetName));

        try
        {
            Directory.Move(source, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not rename '{currentName}' to '{targetName}': {ex.Message}",
                source,
                ex);
        }

        _logger.Information("Renamed mod: {From} -> {To}", source, target);

        return Task.FromResult(new ModOperationResult
        {
            Kind = ModOperationKind.Rename,
            FromPath = source,
            ToPath = target,
            Changed = true,
            Method = ModMoveMethod.Rename,
        });
    }

    /// <inheritdoc />
    public Task<ModNameProposal> ProposeFolderNameAsync(
        string modFolder, string newName, CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(modFolder, "mod folder");
        var currentName = Path.GetFileName(source);
        var parent = ParentOf(source);
        var targetName = TargetName(source, currentName, newName);

        cancellationToken.ThrowIfCancellationRequested();

        var proposal = ModNames.Propose(
            targetName, candidate => FindSiblingCollision(parent, currentName, candidate));

        return Task.FromResult(proposal with
        {
            Wanted = ModsFolderLayout.StripDisabledPrefix(proposal.Wanted),
            Name = ModsFolderLayout.StripDisabledPrefix(proposal.Name),
            CollidesWith = proposal.CollidesWith is { } collision
                ? ModsFolderLayout.StripDisabledPrefix(collision)
                : null,
        });
    }

    /// <summary>The folder name for a typed name, keeping the mod's enabled state as it is.</summary>
    private static string TargetName(string source, string currentName, string newName)
    {
        ArgumentNullException.ThrowIfNull(newName);

        var bare = ModsFolderLayout.StripDisabledPrefix(newName.Trim());

        if (ModsFolderLayout.DescribeUnusableFolderName(bare) is { } problem)
        {
            throw new ModOperationException(problem, source);
        }

        return ModsFolderLayout.IsDisabled(currentName)
            ? ModsFolderLayout.AddDisabledPrefix(bare)
            : bare;
    }

    /// <summary>The sibling a candidate name would clash with, ignoring the mod itself and <c>DISABLED_</c>.</summary>
    private string? FindSiblingCollision(string parent, string? ownName, string candidate)
    {
        if (string.Equals(ownName, candidate, StringComparison.Ordinal))
        {
            return null;
        }

        var wanted = ModsFolderLayout.StripDisabledPrefix(candidate);
        var switched = ModsFolderLayout.IsDisabled(candidate) ? wanted : ModsFolderLayout.AddDisabledPrefix(candidate);

        try
        {
            foreach (var entry in Directory.EnumerateFileSystemEntries(parent))
            {
                var name = Path.GetFileName(entry);

                if (name.Length == 0 || string.Equals(name, ownName, StringComparison.Ordinal))
                {
                    continue;
                }

                // Wine ignores case, but capitals in the legacy prefix can affect whether a name is disabled.
                var bareName = ModsFolderLayout.StripDisabledPrefix(name);
                if (PathComparer.AreNamesEqual(name, candidate) || PathComparer.AreNamesEqual(name, switched)
                    || PathComparer.AreNamesEqual(bareName, wanted) || PathComparer.AreNamesEqual(bareName, candidate))
                {
                    return name;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Warning(
                ex, "Could not list {Parent} to check whether {Name} is free", parent, candidate);
            return ownName is null ? FindCollision(parent, candidate) : null;
        }

        return null;
    }

    private static string ParentOf(string modFolder) =>
        Path.GetDirectoryName(modFolder)
        ?? throw new ModOperationException(
            $"'{PathDisplay.Show(modFolder)}' has no parent folder, so it cannot be a mod.", modFolder);

    /// <summary>Checks a folder name XXSM is about to create; not for a name a moved folder already has.</summary>
    private static string RequireUsableName(string name, string source)
    {
        var bare = ModsFolderLayout.StripDisabledPrefix(name.Trim()).Trim();

        if (ModsFolderLayout.DescribeUnusableFolderName(bare) is { } problem)
        {
            throw new ModOperationException(problem, source);
        }

        return name;
    }

    /// <inheritdoc />
    public async Task<ModOperationResult> InstallAsync(
        string sourceFolder,
        string destinationParent,
        string? name = null,
        bool keepExistingName = false,
        CancellationToken cancellationToken = default)
    {
        var source = RequireDirectory(sourceFolder, "folder to install");
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationParent);
        cancellationToken.ThrowIfCancellationRequested();

        // Checked before the destination is made, so a refused install leaves no empty folder behind.
        var requested = string.IsNullOrWhiteSpace(name) ? Path.GetFileName(source) : name;
        var wanted = keepExistingName ? requested : RequireUsableName(requested.Trim(), source);

        var parent = EnsureParentDirectory(destinationParent);

        if (PathComparer.IsSameOrUnder(source, parent))
        {
            throw new ModOperationException(
                $"Cannot install '{PathDisplay.Show(source)}' into '{PathDisplay.Show(parent)}': the destination is inside the " +
                "folder being installed, which would copy for ever.",
                source);
        }

        var (target, disambiguatedFrom) = ResolveFreeName(parent, wanted, keepExistingName);

        await CopyDirectoryAsync(source, target, cancellationToken).ConfigureAwait(false);
        VerifyOrRemoveCopy(source, target);

        _logger.Information("Installed mod: {From} -> {To}", source, target);

        return new ModOperationResult
        {
            Kind = ModOperationKind.Install,
            FromPath = source,
            ToPath = target,
            Changed = true,
            Method = ModMoveMethod.Copy,
            DisambiguatedFromName = disambiguatedFrom,
        };
    }

    /// <summary>A free name in the parent, adding <c> (2)</c>, <c> (3)</c> … when the wanted one is taken.</summary>
    /// <returns>The full target path, and the name given up, or null when the wanted name was free.</returns>
    private (string Target, string? DisambiguatedFrom) ResolveFreeName(string parent, string wanted, bool keepExistingName)
    {
        // A new mod needs both spellings free to switch. An update or restore puts back the name it already had.
        var proposal = ModNames.Propose(wanted, candidate =>
            keepExistingName && string.Equals(candidate, wanted, StringComparison.Ordinal)
                ? FindCollision(parent, candidate)
                : FindSiblingCollision(parent, null, KeepEnabledState(wanted, candidate)));
        var target = PathComparer.Normalize(Path.Combine(parent, KeepEnabledState(wanted, proposal.Name)));

        return (target, proposal.IsFree ? null : proposal.Wanted);

        // A number can turn the literal name DISABLED_ into a disabled folder.
        static string KeepEnabledState(string original, string candidate) =>
            !ModsFolderLayout.IsDisabled(original) && ModsFolderLayout.IsDisabled(candidate)
                ? $"Mod {candidate}"
                : candidate;
    }

    /// <summary>The name in the parent a candidate clashes with, exactly or by case; null when free.</summary>
    private static string? FindCollision(string parent, string candidate)
    {
        var path = PathComparer.Normalize(Path.Combine(parent, candidate));

        if (Directory.Exists(path) || File.Exists(path))
        {
            return candidate;
        }

        return PathComparer.IsCaseCollision(parent, candidate, out var existing) ? existing : null;
    }

    private static string RequireDirectory(string path, string what)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        if (!PathComparer.TryResolveExisting(path, out var resolved) || !Directory.Exists(resolved))
        {
            throw new ModOperationException($"The {what} '{PathDisplay.Show(path)}' does not exist.", path);
        }

        return PathComparer.Normalize(resolved);
    }

    /// <summary>Creates the destination character folder, refusing one that clashes with a sibling by case.</summary>
    private static string EnsureParentDirectory(string destinationParent)
    {
        if (PathComparer.TryResolveExisting(destinationParent, out var existing) &&
            Directory.Exists(existing))
        {
            return PathComparer.Normalize(existing);
        }

        var normalized = PathComparer.Normalize(destinationParent);
        var name = Path.GetFileName(normalized);
        var grandparent = Path.GetDirectoryName(normalized);

        if (grandparent is { Length: > 0 } &&
            PathComparer.IsCaseCollision(grandparent, name, out var collidesWith))
        {
            throw new ModOperationException(
                $"Cannot create '{name}': '{collidesWith}' already exists beside it and the " +
                "two differ only by capitalisation. 3DMigoto under Wine would see them as " +
                "one folder. Rename the existing one first.",
                normalized);
        }

        try
        {
            Directory.CreateDirectory(normalized);
            return normalized;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not create the folder '{PathDisplay.Show(normalized)}': {ex.Message}", normalized, ex);
        }
    }
}
