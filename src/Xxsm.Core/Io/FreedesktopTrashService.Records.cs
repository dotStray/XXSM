namespace Xxsm.Core.Io;

public sealed partial class FreedesktopTrashService
{

    /// <inheritdoc />
    public async Task<TrashResult> ReadRecordAsync(string infoFilePath, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(infoFilePath);

        var info = PathComparer.Normalize(Path.GetFullPath(infoFilePath));

        if (!info.EndsWith(InfoExtension, StringComparison.Ordinal))
        {
            throw new ModOperationException(
                $"'{PathDisplay.Show(info)}' is not a trash record. Give the .trashinfo file that deleting the mod reported.",
                info);
        }

        if (!File.Exists(info))
        {
            throw new ModOperationException(
                $"There is no trash record at '{PathDisplay.Show(info)}'. The mod may have been put back already, or the trash emptied.",
                info);
        }

        string text;

        try
        {
            text = await File.ReadAllTextAsync(info, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not read the trash record '{PathDisplay.Show(info)}': {ex.Message}", info, ex);
        }

        string? recorded = null;
        string? deleted = null;

        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("Path=", StringComparison.Ordinal))
            {
                recorded = Uri.UnescapeDataString(line["Path=".Length..]);
            }
            else if (line.StartsWith("DeletionDate=", StringComparison.Ordinal))
            {
                deleted = line["DeletionDate=".Length..];
            }
        }

        var infoDirectory = Path.GetDirectoryName(info)!;
        var root = PathComparer.Normalize(Path.GetDirectoryName(infoDirectory)!);
        var rootName = Path.GetFileName(root);
        var parentName = Path.GetFileName(Path.GetDirectoryName(root) ?? string.Empty);

        if (recorded is not { Length: > 0 })
        {
            throw new ModOperationException($"The trash record '{PathDisplay.Show(info)}' does not say where the item came from.", info);
        }

        string original;

        if (recorded.StartsWith('/'))
        {
            original = recorded;
        }
        else
        {
            var top = rootName.StartsWith(".Trash-", StringComparison.Ordinal)
                ? Path.GetDirectoryName(root)
                : string.Equals(parentName, ".Trash", StringComparison.Ordinal)
                    ? Path.GetDirectoryName(Path.GetDirectoryName(root))
                    : null;

            original = top is { Length: > 0 }
                ? Path.Combine(top, recorded)
                : throw new ModOperationException(
                    $"The trash record '{PathDisplay.Show(info)}' gives a relative path, and '{PathDisplay.Show(root)}' is not a volume trash " +
                    "it could be relative to.",
                    info);
        }

        var method = PathComparer.AreEqual(root, paths.HomeTrashDirectory)
            ? TrashMethod.HomeTrash
            : string.Equals(rootName, FallbackDirectoryName, StringComparison.Ordinal)
                ? TrashMethod.FallbackFolder
                : TrashMethod.VolumeTrash;

        var at = DateTime.TryParseExact(
            deleted, "yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? new DateTimeOffset(local, clock.LocalTimeZone.GetUtcOffset(local))
            : clock.GetLocalNow();

        var name = Path.GetFileName(info)[..^InfoExtension.Length];

        return new TrashResult(
            PathComparer.Normalize(original),
            PathComparer.Normalize(Path.Combine(root, FilesSubdirectory, name)),
            info,
            method,
            at);
    }

    /// <summary>Claims a free name by creating its <c>.trashinfo</c> exclusively.</summary>
    private static (string Destination, string InfoPath, FileStream InfoStream)? TryClaimName(
        string source,
        string filesDirectory,
        string infoDirectory,
        List<string> failures,
        TrashRoot root)
    {
        var baseName = Path.GetFileName(source.TrimEnd('/'));
        if (string.IsNullOrEmpty(baseName))
        {
            failures.Add($"{root.Method} at '{PathDisplay.Show(root.Path)}': '{PathDisplay.Show(source)}' has no file name");
            return null;
        }

        // Leave room in a 255-byte component for the record and the largest collision suffix.
        var budget = 255 - InfoExtension.Length - 1 - (MaxNameAttempts - 1).ToString(CultureInfo.InvariantCulture).Length;
        if (Encoding.UTF8.GetByteCount(baseName) > budget)
        {
            var length = 0;
            foreach (var rune in baseName.EnumerateRunes())
            {
                budget -= rune.Utf8SequenceLength;
                if (budget < 0)
                {
                    break;
                }

                length += rune.Utf16SequenceLength;
            }

            baseName = baseName[..length];
        }

        var stem = Path.GetFileNameWithoutExtension(baseName);
        var extension = Path.GetExtension(baseName);

        for (var attempt = 0; attempt < MaxNameAttempts; attempt++)
        {
            var candidate = attempt == 0
                ? baseName
                : $"{stem}_{attempt.ToString(CultureInfo.InvariantCulture)}{extension}";

            var destination = Path.Combine(filesDirectory, candidate);
            var infoPath = Path.Combine(infoDirectory, candidate + InfoExtension);

            // Both halves must be free, or the move would overwrite a stale entry.
            if (Path.Exists(destination))
            {
                continue;
            }

            try
            {
                var stream = new FileStream(
                    infoPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None);

                return (destination, infoPath, stream);
            }
            catch (IOException) when (File.Exists(infoPath))
            {
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add($"{root.Method} at '{PathDisplay.Show(root.Path)}': {ex.Message}");
                return null;
            }
        }

        failures.Add(
            $"{root.Method} at '{PathDisplay.Show(root.Path)}': no free name for '{baseName}' after " +
            $"{MaxNameAttempts.ToString(CultureInfo.InvariantCulture)} attempts");
        return null;
    }

    private static async Task WriteInfoAsync(
        FileStream stream,
        string source,
        TrashRoot root,
        DateTimeOffset deletedAt)
    {
        var recordedPath = root.TopDirectory is { } top
            ? PathComparer.TryGetRelativePath(top, source) ?? source
            : source;

        var builder = new StringBuilder()
            .Append("[Trash Info]\n")
            .Append("Path=").Append(EncodePath(recordedPath)).Append('\n')
            .Append("DeletionDate=")
            .Append(deletedAt.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture))
            .Append('\n');

        var bytes = Encoding.UTF8.GetBytes(builder.ToString());
        await stream.WriteAsync(bytes).ConfigureAwait(false);
        await stream.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>Percent-encodes a path per segment, as the trash specification requires.</summary>
    internal static string EncodePath(string path)
    {
        var rooted = path.StartsWith('/');
        var encoded = string.Join(
            '/',
            path.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));

        return rooted ? "/" + encoded : encoded;
    }
}
