namespace Xxsm.Core.Mods;

/// <summary>The default <see cref="IModsFolderWatcher"/>, over <see cref="FileSystemWatcher"/>.</summary>
public sealed class ModsFolderWatcher(TimeProvider time, ILogger logger) : IModsFolderWatcher
{
    /// <summary>The shortest quiet period a watch will use: one extraction is hundreds of events.</summary>
    public static readonly TimeSpan DefaultDebounce = TimeSpan.FromMilliseconds(300);

    /// <summary>The longest a change waits to be reported while the folder keeps changing.</summary>
    public static readonly TimeSpan MaxLatency = TimeSpan.FromSeconds(5);
    private readonly ILogger _logger = logger.ForContext<ModsFolderWatcher>();

    /// <inheritdoc />
    public IModsFolderWatch Watch(string modsDirectory, TimeSpan? debounce = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modsDirectory);

        if (!PathComparer.TryResolveExisting(modsDirectory, out var resolved) ||
            !Directory.Exists(resolved))
        {
            throw new ModOperationException(
                $"Cannot watch '{PathDisplay.Show(modsDirectory)}': it does not exist.", modsDirectory);
        }

        var window = debounce is { } requested && requested > DefaultDebounce
            ? requested
            : DefaultDebounce;

        return new ModsFolderWatch(PathComparer.Normalize(resolved), window, time, _logger);
    }
}
