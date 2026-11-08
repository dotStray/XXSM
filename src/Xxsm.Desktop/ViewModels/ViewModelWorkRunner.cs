namespace Xxsm.Desktop.ViewModels;
/// <summary>Runs a view model's asynchronous work so a failure becomes a notice rather than a crash.</summary>
public sealed class ViewModelWorkRunner(INotificationService notifications, ILogger logger)
{
    private readonly ILogger _logger = logger.ForContext<ViewModelWorkRunner>();

    /// <summary>Runs work, reporting any failure as a notice.</summary>
    /// <param name="failureTitle">The headline to show if it fails.</param>
    /// <param name="work">The work.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    /// <returns>True when the work completed, false when it failed or was cancelled.</returns>
    public async Task<bool> RunAsync(
        string failureTitle,
        Func<CancellationToken, Task> work,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureTitle);
        ArgumentNullException.ThrowIfNull(work);

        try
        {
            await work(cancellationToken).ConfigureAwait(true);
            return true;
        }
        catch (OperationCanceledException)
        {
            // Leaving a page mid-load is not a failure.
            return false;
        }
        catch (XxsmException ex)
        {
            _logger.Warning(ex, "{Title} failed", failureTitle);
            notifications.Add(NotificationSeverity.Error, failureTitle, ex.Message);
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or HttpRequestException)
        {
            _logger.Error(ex, "{Title} failed", failureTitle);
            notifications.Add(NotificationSeverity.Error, failureTitle, ex.Message);
            return false;
        }
        catch (Exception ex)
        {
            // A bug of XXSM's: logged in full, and said on screen in the system's words.
            _logger.Error(ex, "{Title} failed on an error nothing expected", failureTitle);
            notifications.Add(NotificationSeverity.Error, failureTitle, ex.Message);
            return false;
        }
    }
}

