namespace Xxsm.Core.Mods;
/// <summary>Tidies what an interrupted update or move left in a Mods folder, on a person's word only.</summary>
/// <remarks>Each folder is examined again when asked, since the scan that listed it may be old.</remarks>
public interface IModsFolderLeftovers
{
    /// <summary>Moves spare leftovers to the trash, as a deleted mod goes.</summary>
    /// <param name="paths">Leftover folders, as the scan reported them.</param>
    /// <param name="modsDirectory">The Mods folder they are in.</param>
    /// <param name="cancellationToken">Stops between folders.</param>
    Task<LeftoverTidyResult> TrashSpareCopiesAsync(
        IReadOnlyList<string> paths, string modsDirectory, CancellationToken cancellationToken = default);

    /// <summary>Gives each leftover that is the only copy of its mod that mod's own name again.</summary>
    /// <param name="paths">Leftover folders, as the scan reported them.</param>
    /// <param name="modsDirectory">The Mods folder they are in.</param>
    /// <param name="cancellationToken">Stops between folders.</param>
    Task<LeftoverTidyResult> PutBackAsync(
        IReadOnlyList<string> paths, string modsDirectory, CancellationToken cancellationToken = default);
}

