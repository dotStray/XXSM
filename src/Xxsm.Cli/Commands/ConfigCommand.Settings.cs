namespace Xxsm.Cli.Commands;

internal static partial class ConfigCommand
{

    private static Command CreateSet()
    {
        var game = CliOptions.Option<string?>("--game", "The game to change. Required for --mods and --skin-display.");

        var mods = CliOptions.Option<string?>("--mods",
            "The game's Mods folder. Other commands fall back to it when --mods is omitted.");

        var skinDisplay = CliOptions.Option<SkinDisplayMode?>("--skin-display",
            "Whether skins share a tile with their base character or get their own.");

        var theme = CliOptions.Option<AppTheme?>("--theme", "Colour scheme for the desktop app.");

        var showStudio = CliOptions.Option<bool?>("--show-pack-studio",
            "Show Pack Studio in the desktop app's rail (true or false). The 'xxsm studio' commands work either way.");

        var checkUpdates = CliOptions.Option<bool?>("--check-for-updates",
            "Let the desktop app ask GitHub at start and daily whether a newer XXSM is out (true or false). " +
                          "It never downloads anything.");

        var resetColumns = new Option<string?>("--reset-column-widths")
        {
            Description = "Forget the column widths set by dragging or double-clicking in the desktop app's tables, " +
                          "so each goes back to its own. Name a table (studio, mods) for that one only.",
            Arity = ArgumentArity.ZeroOrOne,
            HelpName = "table",
        };

        var ambiguity = CliOptions.Option<int?>("--ambiguity-threshold",
            "How many characters a hash may span before auto-sort ignores it.");

        var minScore = CliOptions.Option<int?>("--min-score",
            "The score auto-sort requires before it will file a mod at all.");

        var marginRatio = CliOptions.Option<double?>("--margin-ratio",
            "How far the best match must beat the runner-up before it is trusted.");

        var confidenceCeiling = CliOptions.Option<double?>("--confidence-ceiling",
            "The confidence cap applied when auto-sort had to guess which outfit.");

        var resetSort = CliOptions.Option<bool>("--reset-sort",
            "Put every auto-sort constant back to its measured default.");

        var gameBanana = CliOptions.Option<bool?>("--gamebanana",
            "Let XXSM look mods up on GameBanana (true or false). Off by default; "
                          + "with it off, nothing here contacts the site at all.");

        var gbFetchOnInstall = CliOptions.Option<bool?>("--gamebanana-fetch-on-install",
            "Fill a mod installed from an address in from its page (true or false).");

        var gbAddFromUrl = CliOptions.Option<bool?>("--gamebanana-add-from-url",
            "Offer 'From GameBanana…' in the desktop app's Add mod menu (true or false).");

        var gbPaste = CliOptions.Option<bool?>("--gamebanana-paste",
            "Let a paste on a character page start a look-up (true or false).");

        var gbPasteInto = CliOptions.Option<GameBananaPasteAction?>("--gamebanana-paste-into-existing",
            "What a look-up on a mod you already have does: ask, fillBlanks or saveOnly.");

        var gbPictures = CliOptions.Option<bool?>("--gamebanana-pictures",
            "Download a mod's preview picture along with its words (true or false).");

        var gbCheckUpdates = CliOptions.Option<bool?>("--gamebanana-check-updates",
            "Check installed mods against their pages in the background (true or false).");

        var gbInterval = CliOptions.Option<double?>("--gamebanana-check-interval",
            "How many hours between update checks. 24 by default.");

        var gbCacheHours = CliOptions.Option<double?>("--gamebanana-cache-hours",
            "How many hours a fetched page stays usable from disk. 6 by default, 1 at least.");

        var gbKeepDownloads = CliOptions.Option<double?>("--gamebanana-keep-downloads-days",
            "How many days a finished download stays on the list before its archive is "
                + "removed. 7 by default.");

        var gbHistory = CliOptions.Option<int?>("--gamebanana-download-history",
            "How many downloads the list keeps at most, newest first. 50 by default.");

        var gbRate = CliOptions.Option<double?>("--gamebanana-seconds-between-requests",
            "How many seconds XXSM waits between two requests. 1 by default, and 1 at least: longer is allowed.");

        var gbApi = CliOptions.Option<string?>("--gamebanana-api",
            "The API address, so a future API version is a settings change, not a new build.");

        var pin = CliOptions.Option<string?>("--pin",
            "Pin a character to the top of the grid, by internal name. Requires --game.");

        var unpin = CliOptions.Option<string?>("--unpin", "Unpin a character, by internal name. Requires --game.");

        return new Command("set", "Change a setting.")
        {
            game,
            mods,
            skinDisplay,
            theme,
            showStudio,
            checkUpdates,
            resetColumns,
            ambiguity,
            minScore,
            marginRatio,
            confidenceCeiling,
            resetSort,
            gameBanana,
            gbFetchOnInstall,
            gbAddFromUrl,
            gbPaste,
            gbPasteInto,
            gbPictures,
            gbCheckUpdates,
            gbInterval,
            gbCacheHours,
            gbKeepDownloads,
            gbHistory,
            gbRate,
            gbApi,
            pin,
            unpin,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<IAppSettingsStore>();

            var gameId = parse.GetValue(game);
            var modsDirectory = parse.GetValue(mods);
            var skin = parse.GetValue(skinDisplay);
            var chosenTheme = parse.GetValue(theme);
            var chosenShowStudio = parse.GetValue(showStudio);
            var chosenCheckUpdates = parse.GetValue(checkUpdates);
            // Given without a table, the option resets them all; its value is then null.
            var resetWidths = parse.GetResult(resetColumns) is not null;
            var resetTable = parse.GetValue(resetColumns) is { } named && !string.IsNullOrWhiteSpace(named) ? named.Trim() : null;
            var reset = parse.GetValue(resetSort);
            var pinName = parse.GetValue(pin);
            var unpinName = parse.GetValue(unpin);

            // Only what was given: the rest keeps what the file says.
            GameBananaSettings ApplyGameBanana(GameBananaSettings current) => current with
            {
                Enabled = parse.GetValue(gameBanana) ?? current.Enabled,
                FetchOnInstall = parse.GetValue(gbFetchOnInstall) ?? current.FetchOnInstall,
                AddFromUrl = parse.GetValue(gbAddFromUrl) ?? current.AddFromUrl,
                PasteStartsLookup = parse.GetValue(gbPaste) ?? current.PasteStartsLookup,
                PasteIntoExisting = parse.GetValue(gbPasteInto) ?? current.PasteIntoExisting,
                DownloadPictures = parse.GetValue(gbPictures) ?? current.DownloadPictures,
                CheckForUpdates = parse.GetValue(gbCheckUpdates) ?? current.CheckForUpdates,
                CheckIntervalHours = parse.GetValue(gbInterval) ?? current.CheckIntervalHours,
                CacheHours = parse.GetValue(gbCacheHours) ?? current.CacheHours,
                KeepDownloadsDays = parse.GetValue(gbKeepDownloads) ?? current.KeepDownloadsDays,
                DownloadHistory = parse.GetValue(gbHistory) ?? current.DownloadHistory,
                SecondsBetweenRequests = parse.GetValue(gbRate) ?? current.SecondsBetweenRequests,
                ApiBaseUrl = parse.GetValue(gbApi) ?? current.ApiBaseUrl,
            };

            var changedGameBanana =
                parse.GetValue(gameBanana) is not null
                || parse.GetValue(gbFetchOnInstall) is not null
                || parse.GetValue(gbAddFromUrl) is not null
                || parse.GetValue(gbPaste) is not null
                || parse.GetValue(gbPasteInto) is not null
                || parse.GetValue(gbPictures) is not null
                || parse.GetValue(gbCheckUpdates) is not null
                || parse.GetValue(gbInterval) is not null
                || parse.GetValue(gbCacheHours) is not null
                || parse.GetValue(gbKeepDownloads) is not null
                || parse.GetValue(gbHistory) is not null
                || parse.GetValue(gbRate) is not null
                || parse.GetValue(gbApi) is not null;

            var thresholds = new SortThresholdSettings
            {
                AmbiguityThreshold = parse.GetValue(ambiguity),
                MinScore = parse.GetValue(minScore),
                MarginRatio = parse.GetValue(marginRatio),
                DefaultVariantConfidenceCeiling = parse.GetValue(confidenceCeiling),
            };

            var changedAnything = modsDirectory is not null || skin is not null
                                                            || chosenTheme is not null || reset
                                                            || chosenShowStudio is not null || resetWidths
                                                            || chosenCheckUpdates is not null
                                                            || !thresholds.IsDefault
                                                            || changedGameBanana
                                                            || pinName is not null || unpinName is not null;

            if (!changedAnything)
            {
                throw new SettingsLoadException(
                    "Nothing to change. Give at least one option — run 'xxsm config set --help' " +
                    "to see them, or 'xxsm config show' to see what is set now.");
            }

            if ((modsDirectory is not null || skin is not null || pinName is not null || unpinName is not null)
                && string.IsNullOrWhiteSpace(gameId))
            {
                throw new SettingsLoadException(
                    "--mods, --skin-display, --pin and --unpin are per-game settings, so --game is " +
                    "required with them.");
            }

            if (modsDirectory is { Length: > 0 })
            {
                var probe = await provider
                    .GetRequiredService<IModsFolderProbe>()
                    .ProbeAsync(PathComparer.Resolve(modsDirectory), cancellationToken)
                    .ConfigureAwait(false);

                if (!probe.IsUsable)
                {
                    throw new SettingsLoadException(
                        $"'{PathDisplay.Show(probe.Path)}' will not work as a Mods folder. {probe.Summary} " +
                        "Nothing has been saved.");
                }

                modsDirectory = probe.Path;
                CliOutput.WriteError(probe.Summary);
            }

            if (chosenTheme is not null || reset || !thresholds.IsDefault || chosenShowStudio is not null
                || resetWidths || changedGameBanana || chosenCheckUpdates is not null)
            {
                await store.UpdateAsync(
                    current =>
                    {
                        var changed = current with
                        {
                            Theme = chosenTheme ?? current.Theme,
                            ShowPackStudio = chosenShowStudio ?? current.ShowPackStudio,
                            UpdateCheckOff = chosenCheckUpdates is { } check ? !check : current.UpdateCheckOff,
                            Sort = reset ? SortThresholdSettings.Default : Combine(current.Sort, thresholds),
                            GameBanana = changedGameBanana ? ApplyGameBanana(current.GameBanana) : current.GameBanana,
                        };

                        return resetWidths ? changed.WithoutColumnWidths(resetTable) : changed;
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            if (gameId is { Length: > 0 }
                && (modsDirectory is not null || skin is not null || pinName is not null || unpinName is not null))
            {
                await store.UpdateGameAsync(
                    gameId,
                    current => current with
                    {
                        ModsDirectory = modsDirectory ?? current.ModsDirectory,
                        SkinDisplayMode = skin ?? current.SkinDisplayMode,
                        PinnedCharacters = ApplyPin(current.PinnedCharacters, pinName, unpinName),
                    },
                    cancellationToken).ConfigureAwait(false);
            }

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new ConfigSavedReport(store.SettingsPath));
            }

            Console.Out.WriteLine($"Saved to {PathDisplay.Show(store.SettingsPath)}");
            return 0;
        });
    }

    /// <summary>Adds or removes one name from a game's pinned-characters list.</summary>
    private static IReadOnlyList<string> ApplyPin(
        IReadOnlyList<string> current, string? pin, string? unpin)
    {
        if (pin is null && unpin is null)
        {
            return current;
        }

        var pinned = new List<string>(current);

        if (unpin is { Length: > 0 })
        {
            pinned.RemoveAll(name => string.Equals(name, unpin, StringComparison.OrdinalIgnoreCase));
        }

        if (pin is { Length: > 0 } && !pinned.Contains(pin, StringComparer.OrdinalIgnoreCase))
        {
            pinned.Add(pin);
        }

        return pinned;
    }

    /// <summary>Applies only the thresholds the user actually gave, leaving the rest as they were.</summary>
    private static SortThresholdSettings Combine(
        SortThresholdSettings current, SortThresholdSettings given) =>
        new()
        {
            AmbiguityThreshold = given.AmbiguityThreshold ?? current.AmbiguityThreshold,
            MinScore = given.MinScore ?? current.MinScore,
            MarginRatio = given.MarginRatio ?? current.MarginRatio,
            DefaultVariantConfidenceCeiling =
                given.DefaultVariantConfidenceCeiling ?? current.DefaultVariantConfidenceCeiling,
        };

    private static string Yes(bool value) => value ? "yes" : "no";
}
