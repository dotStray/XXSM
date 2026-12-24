using Xxsm.Core.Ini;

namespace Xxsm.Packs.GameBanana;

/// <summary>What an update does to one file of a mod.</summary>
public enum ModUpdateChangeKind
{
    /// <summary>The new version has it and the installed one does not.</summary>
    Added,

    /// <summary>Both have it, and its contents differ.</summary>
    Replaced,

    /// <summary>The installed version has it and the new one does not.</summary>
    Removed,
}

/// <summary>One file an update adds, replaces or removes.</summary>
/// <param name="RelativePath">Its path inside the mod, with <c>/</c> separators.</param>
/// <param name="Kind">What happens to it.</param>
/// <param name="MayBeEdited">For a replaced <c>.ini</c>: whether it changed after XXSM added or last updated the mod.</param>
public sealed record ModUpdateFileChange(string RelativePath, ModUpdateChangeKind Kind, bool MayBeEdited = false);

/// <summary>The page an update would come from, read with nothing downloaded, so a file can be chosen.</summary>
public sealed class ModUpdateSource
{
    internal ModUpdateSource(string modFolder, ModConfig config, GameBananaMod page)
    {
        ModFolder = modFolder;
        Config = config;
        Page = page;
    }

    /// <summary>The mod being updated.</summary>
    public string ModFolder { get; }

    /// <summary>The page, as read just now.</summary>
    public GameBananaMod Page { get; }

    /// <summary>The version recorded for what is installed, when one was.</summary>
    public string? InstalledVersion => Config.Version;

    /// <summary>The page's file the mod was installed from, or null when unrecorded or gone.</summary>
    public GameBananaFile? InstalledFile => Config.GameBanana?.FileId is { } id
        ? Page.Files.FirstOrDefault(file => file.IdRow == id)
        : null;

    /// <summary>The file taken without asking: the one asked for, else the mod's own, else the only one.</summary>
    /// <param name="fileId">The file asked for, or null.</param>
    /// <exception cref="GameBananaException">The page has no such file or no files at all;
    /// <see cref="GameBananaFileChoiceException"/> when it has several and none settles it.</exception>
    public GameBananaFile FileFor(long? fileId)
    {
        if (fileId is not { } wanted)
        {
            return InstalledFile is { } installed && !Page.IsUnavailable ? installed : Page.FileToTake(null);
        }

        return Page.FileToTake(Page.Files.FirstOrDefault(file => file.IdRow == wanted)
            ?? throw new GameBananaException(
                $"That mod has no file {wanted}. Its files are: "
                + string.Join("; ", Page.Files.Select(GameBananaMod.Describe)),
                Page.ModId,
                Page.PageUrl));
    }

    internal ModConfig Config { get; }
}

/// <summary>An update, downloaded and compared with what is installed, waiting to be confirmed.</summary>
/// <remarks>Owns the unpacked archive, deleted on dispose; the archive itself stays on the download list.</remarks>
public sealed class ModUpdatePlan : IDisposable
{
    private bool _disposed;

    internal ModUpdatePlan(
        string modFolder,
        ModConfig config,
        GameBananaMod page,
        GameBananaFile file,
        string downloadId,
        ExtractedArchive extracted,
        ArchiveModRoot root,
        IReadOnlyList<ModUpdateFileChange> changes,
        int unchangedCount)
    {
        ModFolder = modFolder;
        Config = config;
        Page = page;
        File = file;
        DownloadId = downloadId;
        Extracted = extracted;
        Root = root;
        Changes = changes;
        UnchangedCount = unchangedCount;
    }

    /// <summary>Whether the user's key and default changes are made again in the new version's INIs. On unless unticked.</summary>
    public bool KeepIniChanges { get; set; } = true;

    /// <summary>The mod being updated.</summary>
    public string ModFolder { get; }

    /// <summary>What the mod is called.</summary>
    public string DisplayName => Config.CustomName is { Length: > 0 } name ? name : System.IO.Path.GetFileName(ModFolder);

    /// <summary>The version recorded for what is installed, when one was.</summary>
    public string? InstalledVersion => Config.Version;

    /// <summary>The version the page carries now, when it carries one.</summary>
    public string? NewVersion => Page.Version;

    /// <summary>When the page last changed.</summary>
    public DateTimeOffset? PageModified => Page.DateModified;

    /// <summary>The page, as read for this update.</summary>
    public GameBananaMod Page { get; }

    /// <summary>The file on the page this update comes from.</summary>
    public GameBananaFile File { get; }

    /// <summary>Every file on the page, for choosing a different one.</summary>
    public IReadOnlyList<GameBananaFile> Files => Page.Files;

    /// <summary>The download list's entry for the archive.</summary>
    public string DownloadId { get; }

    /// <summary>The folder inside the archive that becomes the mod.</summary>
    public ArchiveModRoot Root { get; }

    /// <summary>Whether the archive held several mods and <see cref="Root"/> was chosen as the likeliest.</summary>
    public bool RootWasChosen => Extracted.ModRoots.Count > 1;

    /// <summary>Every file added, replaced or removed, in path order.</summary>
    public IReadOnlyList<ModUpdateFileChange> Changes { get; }

    /// <summary>How many files are the same in both.</summary>
    public int UnchangedCount { get; }

    /// <summary>Whether a replaced <c>.ini</c> may hold an edit of the user's.</summary>
    public bool ReplacesAnEditedIni => Changes.Any(change => change.MayBeEdited);

    internal ModConfig Config { get; }

    internal ExtractedArchive Extracted { get; }

    internal bool IsDisposed => _disposed;

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Extracted.Dispose();
    }
}

/// <summary>What applying an update did.</summary>
/// <param name="ModFolder">The mod, updated, at the same path as before.</param>
/// <param name="Previous">The previous version, in the trash, for <see cref="IModUpdater.UndoAsync"/>.</param>
/// <param name="Version">The version now installed, when the page named one.</param>
/// <param name="Added">How many files were added.</param>
/// <param name="Replaced">How many were replaced.</param>
/// <param name="Removed">How many were removed.</param>
/// <param name="Carried">What became of the user's key and default changes; null when they were not kept.</param>
public sealed record ModUpdateResult(
    string ModFolder, TrashResult Previous, string? Version, int Added, int Replaced, int Removed, IniCarryReport? Carried = null)
{
    /// <summary>The installed folder's identity, when known, for undo after switching.</summary>
    internal string? FolderId { get; init; }

    // A switch renames the directory without touching its files. For a receipt without
    // mod.json, require both the directory and a regular file to be unchanged.
    private readonly FolderStamp? _stamp = FolderStamp.Read(ModFolder);

    internal bool MatchesUnlabelledFolder(string path) => _stamp is not null && _stamp == FolderStamp.Read(path);

    private sealed record FolderStamp(DateTime Created, DateTime Written, string Name, long Length, DateTime FileCreated, DateTime FileWritten)
    {
        internal static FolderStamp? Read(string path)
        {
            try
            {
                var folder = new DirectoryInfo(path);
                if (!folder.Exists || folder.LinkTarget is not null ||
                    PathComparer.TryResolveExisting(Path.Combine(path, ModConfigSchema.DirectoryName, ModConfigSchema.FileName), out _))
                {
                    return null;
                }

                var file = folder.EnumerateFiles().FirstOrDefault(f => f.LinkTarget is null);
                return file is null ? null : new FolderStamp(folder.CreationTimeUtc, folder.LastWriteTimeUtc,
                    file.Name, file.Length, file.CreationTimeUtc, file.LastWriteTimeUtc);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The update has already been installed. Refuse an unverifiable Undo rather than failing the update.
                return null;
            }
        }
    }
}

