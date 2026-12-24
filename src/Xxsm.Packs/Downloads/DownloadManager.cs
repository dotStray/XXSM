using Xxsm.Packs.GameBanana;

namespace Xxsm.Packs.Downloads;

/// <summary>The default <see cref="IDownloadManager"/>.</summary>
public sealed partial class DownloadManager(
    IGameBananaClient client,
    IGameBananaInstallSource source,
    IDownloadStore store,
    IAppSettingsStore settings,
    IAppPaths paths,
    ILogger logger,
    TimeProvider? time = null) : IDownloadManager, IDisposable
{
    private readonly IAppSettingsStore _settings = settings;
    private readonly ILogger _logger = logger.ForContext<DownloadManager>();
    private readonly string _downloads = paths.DownloadsDirectory;
    private readonly string _listLock = Path.Combine(paths.StateDirectory, "locks", "downloads.lock");
    private readonly TimeProvider _time = time ?? TimeProvider.System;

    private readonly Lock _gate = new();
    private readonly List<DownloadJob> _jobs = [];
    private readonly Dictionary<string, IDisposable> _opened = new(StringComparer.Ordinal);

    private bool _loaded;
    private bool _disposed;

    /// <inheritdoc />
    public event EventHandler<DownloadChange>? Changed;

    /// <inheritdoc />
    public event EventHandler<DownloadChange>? Progress;

    /// <inheritdoc />
    public int PrunedOnLoad { get; private set; }

    /// <inheritdoc />
    public IReadOnlyList<DownloadJob> Jobs
    {
        get
        {
            lock (_gate)
            {
                return [.. _jobs.OrderByDescending(job => job.Record.StartedAt)];
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DownloadJob>> LoadAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_loaded)
            {
                return [.. _jobs.OrderByDescending(job => job.Record.StartedAt)];
            }
        }

        var records = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
        var recovered = new List<DownloadRecord>();

        foreach (var record in records)
        {
            // A Running entry on disk means the application stopped mid-download.
            var restored = record.IsRunning
                ? record with
                {
                    State = DownloadState.Cancelled,
                    Error = "XXSM closed before this finished.",
                    FinishedAt = record.FinishedAt ?? _time.GetUtcNow(),
                }
                : record;

            if (!ReferenceEquals(restored, record))
            {
                recovered.Add(restored);
            }

            lock (_gate)
            {
                if (!_jobs.Any(job => job.Id == restored.Id))
                {
                    _jobs.Add(new DownloadJob(restored, _time));
                }
            }
        }

        lock (_gate)
        {
            _loaded = true;
        }

        if (recovered.Count > 0)
        {
            await SaveAsync(recovered, cancellationToken).ConfigureAwait(false);
        }

        PrunedOnLoad = await PruneAsync(cancellationToken).ConfigureAwait(false);

        return Jobs;
    }

    /// <inheritdoc />
    public DownloadJob Start(
        GameBananaMod page, GameBananaFile? file = null, DownloadRequest request = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ObjectDisposedException.ThrowIf(_disposed, this);

        var chosen = page.FileToTake(file);

        var record = new DownloadRecord
        {
            Id = Guid.NewGuid().ToString("n"),
            ModId = page.ModId,
            Name = page.Name ?? chosen.File,
            Author = page.Author,
            Version = page.Version,
            Description = page.Description,
            PageUrl = page.PageUrl.AbsoluteUri,
            PictureUrl = page.PreviewImageUrl?.AbsoluteUri,
            DateModifiedTs = page.DateModifiedTs,
            FileId = chosen.IdRow,
            FileName = chosen.File,
            TotalBytes = chosen.Filesize is > 0 ? chosen.Filesize : null,
            Bytes = 0,
            State = DownloadState.Running,
            StartedAt = _time.GetUtcNow(),
            GameId = request.GameId,
            TargetVariantId = request.TargetVariantId,
            TargetDisplayName = request.TargetDisplayName,
        };

        var job = new DownloadJob(record, _time)
        {
            Cancellation = new CancellationTokenSource(),
            Page = page,
            File = chosen,
        };

        lock (_gate)
        {
            // For equal timestamps the store puts the newest addition first.
            _jobs.Insert(0, job);
        }

        Changed?.Invoke(this, new DownloadChange(job));

        _ = RunAsync(job);

        return job;
    }

    /// <inheritdoc />
    public Task WhenIdleAsync()
    {
        List<Task> running;

        lock (_gate)
        {
            running = [.. _jobs.Where(job => !job.HasCompleted).Select(job => job.Completion)];
        }

        return Task.WhenAll(running);
    }

    /// <inheritdoc />
    public bool Cancel(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        DownloadJob? job;

        lock (_gate)
        {
            job = _jobs.FirstOrDefault(entry => entry.Id == id && entry.IsRunning);
        }

        if (job?.Cancellation is not { } cancellation)
        {
            return false;
        }

        _logger.Information("Cancelling the download of GameBanana mod {ModId}", job.Record.ModId);

        cancellation.Cancel();

        return true;
    }

    /// <inheritdoc />
    public int CancelAll()
    {
        List<string> running;

        lock (_gate)
        {
            running = [.. _jobs.Where(entry => entry.IsRunning).Select(entry => entry.Id)];
        }

        return running.Count(Cancel);
    }

    /// <inheritdoc />
    public async Task<DownloadJob?> RetryAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        DownloadJob? existing;

        lock (_gate)
        {
            existing = _jobs.FirstOrDefault(entry => entry.Id == id);
        }

        if (existing is null)
        {
            return null;
        }

        var page = await client
            .GetModAsync(existing.Record.ModId, refresh: true, cancellationToken)
            .ConfigureAwait(false);

        var file = existing.Record.FileId is { } wanted
            ? page.Files.FirstOrDefault(entry => entry.IdRow == wanted)
            : null;

        // The file has gone and the page offers several: the user chooses, not a retry.
        if (file is null && existing.Record.FileId is not null && page.HasFileChoice)
        {
            throw new GameBananaException(
                $"{existing.Record.FileName ?? "The file this download was for"} is no longer on the "
                + $"GameBanana page of '{page.Name ?? GameBananaUrl.ForMod(page.ModId)}', which now has "
                + $"{page.Files.Count.ToString(CultureInfo.InvariantCulture)} files. Add the mod again "
                + "from its address to choose one.",
                page.ModId,
                page.PageUrl);
        }

        return Start(
            page,
            file,
            new DownloadRequest(
                existing.Record.GameId,
                existing.Record.TargetVariantId,
                existing.Record.TargetDisplayName));
    }

    /// <inheritdoc />
    public async Task<DownloadContents?> OpenAsync(
        string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        try
        {
            using var hold = await HoldListAsync(cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                var job = _jobs.FirstOrDefault(entry => entry.Id == id);
                if (_disposed || job?.Record is not { ArchivePath: { Length: > 0 } archive } record
                    || !UntrustedLocation.IsRegularFile(archive))
                {
                    return null;
                }

                // Review can need the path until installation; a dismissed card sends no close signal.
                if (!_opened.ContainsKey(id))
                {
                    _opened.Add(id, File.OpenHandle(archive, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));
                }

                var file = job.File ?? FileOf(record);
                var page = job.Page ?? PageOf(record, file);

                var picture = job.Picture
                    ?? (record.PicturePath is { Length: > 0 } path && File.Exists(path)
                        ? PreviewImageSource.FromFile(path)
                        : null);

                return new DownloadContents(record, page, file, picture, archive);
            }
        }
        catch (Exception ex) when (ex is ModOperationException or IOException or UnauthorizedAccessException)
        {
            _logger.Warning(ex, "Could not open the archive of download {Id}", id);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<DownloadJob?> MarkInstalledAsync(
        string id, string? installedPath = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        DownloadJob? job;

        lock (_gate)
        {
            job = _jobs.FirstOrDefault(entry => entry.Id == id);
        }

        if (job is null)
        {
            return null;
        }

        var previous = job.Record;
        var installed = previous with
        {
            State = DownloadState.Installed,
            ArchivePath = null,
            PicturePath = null,
            InstalledPath = installedPath,
            FinishedAt = previous.FinishedAt ?? _time.GetUtcNow(),
        };

        // Quietly: the mod is installed by now, and must not be reported failed nor lose its Undo.
        try
        {
            using var hold = await HoldListAsync(cancellationToken).ConfigureAwait(false);
            var records = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await store.SaveAsync([installed], int.MaxValue, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.Warning(ex, "Could not record the installation of download {Id}", id);
            }

            MarkInstalled();
            DiscardUnreferenced(records.Where(record => record.Id == id).Append(previous),
                records.Where(record => record.Id != id));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.Warning(ex, "Could not clean up installed download {Id}", id);
            MarkInstalled();
        }

        Changed?.Invoke(this, new DownloadChange(job));

        return job;

        void MarkInstalled()
        {
            lock (_gate)
            {
                job.Picture = null;
                job.Record = installed;
                ReleaseArchive(id);
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> ForgetAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        cancellationToken.ThrowIfCancellationRequested();

        DownloadJob? job;

        lock (_gate)
        {
            job = _jobs.FirstOrDefault(entry => entry.Id == id);
        }

        if (job is null)
        {
            return false;
        }

        // Marked first so its last write is skipped, then waited for so a write under way lands first.
        job.Forget();
        job.Cancellation?.Cancel();
        await job.Completion.WaitAsync(cancellationToken).ConfigureAwait(false);

        using (await HoldListAsync(cancellationToken).ConfigureAwait(false))
        {
            var records = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
            var remaining = await store.RemoveAsync([id], cancellationToken).ConfigureAwait(false);
            lock (_gate)
            {
                _jobs.Remove(job);
                ReleaseArchive(id);
            }

            DiscardUnreferenced(records.Where(record => record.Id == id).Append(job.Record), remaining);
        }

        Changed?.Invoke(this, new DownloadChange(job));

        return true;
    }

    /// <inheritdoc />
    public async Task<int> PruneAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(false);
        var keepFor = settings.GameBanana.KeepDownloads;
        var keepCount = settings.GameBanana.DownloadHistoryCount;
        var now = _time.GetUtcNow();

        var expired = new List<DownloadJob>();

        using (await HoldListAsync(cancellationToken).ConfigureAwait(false))
        {
            // An install or another prune may have got here first, including in the other process.
            var records = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
            var removed = new List<DownloadRecord>();
            for (var index = 0; index < records.Count; index++)
            {
                var record = records[index];
                var age = now - (record.FinishedAt ?? record.StartedAt);
                if (record.IsRunning || (age <= keepFor && index < keepCount))
                {
                    continue;
                }

                DownloadJob? job;
                lock (_gate)
                {
                    // Never prune a download in flight; asked of the completion, not the flag, on purpose.
                    job = _jobs.FirstOrDefault(entry => entry.Id == record.Id);
                    if (job is not { HasCompleted: true } || _opened.ContainsKey(job.Id))
                    {
                        continue;
                    }
                }

                if (!IsInUse(record.ArchivePath))
                {
                    expired.Add(job);
                    removed.Add(record);
                }
            }

            if (expired.Count == 0)
            {
                return 0;
            }

            var remaining = await store.RemoveAsync([.. expired.Select(job => job.Id)], cancellationToken)
                .ConfigureAwait(false);

            lock (_gate)
            {
                foreach (var job in expired)
                {
                    _jobs.Remove(job);
                }
            }

            DiscardUnreferenced(removed, remaining);
        }

        _logger.Information(
            "Removed {Count} download(s) from the list: older than {Days} day(s), or past the newest {Keep}",
            expired.Count,
            keepFor.TotalDays,
            keepCount);

        foreach (var job in expired)
        {
            Changed?.Invoke(this, new DownloadChange(job));
        }

        return expired.Count;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        List<DownloadJob> running;

        lock (_gate)
        {
            running = [.. _jobs.Where(job => !job.HasCompleted)];
            foreach (var handle in _opened.Values)
            {
                handle.Dispose();
            }

            _opened.Clear();
        }

        foreach (var job in running)
        {
            job.Cancellation?.Cancel();
        }
    }

    private void ReleaseArchive(string id)
    {
        if (_opened.Remove(id, out var handle))
        {
            handle.Dispose();
        }
    }

    private bool IsInUse(string? archive)
    {
        if (string.IsNullOrWhiteSpace(archive) || !UntrustedLocation.IsSameOrUnderExactly(_downloads, archive)
            || !UntrustedLocation.IsRegularFile(archive))
        {
            return false;
        }

        try
        {
            using var handle = File.OpenHandle(archive, FileMode.Open, FileAccess.Read, FileShare.None);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.Debug(ex, "Keeping a downloaded archive that may be in use: {Path}", archive);
            return true;
        }
    }

    private async Task<IDisposable> HoldListAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return await FileLock.AcquireAsync(_listLock, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(
                $"Could not lock the download list at '{PathDisplay.Show(store.Path)}': {ex.Message}", _listLock, ex);
        }
    }

    private void DiscardUnreferenced(IEnumerable<DownloadRecord> removed, IEnumerable<DownloadRecord> remaining)
    {
        static IEnumerable<string> Files(IEnumerable<DownloadRecord> records) =>
            records.SelectMany(record => new[] { record.ArchivePath, record.PicturePath }).OfType<string>();

        var kept = remaining.Concat(Jobs.Select(job => job.Record));
        foreach (var path in Files(removed).Except(Files(kept), PathComparer.Instance))
        {
            Discard(path);
        }
    }

    private void Discard(string? path)
    {
        if (path is not { Length: > 0 })
        {
            return;
        }

        // Only ever a file inside XXSM's own downloads folder: the list can be edited by hand.
        if (!UntrustedLocation.IsSameOrUnderExactly(_downloads, path))
        {
            _logger.Warning("Not removing {Path}: it is not in XXSM's downloads folder {Downloads}", path, _downloads);
            return;
        }

        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            GameBananaFetch.RemoveEmptyFolder(Path.GetDirectoryName(path), _logger);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // File.Delete on purpose: XXSM's own cache, not user content.
            _logger.Debug(ex, "Could not remove the downloaded file {Path}", path);
        }
    }

    /// <summary>Reports progress on the thread that read the bytes, rather than posting it elsewhere.</summary>
    /// <remarks><see cref="Progress{T}"/> would queue reports to arrive after the download finished.</remarks>
    private sealed class Relay(Action<GameBananaDownloadProgress> report)
        : IProgress<GameBananaDownloadProgress>
    {
        public void Report(GameBananaDownloadProgress value) => report(value);
    }
}
