using System.Net;
using System.Text.Json.Serialization.Metadata;
using Xxsm.Core.Settings;

namespace Xxsm.Core.GameBanana;

public sealed partial class GameBananaClient
{

    private async Task<T> PageAsync<T>(
        JsonTypeInfo<T> type,
        string cacheKey,
        string path,
        long modId,
        GameBananaSettings options,
        bool refresh,
        CancellationToken cancellationToken) where T : class
    {
        if (!refresh)
        {
            var cached = await _cache
                .ReadAsync(cacheKey, options.CacheLifetime, cancellationToken).ConfigureAwait(false);

            if (cached is not null)
            {
                try
                {
                    if (Deserialise(cached, type, modId) is { } page)
                    {
                        _logger.Debug("Served GameBanana {Path} for mod {ModId} from the cache", path, modId);
                        return page;
                    }
                }
                catch (GameBananaException ex)
                {
                    _logger.Warning(ex, "Ignoring unreadable GameBanana cache entry {CacheKey}", cacheKey);
                }
            }
        }

        var address = new Uri(options.ApiBase, path);

        using var response = await SendAsync(address, options, modId, MetadataTimeout, cancellationToken)
            .ConfigureAwait(false);

        using var reading = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        reading.CancelAfter(MetadataTimeout);

        var mediaType = response.Content.Headers.ContentType?.MediaType;

        if (IsChallenge(response))
        {
            throw NotData(response, body: null, address, modId);
        }

        string body;

        try
        {
            if (response.Content.Headers.ContentLength > MaxAnswerBytes)
            {
                throw new GameBananaException(
                    $"gamebanana.com's answer is larger than {MaxAnswerBytes / (1024 * 1024)} MB, far more than a mod's page; it was not read.",
                    modId,
                    address);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(reading.Token).ConfigureAwait(false);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;

            while ((read = await stream.ReadAsync(chunk, reading.Token).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxAnswerBytes)
                {
                    throw new GameBananaException(
                        $"gamebanana.com's answer is larger than {MaxAnswerBytes / (1024 * 1024)} MB, far more than a mod's page; it was not read.",
                        modId,
                        address);
                }

                buffer.Write(chunk, 0, read);
            }

            body = Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (Exception ex) when (ex is IOException or HttpRequestException && !cancellationToken.IsCancellationRequested)
        {
            throw new GameBananaException(
                $"Could not read gamebanana.com's answer: {ex.Message} Everything else in XXSM still works.",
                modId,
                address,
                ex);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            // This read's own time limit, not the caller's cancel: a failure.
            throw new GameBananaException(
                $"Could not read gamebanana.com's answer: {Describe(ex, MetadataTimeout)} " +
                "Everything else in XXSM still works.",
                modId,
                address,
                ex);
        }

        // Judged by what arrived, not its label: GameBanana's cache serves good data labelled text/html.
        if (!LooksLikeData(body))
        {
            throw NotData(response, body, address, modId);
        }

        if (mediaType is not null && !mediaType.Contains("json", StringComparison.OrdinalIgnoreCase))
        {
            _logger.Debug(
                "GameBanana labelled its answer for {Address} {MediaType} (cache {CacheStatus}); it held data, so it was used",
                address,
                mediaType,
                HeaderOf(response, "cf-cache-status") ?? "(none)");
        }

        var result = Deserialise(body, type, modId)
            ?? throw new GameBananaException(
                $"GameBanana returned nothing at all for mod {modId.ToString(CultureInfo.InvariantCulture)}.",
                modId);

        await _cache.WriteAsync(cacheKey, body, cancellationToken).ConfigureAwait(false);

        return result;
    }

    private async Task<HttpResponseMessage> SendAsync(
        Uri address,
        GameBananaSettings options,
        long? modId,
        TimeSpan attemptTimeout,
        CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            await _pacer.WaitAsync(options.RequestGap, cancellationToken).ConfigureAwait(false);

            HttpStatusCode status;
            string? reason;
            TimeSpan? retryAfter;

            // A timeout per attempt, not per call.
            using var attemptTimeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptTimeoutSource.CancelAfter(attemptTimeout);

            try
            {
                var response = await _http
                    .GetAsync(address, HttpCompletionOption.ResponseHeadersRead, attemptTimeoutSource.Token)
                    .ConfigureAwait(false);

                if (response.IsSuccessStatusCode || IsChallenge(response))
                {
                    return response;
                }

                status = response.StatusCode;
                reason = response.ReasonPhrase;
                retryAfter = RetryAfterOf(response);
                response.Dispose();
            }
            catch (Exception ex) when (
                ex is HttpRequestException
                || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                if (attempt >= MaxAttempts)
                {
                    throw new GameBananaException(
                        $"Could not reach gamebanana.com after " +
                        $"{MaxAttempts.ToString(CultureInfo.InvariantCulture)} attempts: {Describe(ex, attemptTimeout)} " +
                        "Everything else in XXSM still works.",
                        modId,
                        address,
                        ex);
                }

                var pause = RequestPacer.BackoffFor(attempt, null, _jitter());

                _logger.Warning(
                    ex,
                    "Could not reach GameBanana at {Address}; waiting {Seconds:0.0}s before attempt {Next} of {Max}",
                    address,
                    pause.TotalSeconds,
                    attempt + 1,
                    MaxAttempts);

                _pacer.Hold(pause);

                continue;
            }

            // Asked to wait longer than the backoff ceiling: every request is held for that long, and this one fails
            // now.
            if (retryAfter is { } asked && asked > RequestPacer.BackoffCeiling)
            {
                _pacer.Hold(asked);
                _logger.Warning(
                    "GameBanana answered {Status} for {Address} and asked XXSM to wait {Seconds:0}s; holding every request that long",
                    (int)status,
                    address,
                    asked.TotalSeconds);

                throw new GameBananaException(
                    $"GameBanana asked XXSM to wait {WaitWords(asked)} before asking again, so it will. Everything " +
                    "else in XXSM still works.",
                    modId,
                    address);
            }

            if (!ShouldRetry(status) || attempt >= MaxAttempts)
            {
                throw Refused(status, reason, address, modId, attempt);
            }

            var wait = RequestPacer.BackoffFor(attempt, retryAfter, _jitter());

            _logger.Warning(
                "GameBanana answered {Status} for {Address}; waiting {Seconds:0.0}s before attempt {Next} of {Max}",
                (int)status,
                address,
                wait.TotalSeconds,
                attempt + 1,
                MaxAttempts);

            _pacer.Hold(wait);
        }
    }

    private static bool ShouldRetry(HttpStatusCode status) =>
        status is HttpStatusCode.TooManyRequests or HttpStatusCode.RequestTimeout
        || (int)status >= 500;

    private static TimeSpan? RetryAfterOf(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;

        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta;
        }

        return header.Date is { } date && date > DateTimeOffset.UtcNow
            ? date - DateTimeOffset.UtcNow
            : null;
    }
}
