using Avalonia.Platform.Storage;

namespace Xxsm.Desktop.Services;

/// <summary>Reads file drops that the app can open from the local filesystem.</summary>
internal static class DroppedFiles
{
    /// <summary>The one local path a drag carries, or null; a multi-file drop is refused as ambiguous.</summary>
    public static string? SingleLocalPath(IDataTransfer data)
    {
        var items = data.TryGetFiles()?.ToList();

        return items is { Count: 1 } ? items[0].TryGetLocalPath() : null;
    }
}
