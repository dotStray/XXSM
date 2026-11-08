using Xxsm.Core.GameBanana;
using Xxsm.Packs.Downloads;
using Xxsm.Packs.GameBanana;

namespace Xxsm.Cli.Commands;

internal static partial class ModAddCommand
{

    /// <summary>The archive of a finished download already on the list, when it is the file this run fetches.</summary>
    private static async Task<DownloadContents?> OpenExistingAsync(
        ServiceProvider provider, ModCopies copies, long? fileId, CancellationToken cancellationToken)
    {
        if (copies.Download is not { IsRunning: false } job
            || (fileId is { } wanted && job.Record.FileId != wanted))
        {
            return null;
        }

        return await provider
            .GetRequiredService<IDownloadManager>()
            .OpenAsync(job.Id, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Looks a GameBanana mod up and downloads the file through the download list.</summary>
    private static async Task<DownloadContents> FetchAsync(
        ServiceProvider provider,
        long modId,
        long? fileId,
        string? gameId,
        bool json,
        CancellationToken cancellationToken)
    {
        var page = await provider
            .GetRequiredService<IGameBananaClient>()
            .GetModAsync(modId, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var chosen = fileId is { } wanted
            ? page.Files.FirstOrDefault(file => file.IdRow == wanted)
              ?? throw new GameBananaException(
                  $"That mod has no file {wanted.ToString(CultureInfo.InvariantCulture)}. Its files are: "
                  + string.Join("; ", page.Files.Select(GameBananaMod.Describe)),
                  modId,
                  page.PageUrl)
            : null;

        var downloads = provider.GetRequiredService<IDownloadManager>();

        await downloads.LoadAsync(cancellationToken).ConfigureAwait(false);

        var job = downloads.Start(page, chosen, new DownloadRequest(gameId));
        var progress = new DownloadProgressWriter(json);

        downloads.Progress += progress.OnProgress;

        try
        {
            await using (cancellationToken.Register(() => downloads.Cancel(job.Id)).ConfigureAwait(false))
            {
                await job.Completion.ConfigureAwait(false);
            }
        }
        finally
        {
            downloads.Progress -= progress.OnProgress;
            progress.Done();
        }

        switch (job.State)
        {
            case DownloadState.Ready:
                break;

            case DownloadState.Blocked:
                throw new GameBananaDownloadBlockedException(
                    $"{job.Record.Error} Open {job.Record.PageUrl}, download the file, then run this "
                    + "again with the archive instead of the address.",
                    new Uri(job.Record.PageUrl ?? GameBananaUrl.ForMod(modId)),
                    modId);

            case DownloadState.Cancelled:
                throw new OperationCanceledException();

            default:
                throw new GameBananaException(
                    job.Record.Error ?? "The download did not finish.", modId, page.PageUrl);
        }

        if (job.Record.Error is { Length: > 0 } pictureError)
        {
            CliOutput.WriteError($"The preview picture was not fetched: {pictureError}");
        }

        return await downloads.OpenAsync(job.Id, cancellationToken).ConfigureAwait(false)
            ?? throw new GameBananaException(
                "The download finished but its archive is no longer there.", modId, page.PageUrl);
    }

    /// <summary>Prints a download's progress on one line; silent under <c>--json</c> or when redirected.</summary>
    private sealed class DownloadProgressWriter(bool json)
    {
        private readonly bool _quiet = json || Console.IsOutputRedirected;
        private DateTimeOffset _last = DateTimeOffset.MinValue;
        private bool _wrote;

        public void OnProgress(object? sender, DownloadChange change)
        {
            var now = DateTimeOffset.UtcNow;

            if (_quiet || now - _last < TimeSpan.FromSeconds(1))
            {
                return;
            }

            _last = now;
            _wrote = true;

            var job = change.Job;

            var size = job.TotalBytes is > 0
                ? $"{CliOutput.Bytes(job.Bytes)} of {CliOutput.Bytes(job.TotalBytes.Value)}"
                : CliOutput.Bytes(job.Bytes);

            var rate = job.BytesPerSecond is { } speed ? $"  {CliOutput.Bytes((long)speed)}/s" : string.Empty;

            var left = job.Remaining is { } remaining
                ? $"  {Xxsm.Core.Text.ByteSize.DescribeDuration(remaining)} left"
                : string.Empty;

            Console.Out.Write($"\rDownloading  {size}{rate}{left}        ");
        }

        public void Done()
        {
            if (_wrote)
            {
                Console.Out.WriteLine();
            }
        }
    }
}
