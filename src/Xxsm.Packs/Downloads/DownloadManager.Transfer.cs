using Xxsm.Packs.GameBanana;

namespace Xxsm.Packs.Downloads;

public sealed partial class DownloadManager
{

    private async Task RunAsync(DownloadJob job)
    {
        var token = job.Cancellation?.Token ?? CancellationToken.None;

        await SaveQuietlyAsync(job.Record, CancellationToken.None).ConfigureAwait(false);

        var progress = new Relay(reported =>
        {
            job.Observe(reported.Bytes, reported.TotalBytes);
            Progress?.Invoke(this, new DownloadChange(job));
        });

        try
        {
            // Never disposed on purpose: disposing deletes the archive, which the list now owns.
            var fetched = await source
                .FetchAsync(job.Page!, job.File, progress, token)
                .ConfigureAwait(false);

            var picture = await StorePictureAsync(fetched, token).ConfigureAwait(false);

            job.Picture = fetched.Picture;
            job.File = fetched.File;
            job.Record = job.Record with
            {
                State = DownloadState.Ready,
                ArchivePath = fetched.ArchivePath,
                PicturePath = picture,
                Bytes = fetched.Download.Bytes,
                TotalBytes = fetched.Download.Bytes,
                Md5 = fetched.Download.Md5,
                Md5Verified = fetched.Download.Md5Verified,
                FileName = fetched.File.File ?? job.Record.FileName,
                FileId = fetched.File.IdRow ?? job.Record.FileId,
                Error = fetched.PictureError,
                FinishedAt = _time.GetUtcNow(),
            };

            _logger.Information(
                "Downloaded GameBanana mod {ModId} ({Name}) to {Path}",
                job.Record.ModId,
                job.Record.Name ?? "(unnamed)",
                fetched.ArchivePath);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            job.Record = job.Record with
            {
                State = DownloadState.Cancelled,
                Bytes = job.Bytes,
                FinishedAt = _time.GetUtcNow(),
            };
        }
        catch (OperationCanceledException ex)
        {
            _logger.Warning(ex, "The download of GameBanana mod {ModId} stopped without being cancelled", job.Record.ModId);

            job.Record = job.Record with
            {
                State = DownloadState.Failed,
                Error = $"The download stopped before it finished, and not because it was cancelled: {ex.Message} Try again.",
                Bytes = job.Bytes,
                FinishedAt = _time.GetUtcNow(),
            };
        }
        catch (GameBananaDownloadBlockedException blocked)
        {
            job.Record = job.Record with
            {
                State = DownloadState.Blocked,
                Error = blocked.Message,
                PageUrl = blocked.PageUrl.AbsoluteUri,
                FinishedAt = _time.GetUtcNow(),
            };

            job.Picture = await TryPictureAsync(job, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is XxsmException or IOException or UnauthorizedAccessException
                                      or HttpRequestException)
        {
            _logger.Warning(ex, "The download of GameBanana mod {ModId} failed", job.Record.ModId);

            job.Record = job.Record with
            {
                State = DownloadState.Failed,
                Error = ex.Message,
                Bytes = job.Bytes,
                FinishedAt = _time.GetUtcNow(),
            };
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "The download of GameBanana mod {ModId} failed on an error nothing expected", job.Record.ModId);

            job.Record = job.Record with
            {
                State = DownloadState.Failed,
                Error = ex.Message,
                Bytes = job.Bytes,
                FinishedAt = _time.GetUtcNow(),
            };
        }
        finally
        {
            job.Cancellation?.Dispose();
            job.Cancellation = null;

            if (!job.IsForgotten)
            {
                await SaveQuietlyAsync(job.Record, CancellationToken.None, prune: true).ConfigureAwait(false);
            }

            // In this order: marked stopped, announced, then completed.
            job.MarkFinished();
            Changed?.Invoke(this, new DownloadChange(job));
            job.Finish();
        }
    }

    private async Task<PreviewImageSource?> TryPictureAsync(DownloadJob job, CancellationToken cancellationToken)
    {
        try
        {
            return job.Page is { } page
                ? await source.PictureAsync(page, cancellationToken).ConfigureAwait(false)
                : null;
        }
        catch (Exception ex) when (ex is XxsmException or IOException or UnauthorizedAccessException
                                      or HttpRequestException or OperationCanceledException)
        {
            _logger.Debug(ex, "Could not fetch the preview picture for GameBanana mod {ModId}", job.Record.ModId);

            return null;
        }
    }

    private async Task<string?> StorePictureAsync(GameBananaFetch fetched, CancellationToken cancellationToken)
    {
        if (fetched.Picture is not { } picture)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(fetched.ArchivePath);

        if (directory is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            var bytes = await picture.ReadAsync(cancellationToken).ConfigureAwait(false);
            var path = Path.Combine(directory, "preview" + picture.Extension);

            await File.WriteAllBytesAsync(path, bytes, cancellationToken).ConfigureAwait(false);

            return path;
        }
        catch (Exception ex) when (ex is XxsmException or IOException or UnauthorizedAccessException)
        {
            _logger.Debug(ex, "Could not keep the preview picture for GameBanana mod {ModId}", fetched.Mod.ModId);

            return null;
        }
    }

    private async Task SaveAsync(IReadOnlyList<DownloadRecord> records, CancellationToken cancellationToken)
    {
        // Only the manager prunes: trimming here would lose the paths needed to remove the files.
        using var hold = await HoldListAsync(cancellationToken).ConfigureAwait(false);
        await store.SaveAsync(records, int.MaxValue, cancellationToken).ConfigureAwait(false);
    }

    private async Task SaveQuietlyAsync(DownloadRecord record, CancellationToken cancellationToken, bool prune = false)
    {
        try
        {
            await SaveAsync([record], cancellationToken).ConfigureAwait(false);
            if (prune)
            {
                await PruneAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is XxsmException or IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Could not record the download of GameBanana mod {ModId}", record.ModId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Error(ex, "Could not record the download of GameBanana mod {ModId}, on an error nothing expected", record.ModId);
        }
    }

    private static GameBananaFile FileOf(DownloadRecord record) => new()
    {
        IdRow = record.FileId,
        File = record.FileName,
        Filesize = record.TotalBytes,
    };

    private static GameBananaMod PageOf(DownloadRecord record, GameBananaFile file) => new()
    {
        ModId = record.ModId,
        Name = record.Name,
        Author = record.Author,
        Version = record.Version,
        Description = record.Description,
        Summary = GameBananaText.Summarise(record.Description),
        PageUrl = Uri.TryCreate(record.PageUrl, UriKind.Absolute, out var page)
            ? page
            : new Uri(GameBananaUrl.ForMod(record.ModId)),
        PreviewImageUrl = Uri.TryCreate(record.PictureUrl, UriKind.Absolute, out var picture) ? picture : null,
        DateModifiedTs = record.DateModifiedTs,
        DateModified = record.DateModifiedTs is > 0 and < 253_402_300_800
            ? DateTimeOffset.FromUnixTimeSeconds(record.DateModifiedTs.Value)
            : null,
        Files = [file],
    };
}
