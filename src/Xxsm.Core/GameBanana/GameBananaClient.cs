using Xxsm.Core.Settings;

namespace Xxsm.Core.GameBanana;

/// <summary>The default <see cref="IGameBananaClient"/>.</summary>
/// <remarks>
/// The <c>HttpClient</c> must have no timeout of its own: this class times metadata and downloads differently.
/// Settings are read on every call, so the master switch and the rate apply at once.
/// </remarks>
public sealed partial class GameBananaClient : IGameBananaClient
{
    /// <summary>The largest download taken when GameBanana gives no size: 4 GB.</summary>
    private const long MaxDownloadBytes = 4L * 1024 * 1024 * 1024;

    /// <summary>The largest JSON answer read: 8 MB.</summary>
    private const long MaxAnswerBytes = 8L * 1024 * 1024;

    /// <summary>How long a metadata request may take.</summary>
    public static TimeSpan MetadataTimeout { get; } = TimeSpan.FromSeconds(30);

    /// <summary>How long a download may take.</summary>
    public static TimeSpan DownloadTimeout { get; } = TimeSpan.FromMinutes(30);

    /// <summary>How many times a refused request is tried altogether.</summary>
    public const int MaxAttempts = 4;

    /// <summary>How many bytes a download reports progress in.</summary>
    private const long ProgressStep = 1024 * 1024;

    private readonly HttpClient _http;
    private readonly IGameBananaCache _cache;
    private readonly IAppSettingsStore _settings;
    private readonly ILogger _logger;
    private readonly RequestPacer _pacer;
    private readonly Func<double> _jitter;

    /// <summary>Creates the client.</summary>
    /// <param name="http">The client to use, with its <c>User-Agent</c> set and no timeout.</param>
    /// <param name="cache">The on-disk response cache.</param>
    /// <param name="settings">Read on every call for the master switch, the rate and the API address.</param>
    /// <param name="logger">Structured log sink.</param>
    /// <param name="time">Supplies "now" for the pacer.</param>
    /// <param name="delay">How to wait between requests.</param>
    /// <param name="jitter">Supplies the 0..1 spread applied to a backoff; <c>Random.Shared</c> when null.</param>
    public GameBananaClient(
        HttpClient http,
        IGameBananaCache cache,
        IAppSettingsStore settings,
        ILogger logger,
        TimeProvider? time = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<double>? jitter = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        _http = http;
        _cache = cache;
        _settings = settings;
        _logger = logger.ForContext<GameBananaClient>();
        _pacer = new RequestPacer(time, delay);
        _jitter = jitter ?? (() => Random.Shared.NextDouble());
    }

    /// <inheritdoc />
    public async Task<GameBananaMod> GetModAsync(
        long modId, bool refresh = false, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(modId);

        var options = await ReadOptionsAsync(modId, cancellationToken).ConfigureAwait(false);

        var profileBody = await BodyAsync(
            IGameBananaCache.ProfileKey(modId),
            $"Mod/{modId.ToString(CultureInfo.InvariantCulture)}/ProfilePage",
            modId,
            options,
            refresh,
            cancellationToken).ConfigureAwait(false);

        var profile = Deserialise(profileBody, CoreJsonContext.Default.GameBananaProfilePage, modId)
            ?? throw new GameBananaException(
                $"GameBanana returned nothing at all for mod {modId.ToString(CultureInfo.InvariantCulture)}.",
                modId);

        IReadOnlyList<GameBananaFile>? files = null;

        if ((profile.Files?.Count ?? 0) == 0 && profile is { IsTrashed: not true, IsWithheld: not true })
        {
            var downloadBody = await BodyAsync(
                IGameBananaCache.DownloadKey(modId),
                $"Mod/{modId.ToString(CultureInfo.InvariantCulture)}/DownloadPage",
                modId,
                options,
                refresh,
                cancellationToken).ConfigureAwait(false);

            files = Deserialise(downloadBody, CoreJsonContext.Default.GameBananaDownloadPage, modId)?.Files;
        }

        var mod = GameBananaMod.From(profile, modId, files);

        _logger.Information(
            "Read GameBanana mod {ModId}: {Name} by {Author}, {Files} file(s)",
            mod.ModId,
            mod.Name ?? "(unnamed)",
            mod.Author ?? "(unknown)",
            mod.Files.Count);

        return mod;
    }

    /// <inheritdoc />
    public async Task WaitForTurnAsync(CancellationToken cancellationToken = default)
    {
        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(false);

        await _pacer.WaitAsync(settings.GameBanana.RequestGap, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<int> ForgetAsync(long? modId = null, CancellationToken cancellationToken = default) =>
        _cache.ForgetAsync(modId, cancellationToken);

    private static string Megabytes(long bytes) =>
        $"{(bytes / (1024.0 * 1024.0)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} MB";

    private async Task<GameBananaSettings> ReadOptionsAsync(long? modId, CancellationToken cancellationToken)
    {
        var settings = await _settings.ReadAsync(cancellationToken).ConfigureAwait(false);

        return settings.GameBanana.Enabled
            ? settings.GameBanana
            : throw new GameBananaDisabledException(modId);
    }

    private static string WaitWords(TimeSpan wait) => wait.TotalMinutes >= 1.5
        ? $"{Math.Round(wait.TotalMinutes).ToString(CultureInfo.InvariantCulture)} minutes"
        : $"{Math.Round(wait.TotalSeconds).ToString(CultureInfo.InvariantCulture)} seconds";

    private static string Describe(Exception ex, TimeSpan attemptTimeout) => ex is OperationCanceledException
        ? $"it did not answer within {Duration(attemptTimeout)}."
        : ex.Message;

    private static string Duration(TimeSpan limit)
    {
        var (count, unit) = limit.TotalSeconds >= 60 && limit.TotalSeconds % 60 == 0
            ? ((int)limit.TotalMinutes, "minute")
            : ((int)limit.TotalSeconds, "second");

        return $"{count.ToString(CultureInfo.InvariantCulture)} {unit}{(count == 1 ? string.Empty : "s")}";
    }

    private static readonly string[] WindowsDeviceNames =
    [
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    ];
}
