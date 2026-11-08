using System.Security.Cryptography;

namespace Xxsm.Core.GameBanana;

public sealed partial class GameBananaClient
{

    /// <inheritdoc />
    public async Task<GameBananaDownloadedFile> DownloadAsync(
        GameBananaFile file,
        string destinationDirectory,
        long? modId = null,
        IProgress<GameBananaDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory);

        var options = await ReadOptionsAsync(modId, cancellationToken).ConfigureAwait(false);

        var address = GameBananaMod.AddressOf(file)
            ?? throw new GameBananaException(
                "That file has no download address on its GameBanana page, so there is nothing to fetch.",
                modId);

        var name = FileNameFor(file, address);
        var destination = Path.Combine(destinationDirectory, name);
        var part = destination + ".part";

        Directory.CreateDirectory(destinationDirectory);

        using var response = await SendAsync(address, options, modId, DownloadTimeout, cancellationToken)
            .ConfigureAwait(false);

        if (IsChallenge(response))
        {
            throw Blocked(response, address, modId);
        }

        // Only a suspicion: the first bytes decide, since no archive starts with '<' and every web page does.
        var labelledAsPage = response.Content.Headers.ContentType?.MediaType is { } type
                             && type.Contains("html", StringComparison.OrdinalIgnoreCase);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(DownloadTimeout);

        var total = response.Content.Headers.ContentLength ?? file.Filesize;
        long written = 0;

        var ceiling = total is > 0 and var said ? said + Math.Max(1024 * 1024, said / 20) : MaxDownloadBytes;

        try
        {
            string actual;

            await using (var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
            await using (var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
                var buffer = new byte[128 * 1024];
                var reported = 0L;
                int read;

                while ((read = await body.ReadAsync(buffer, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (written == 0 && labelledAsPage && StartsWithMarkup(buffer.AsSpan(0, read)))
                    {
                        throw Blocked(response, address, modId);
                    }

                    if (written + read > ceiling)
                    {
                        throw new GameBananaException(
                            $"'{name}' is larger than GameBanana said it would be ({Megabytes(ceiling)}), so the download " +
                            "was stopped. Nothing has been installed.",
                            modId,
                            address);
                    }

                    await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                    digest.AppendData(buffer, 0, read);
                    written += read;

                    if (written - reported >= ProgressStep)
                    {
                        reported = written;
                        progress?.Report(new GameBananaDownloadProgress(written, total));
                    }
                }

                progress?.Report(new GameBananaDownloadProgress(written, total ?? written));

                actual = Convert.ToHexStringLower(digest.GetCurrentHash());
            }

            var expected = file.Md5Checksum?.Trim();

            if (expected is { Length: > 0 } && !string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                throw new GameBananaException(
                    $"'{name}' did not arrive intact: GameBanana says its checksum is {expected}, " +
                    $"and what downloaded came to {actual}. Nothing has been installed. Try again, " +
                    "or fetch it in your browser and drop the file in.",
                    modId,
                    address);
            }

            // Renamed only once closed and flushed, so no bytes arrive after the rename.
            File.Move(part, destination, overwrite: true);

            _logger.Information(
                "Downloaded GameBanana file {FileId} to {Path}: {Bytes} bytes, checksum {Checksum}",
                file.IdRow,
                destination,
                written,
                expected is { Length: > 0 } ? "verified" : "not published");

            return new GameBananaDownloadedFile(destination, written, expected, expected is { Length: > 0 });
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            Discard(part);

            // The download's own time limit, not the user's cancel: said as a failure, not silently dropped.
            throw new GameBananaException(
                $"'{name}' stopped part-way: it did not finish within {Duration(DownloadTimeout)}. Nothing has " +
                "been installed. Try again, or fetch it in your browser and drop the file in.",
                modId,
                address,
                ex);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            Discard(part);

            throw new GameBananaException(
                $"'{name}' stopped part-way: {ex.Message} Nothing has been installed. Try again, or fetch it " +
                "in your browser and drop the file in.",
                modId,
                address,
                ex);
        }
        catch
        {
            Discard(part);

            throw;
        }
    }

    private static string FileNameFor(GameBananaFile file, Uri address)
    {
        var candidate = file.File?.Trim();

        if (candidate is not { Length: > 0 })
        {
            candidate = Path.GetFileName(address.AbsolutePath);
        }

        if (candidate is not { Length: > 0 })
        {
            candidate = "download";
        }

        // A name and nothing else: '/', '\' and '..' could write outside the chosen folder.
        var safe = new string([
            .. Path.GetFileName(candidate.Replace('\\', '/'))
                .Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '\\' ? '_' : c),
        ]);

        if (safe.Trim('.', ' ') is not { Length: > 0 } cleaned)
        {
            return "download";
        }

        // A Windows device name (NUL, CON, COM1…) is no file there.
        var stem = cleaned.Split('.')[0];

        return WindowsDeviceNames.Contains(stem, StringComparer.OrdinalIgnoreCase) ? "_" + cleaned : cleaned;
    }

    private void Discard(string part)
    {
        try
        {
            if (File.Exists(part))
            {
                File.Delete(part);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Debug(ex, "Could not remove the abandoned download {Path}", part);
        }
    }
}
