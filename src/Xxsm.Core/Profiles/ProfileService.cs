namespace Xxsm.Core.Profiles;

/// <summary>The default <see cref="IProfileService"/>: one JSON file per profile in <c>.xxsm/profiles/</c>.</summary>
public sealed partial class ProfileService(
    IModRepository repository,
    IModConfigStore configs,
    IModSwitcher switcher,
    ITrashService trash,
    TimeProvider time,
    ILogger logger) : IProfileService
{
    /// <summary>The folder inside the Mods folder's state directory that holds the profiles.</summary>
    public const string DirectoryName = "profiles";

    private const string Extension = ".json";
    private const string BackupSuffix = ".bak";
    private const int MaximumNameLength = 100;
    private readonly ILogger _logger = logger.ForContext<ProfileService>();
    private readonly KeyedAsyncLock _edits = new(PathComparer.Instance);

    /// <inheritdoc />
    public string GetProfilesDirectory(string modsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        return PathComparer.Normalize(
            Path.Combine(modsDirectory, ModsFolderLayout.StateDirectoryName, DirectoryName));
    }

    /// <inheritdoc />
    public async Task<ProfileList> ListAsync(string modsDirectory, CancellationToken cancellationToken = default)
    {
        var directory = GetProfilesDirectory(modsDirectory);

        if (!PathComparer.TryResolveExisting(directory, out var resolved) || !Directory.Exists(resolved))
        {
            return new ProfileList([], []);
        }

        string[] files;

        try
        {
            files = Directory.GetFiles(resolved, "*" + Extension);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not list the profiles in '{PathDisplay.Show(resolved)}': {ex.Message}", resolved, ex);
        }

        var profiles = new List<ModProfile>(files.Length);
        var problems = new List<ProfileFileProblem>();

        foreach (var file in files.Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                profiles.Add(await ReadFileAsync(file, cancellationToken).ConfigureAwait(false));
            }
            catch (ProfileException ex)
            {
                problems.Add(new ProfileFileProblem(file, ex.Message));
                _logger.Warning(ex, "Could not read the profile {Path}", file);
            }
        }

        return new ProfileList(
            [.. profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)],
            problems);
    }

    /// <inheritdoc />
    public async Task<ProfileSaveResult> SaveAsync(
        string modsDirectory, string name, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        var trimmed = ValidName(name);
        var existing = await ListAsync(root, cancellationToken).ConfigureAwait(false);

        RefuseTakenName(existing, trimmed, exceptId: null);

        var (entries, byFolder) = await CaptureAsync(root, cancellationToken).ConfigureAwait(false);

        return await CreateAsync(root, trimmed, entries, byFolder, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProfileSaveResult> SaveEmptyAsync(
        string modsDirectory, string name, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        var trimmed = ValidName(name);
        var existing = await ListAsync(root, cancellationToken).ConfigureAwait(false);

        RefuseTakenName(existing, trimmed, exceptId: null);

        return await CreateAsync(root, trimmed, [], [], cancellationToken).ConfigureAwait(false);
    }

    private async Task<ProfileSaveResult> CreateAsync(
        string root,
        string trimmed,
        IReadOnlyList<ModProfileEntry> entries,
        IReadOnlyList<string> byFolder,
        CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();

        var profile = new ModProfile
        {
            SchemaVersion = ModProfile.CurrentSchemaVersion,
            Id = Guid.NewGuid().ToString("n")[..12],
            Name = trimmed,
            CreatedAt = now,
            UpdatedAt = now,
            Enabled = entries,
        };

        await WriteAsync(root, profile, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Saved profile {Name} ({Id}) with {Count} switched-on mods in {ModsDirectory}",
            profile.Name,
            profile.Id,
            entries.Count,
            root);

        return new ProfileSaveResult(profile, byFolder);
    }

    /// <inheritdoc />
    public async Task<ProfileSaveResult> UpdateAsync(
        string modsDirectory, string profileId, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "saved over");

        var (entries, byFolder) = await CaptureAsync(root, cancellationToken).ConfigureAwait(false);

        var updated = profile with
        {
            SchemaVersion = ModProfile.CurrentSchemaVersion,
            UpdatedAt = time.GetUtcNow(),
            Enabled = entries,
        };

        await WriteAsync(root, updated, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Saved over profile {Name} ({Id}): {Before} switched-on mods before, {After} now",
            profile.Name,
            profile.Id,
            profile.Enabled.Count,
            entries.Count);

        return new ProfileSaveResult(updated, byFolder);
    }

    /// <inheritdoc />
    public async Task<ModProfile> RenameAsync(
        string modsDirectory, string profileId, string name, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        var trimmed = ValidName(name);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var existing = await ListAsync(root, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "renamed");
        RefuseTakenName(existing, trimmed, exceptId: profile.Id);

        var renamed = profile with { Name = trimmed };

        await WriteAsync(root, renamed, cancellationToken).ConfigureAwait(false);

        _logger.Information("Renamed profile {Id} from {Before} to {After}", profile.Id, profile.Name, trimmed);

        return renamed;
    }

    /// <inheritdoc />
    public async Task<ModProfile> SetReadOnlyAsync(
        string modsDirectory, string profileId, bool isReadOnly, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        if (profile.ReadOnly == isReadOnly)
        {
            return profile;
        }

        var changed = profile with { ReadOnly = isReadOnly };

        await WriteAsync(root, changed, cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Profile {Name} ({Id}) is {State} now",
            profile.Name,
            profile.Id,
            isReadOnly ? "read-only" : "editable");

        return changed;
    }

    /// <inheritdoc />
    public async Task<TrashResult> DeleteAsync(
        string modsDirectory, string profileId, CancellationToken cancellationToken = default)
    {
        var root = Root(modsDirectory);
        using var edit = await BeginEditAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var profile = edit.Profile;

        RefuseReadOnly(profile, "deleted");

        var path = PathOf(root, profile.Id);
        var trashed = await trash.TrashAsync(path, ModsFolderLayout.TrashFallbackFor(root), cancellationToken).ConfigureAwait(false);

        _logger.Information(
            "Deleted profile {Name} ({Id}): {Path} moved to {Trashed}",
            profile.Name,
            profile.Id,
            path,
            trashed.TrashedPath);

        return trashed;
    }

    /// <inheritdoc />
    public async Task RestoreAsync(TrashResult trashed, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trashed);

        using var turn = await _edits.AcquireAsync(trashed.OriginalPath, cancellationToken).ConfigureAwait(false);
        var restored = await trash.RestoreAsync(trashed, cancellationToken).ConfigureAwait(false);

        _logger.Information("Restored profile {Path} from {Trashed}", restored, trashed.TrashedPath);
    }

    private sealed record Edit(ModProfile Profile, IDisposable Turn) : IDisposable
    {
        public void Dispose() => Turn.Dispose();
    }

    private async Task<Edit> BeginEditAsync(string root, string profileId, CancellationToken cancellationToken)
    {
        // A name and an id can select the same file. Only the read after taking the turn is current.
        var selected = await FindAsync(root, profileId, cancellationToken).ConfigureAwait(false);
        var path = PathOf(root, selected.Id);
        var turn = await _edits.AcquireAsync(path, cancellationToken).ConfigureAwait(false);
        try
        {
            return new Edit(await ReadFileAsync(path, cancellationToken).ConfigureAwait(false), turn);
        }
        catch
        {
            turn.Dispose();
            throw;
        }
    }

    private async Task<ModProfile> FindAsync(string root, string profileId, CancellationToken cancellationToken) =>
        Find(await ListAsync(root, cancellationToken).ConfigureAwait(false), profileId);

    private static ModProfile Find(ProfileList list, string profileId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(profileId);

        return list.Profiles.FirstOrDefault(profile => string.Equals(profile.Id, profileId, StringComparison.Ordinal))
               ?? list.Profiles.FirstOrDefault(profile => string.Equals(profile.Name, profileId, StringComparison.CurrentCultureIgnoreCase))
               ?? throw new ProfileException($"There is no profile '{profileId}' for this Mods folder.");
    }

    private static void RefuseReadOnly(ModProfile profile, string action)
    {
        if (profile.ReadOnly)
        {
            throw new ProfileException(
                $"'{profile.Name}' is read-only, so it cannot be {action}. Make it editable first.");
        }
    }

    private static void RefuseTakenName(ProfileList existing, string name, string? exceptId)
    {
        var taken = existing.Profiles.FirstOrDefault(profile =>
            !string.Equals(profile.Id, exceptId, StringComparison.Ordinal) &&
            string.Equals(profile.Name, name, StringComparison.CurrentCultureIgnoreCase));

        if (taken is not null)
        {
            throw new ProfileException($"There is already a profile called '{taken.Name}'.");
        }
    }

    private static string ValidName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;

        if (trimmed.Length == 0)
        {
            throw new ProfileException("A profile needs a name.");
        }

        if (trimmed.Length > MaximumNameLength)
        {
            throw new ProfileException($"A profile's name can be at most {MaximumNameLength} characters long.");
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new ProfileException("A profile's name cannot contain line breaks or tabs.");
        }

        return trimmed;
    }

    private static string Root(string modsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        if (!PathComparer.TryResolveExisting(modsDirectory, out var resolved) || !Directory.Exists(resolved))
        {
            throw new ModOperationException(
                $"The Mods folder '{PathDisplay.Show(modsDirectory)}' does not exist.", modsDirectory);
        }

        return PathComparer.Normalize(resolved);
    }

    private string PathOf(string root, string id) =>
        PathComparer.Normalize(Path.Combine(GetProfilesDirectory(root), id + Extension));

    private static async Task<ModProfile> ReadFileAsync(string path, CancellationToken cancellationToken)
    {
        string json;

        try
        {
            json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ProfileException($"Could not read the profile '{PathDisplay.Show(path)}': {ex.Message}", ex);
        }

        ModProfile? profile;

        try
        {
            profile = JsonSerializer.Deserialize(json, CoreJsonContext.Default.ModProfile);
        }
        catch (JsonException ex)
        {
            throw new ProfileException(
                $"'{PathDisplay.Show(path)}' is not a readable profile: {ex.Message}. It has been left as it is; " +
                $"a backup of the previous version may be at '{PathDisplay.Show(path)}{BackupSuffix}'.",
                ex);
        }

        if (profile is null || profile.Id.Length == 0 || profile.Name.Length == 0)
        {
            throw new ProfileException($"'{PathDisplay.Show(path)}' is not a profile: it has no id or no name. It has been left as it is.");
        }

        if (profile.SchemaVersion > ModProfile.CurrentSchemaVersion)
        {
            throw new ProfileException(
                $"'{PathDisplay.Show(path)}' was saved by a newer XXSM (format {profile.SchemaVersion}). " +
                "Update XXSM to use it; it has been left as it is.");
        }

        var fileId = Path.GetFileNameWithoutExtension(path);

        if (!string.Equals(profile.Id, fileId, StringComparison.Ordinal))
        {
            throw new ProfileException(
                $"'{PathDisplay.Show(path)}' says its id is '{profile.Id}', but it is named '{fileId}'. " +
                "Rename the file to match, or change the id; it has been left as it is.");
        }

        return profile;
    }

    private async Task WriteAsync(string root, ModProfile profile, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var path = PathOf(root, profile.Id);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            var json = JsonSerializer.Serialize(profile, CoreJsonContext.Default.ModProfile);

            await AtomicFile.WriteAllTextAsync(
                    path, json, new AtomicWriteOptions { BackupPath = path + BackupSuffix, Durable = true }, cancellationToken)
                .ConfigureAwait(false);

            _logger.Information("Wrote profile {Name} to {Path}", profile.Name, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not save the profile to '{PathDisplay.Show(path)}': {ex.Message}. The previous version has not been changed.",
                path,
                ex);
        }
    }
}
