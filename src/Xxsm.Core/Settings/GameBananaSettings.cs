namespace Xxsm.Core.Settings;

/// <summary>What pasting a GameBanana address onto a mod that is already installed does by default.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<GameBananaPasteAction>))]
public enum GameBananaPasteAction
{
    /// <summary>Show what GameBanana says beside what the mod has, and take only what is ticked. The default.</summary>
    [JsonStringEnumMemberName("ask")]
    Ask = 0,

    /// <summary>Fill in the fields that are empty and leave everything the user typed alone.</summary>
    [JsonStringEnumMemberName("fillBlanks")]
    FillBlanks,

    /// <summary>Keep the address and fetch nothing.</summary>
    [JsonStringEnumMemberName("saveOnly")]
    SaveOnly,
}

/// <summary>Everything about talking to GameBanana, behind one switch that starts off.</summary>
/// <remarks>A <c>bool?</c> here means "not written, use the default": read it through the resolved property.</remarks>
public sealed record GameBananaSettings
{
    /// <summary>Every default: the master switch off, and nothing else chosen.</summary>
    public static GameBananaSettings Default { get; } = new();

    /// <summary>The application's own API address, used when the file names none.</summary>
    public const string DefaultApiBaseUrl = "https://gamebanana.com/apiv11/";

    /// <summary>Whether XXSM may contact GameBanana at all. Off until the user says otherwise.</summary>
    [JsonPropertyName("enabled")]
    public bool Enabled { get; init; }

    /// <summary>Whether a mod installed from an address is filled in from its page. Default on.</summary>
    [JsonPropertyName("fetchOnInstall")]
    public bool? FetchOnInstall { get; init; }

    /// <summary>Whether <em>Add mod</em> offers <em>From GameBanana…</em>. Default on.</summary>
    [JsonPropertyName("addFromUrl")]
    public bool? AddFromUrl { get; init; }

    /// <summary>Whether pasting on a character page with nothing focused starts a look-up. Default on.</summary>
    [JsonPropertyName("pasteStartsLookup")]
    public bool? PasteStartsLookup { get; init; }

    /// <summary>What a look-up on an installed mod does. Default <see cref="GameBananaPasteAction.Ask"/>.</summary>
    [JsonPropertyName("pasteIntoExisting")]
    public GameBananaPasteAction PasteIntoExisting { get; init; }

    /// <summary>Whether a mod's preview picture is downloaded along with its words. Default on.</summary>
    [JsonPropertyName("downloadPictures")]
    public bool? DownloadPictures { get; init; }

    /// <summary>Whether the background update checker runs. Off by default.</summary>
    [JsonPropertyName("checkForUpdates")]
    public bool CheckForUpdates { get; init; }

    /// <summary>How often the checker runs, in hours. Default 24, as the specification says.</summary>
    [JsonPropertyName("checkIntervalHours")]
    public double? CheckIntervalHours { get; init; }

    /// <summary>How long a fetched page stays usable from disk, in hours. Default 6, at least 1.</summary>
    [JsonPropertyName("cacheHours")]
    public double? CacheHours { get; init; }

    /// <summary>Seconds between two requests to GameBanana. Default 1, and never less.</summary>
    [JsonPropertyName("secondsBetweenRequests")]
    public double? SecondsBetweenRequests { get; init; }

    /// <summary>How many days a finished download, and its archive, stays on the list. Default 7.</summary>
    [JsonPropertyName("keepDownloadsDays")]
    public double? KeepDownloadsDays { get; init; }

    /// <summary>How many downloads the list keeps at most, newest first. Default 50.</summary>
    [JsonPropertyName("downloadHistory")]
    public int? DownloadHistory { get; init; }

    /// <summary>Whether GameBanana developer tools are offered; only set by hand in this file.</summary>
    [JsonPropertyName("developerTools")]
    public bool DeveloperTools { get; init; }

    /// <summary>The API address, so a future API version is a settings change.</summary>
    [JsonPropertyName("apiBaseUrl")]
    public string? ApiBaseUrl { get; init; }

    /// <summary>Keys written by a different version of XXSM, preserved verbatim.</summary>
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extensions { get; set; }

    /// <summary>Whether a mod installed from an address is filled in from its page.</summary>
    [JsonIgnore]
    public bool FetchOnInstallOrDefault => FetchOnInstall ?? true;

    /// <summary>Whether <em>Add mod</em> offers <em>From GameBanana…</em>.</summary>
    [JsonIgnore]
    public bool AddFromUrlOrDefault => AddFromUrl ?? true;

    /// <summary>Whether a paste with nothing focused starts a look-up.</summary>
    [JsonIgnore]
    public bool PasteStartsLookupOrDefault => PasteStartsLookup ?? true;

    /// <summary>Whether a preview picture is downloaded with a look-up.</summary>
    [JsonIgnore]
    public bool DownloadPicturesOrDefault => DownloadPictures ?? true;

    /// <summary>How often the checker runs, clamped to something a site can live with.</summary>
    [JsonIgnore]
    public TimeSpan CheckInterval =>
        TimeSpan.FromHours(Clamp(CheckIntervalHours, 24, 1, 24 * 30));

    /// <summary>How long a fetched page stays usable from disk. Zero means never cache.</summary>
    [JsonIgnore]
    public TimeSpan CacheLifetime => TimeSpan.FromHours(Clamp(CacheHours, 6, MinimumCacheHours, 24 * 7));

    /// <summary>The shortest gap between two requests.</summary>
    [JsonIgnore]
    public TimeSpan RequestGap => TimeSpan.FromSeconds(
        Clamp(SecondsBetweenRequests, MinimumSecondsBetweenRequests, MinimumSecondsBetweenRequests, MaximumSecondsBetweenRequests));

    /// <summary>The shortest wait between two requests anyone can set: one second.</summary>
    public const double MinimumSecondsBetweenRequests = 1;

    /// <summary>The longest wait between two requests that can be set.</summary>
    public const double MaximumSecondsBetweenRequests = 60;

    /// <summary>The least time a fetched page is kept, so a look-up is never asked twice in a row.</summary>
    public const double MinimumCacheHours = 1;

    /// <summary>How long a finished download stays on the list, at least a day.</summary>
    [JsonIgnore]
    public TimeSpan KeepDownloads => TimeSpan.FromDays(Clamp(KeepDownloadsDays, 7, 1, 365));

    /// <summary>How many downloads the list keeps at most.</summary>
    [JsonIgnore]
    public int DownloadHistoryCount => (int)Clamp(DownloadHistory, 50, 5, 500);

    /// <summary>The API address ending in a slash; an address that is not absolute http(s) is ignored.</summary>
    [JsonIgnore]
    public Uri ApiBase =>
        Uri.TryCreate(ApiBaseUrl?.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https"
            ? (uri.AbsoluteUri.EndsWith('/') ? uri : new Uri(uri.AbsoluteUri + "/"))
            : new Uri(DefaultApiBaseUrl);

    private static double Clamp(double? value, double fallback, double min, double max) =>
        value is { } chosen && double.IsFinite(chosen) ? Math.Clamp(chosen, min, max) : fallback;
}

