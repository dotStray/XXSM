using Xxsm.Packs.Sorting;

namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm config</c>: everything the desktop settings page can change.</summary>
internal static partial class ConfigCommand
{
    /// <summary>Builds the command.</summary>
    public static Command Create()
    {
        var command = new Command("config", "Show and change XXSM's settings.")
        {
            CreateShow(),
            CreateSet(),
            CreateRegistry(),
            CreateReset(),
        };

        return command;
    }

    /// <summary><c>xxsm config reset</c>: the settings page's <em>Reset to factory settings</em>, at once.</summary>
    private static Command CreateReset()
    {
        var dryRun = CliOptions.Option<bool>("--dry-run", "List what would go to the trash, and move nothing.");

        return new Command(
            "reset",
            "Put XXSM back to how it was first installed: move its settings, installed packs, your added and " +
            "edited characters, drafts, downloads and caches to the trash. Mods folders and logs are left alone. " +
            "Close the app first.")
        {
            dryRun,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var reset = provider.GetRequiredService<IFactoryReset>();
            var plan = await reset.PlanAsync(cancellationToken).ConfigureAwait(false);
            var dry = parse.GetValue(dryRun);

            IReadOnlyList<ConfigResetItemReport> items;

            if (dry)
            {
                items = [.. plan.Items.Select(item => new ConfigResetItemReport(item, "wouldMove", null, null))];
            }
            else
            {
                var result = await reset.RunAsync(cancellationToken).ConfigureAwait(false);

                items =
                [
                    .. result.Moved.Select(moved => new ConfigResetItemReport(moved.OriginalPath, "moved", moved.TrashedPath, null)),
                    .. result.Failed.Select(failed => new ConfigResetItemReport(failed.Path, "failed", null, failed.Message)),
                ];
            }

            var report = new ConfigResetReport(dry, plan.Directories, plan.Kept, items);
            var failures = items.Count(item => item.Status == "failed");

            return CliOutput.WriteReport(parse, report, () =>
            {
                foreach (var item in items)
                {
                    Console.Out.WriteLine(item.Status switch
                    {
                        "wouldMove" => $"  would move  {PathDisplay.Show(item.Path)}",
                        "moved" => $"  moved       {PathDisplay.Show(item.Path)}  ->  {PathDisplay.Show(item.TrashedPath)}",
                        _ => $"  NOT MOVED   {PathDisplay.Show(item.Path)}: {item.Message}",
                    });
                }

                foreach (var kept in plan.Kept)
                {
                    Console.Out.WriteLine($"  kept        {kept}");
                }

                var moved = items.Count - failures;

                Console.Out.WriteLine(dry
                    ? $"{EnglishCount.Plural(items.Count, "item", "items")} would go to the trash. Nothing was changed."
                    : failures == 0
                        ? $"XXSM has been reset: {EnglishCount.Plural(moved, "item", "items")} moved to the trash."
                        : $"XXSM was partly reset: {EnglishCount.Plural(moved, "item", "items")} moved to the trash, " +
                          $"{EnglishCount.Plural(failures, "item", "items")} could not be moved.");

                return failures == 0 ? 0 : 1;
            }, () => failures == 0 ? 0 : 1);
        });
    }

    private static Command CreateShow()
    {
        return new Command("show", "Show every setting and where it is stored.")
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var settingsStore = provider.GetRequiredService<IAppSettingsStore>();
            var packPreferences = provider.GetRequiredService<IPackPreferencesStore>();
            var paths = provider.GetRequiredService<IAppPaths>();

            var settings = await settingsStore.ReadAsync(cancellationToken).ConfigureAwait(false);
            var packs = await packPreferences.ReadAsync(cancellationToken).ConfigureAwait(false);

            var sort = settings.Sort.ToSortSettings();

            var report = new ConfigReport(
                settingsStore.SettingsPath,
                packPreferences.PreferencesPath,
                CliOutput.Camel(settings.Theme.ToString()),
                settings.FirstRunCompleted,
                settings.LastGameId,
                settings.ShowPackStudio,
                !settings.UpdateCheckOff,
                settings.ColumnWidths,
                packs.Registries.Count > 0 ? packs.Registries : [AppInfo.DefaultRegistryUrl],
                new ConfigSortReport(
                    sort.AmbiguityThreshold,
                    sort.MinScore,
                    sort.MarginRatio,
                    sort.DefaultVariantConfidenceCeiling,
                    settings.Sort.IsDefault),
                new ConfigGameBananaReport(
                    settings.GameBanana.Enabled,
                    settings.GameBanana.FetchOnInstallOrDefault,
                    settings.GameBanana.AddFromUrlOrDefault,
                    settings.GameBanana.PasteStartsLookupOrDefault,
                    CliOutput.Camel(settings.GameBanana.PasteIntoExisting.ToString()),
                    settings.GameBanana.DownloadPicturesOrDefault,
                    settings.GameBanana.CheckForUpdates,
                    settings.GameBanana.CheckInterval.TotalHours,
                    settings.GameBanana.CacheLifetime.TotalHours,
                    settings.GameBanana.KeepDownloads.TotalDays,
                    settings.GameBanana.DownloadHistoryCount,
                    settings.GameBanana.RequestGap.TotalSeconds,
                    settings.GameBanana.ApiBase.AbsoluteUri),
                [
                    .. settings.Games
                        .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
                        .Select(entry => new ConfigGameReport(
                            entry.Key,
                            entry.Value.ModsDirectory,
                            entry.Value.ModsDirectory is { Length: > 0 } directory
                            && Directory.Exists(directory),
                            CliOutput.Camel(entry.Value.SkinDisplayMode.ToString()),
                            entry.Value.PinnedCharacters)),
                ],
                [
                    new ConfigDirectoryReport("config", paths.ConfigDirectory),
                    new ConfigDirectoryReport("data", paths.DataDirectory),
                    new ConfigDirectoryReport("cache", paths.CacheDirectory),
                    new ConfigDirectoryReport("packs", paths.PacksDirectory),
                    new ConfigDirectoryReport("overlays", paths.OverlaysDirectory),
                    new ConfigDirectoryReport("logs", paths.LogsDirectory),
                ]);

            return CliOutput.WriteReport(parse, report, () =>
            {
                WriteHuman(report);
                return 0;
            });
        });
    }

    private static void WriteHuman(ConfigReport report)
    {
        var rows = new List<(string, string)>
        {
            ("Settings file", PathDisplay.Show(report.SettingsPath)),
            ("Packs file", PathDisplay.Show(report.PackPreferencesPath)),
            ("Theme", report.Theme),
            ("First run", report.FirstRunCompleted ? "completed" : "not completed"),
            ("Pack Studio", report.ShowPackStudio ? "shown" : "hidden (xxsm config set --show-pack-studio true)"),
            ("New versions", report.CheckForAppUpdates
                ? "asked about at start and daily (xxsm version --check asks now)"
                : "not asked about (xxsm config set --check-for-updates true)"),
            ("Column widths", report.ColumnWidths.Count == 0
                ? "as designed"
                : $"set for {string.Join(", ", report.ColumnWidths.Keys)} (xxsm config set --reset-column-widths)"),
        };

        if (report.LastGameId is { Length: > 0 } last)
        {
            rows.Add(("Last game", last));
        }

        CliOutput.WriteRows(rows);

        Console.Out.WriteLine();
        Console.Out.WriteLine("Registries");

        foreach (var registry in report.Registries)
        {
            Console.Out.WriteLine($"  {registry}");
        }

        Console.Out.WriteLine();
        Console.Out.WriteLine(report.Sort.IsDefault
            ? "Auto-sort (measured defaults, nothing overridden)"
            : "Auto-sort (overridden)");

        CliOutput.WriteRows(
        [
            ("  ambiguity threshold", report.Sort.AmbiguityThreshold.ToString(CultureInfo.InvariantCulture)),
            ("  minimum score", report.Sort.MinScore.ToString(CultureInfo.InvariantCulture)),
            ("  margin ratio", report.Sort.MarginRatio.ToString(CultureInfo.InvariantCulture)),
            ("  confidence ceiling",
                report.Sort.DefaultVariantConfidenceCeiling.ToString(CultureInfo.InvariantCulture)),
        ]);

        Console.Out.WriteLine();
        Console.Out.WriteLine(report.GameBanana.Enabled
            ? "GameBanana (switched on)"
            : "GameBanana (switched off — nothing here contacts the site; "
              + "xxsm config set --gamebanana true)");

        if (report.GameBanana.Enabled)
        {
            CliOutput.WriteRows(
            [
                ("  fill in on install", Yes(report.GameBanana.FetchOnInstall)),
                ("  offer From GameBanana", Yes(report.GameBanana.AddFromUrl)),
                ("  a paste starts a look-up", Yes(report.GameBanana.PasteStartsLookup)),
                ("  a look-up on an existing mod", report.GameBanana.PasteIntoExisting),
                ("  download pictures", Yes(report.GameBanana.DownloadPictures)),
                ("  check for updates", report.GameBanana.CheckForUpdates
                    ? $"yes, every {report.GameBanana.CheckIntervalHours.ToString(CultureInfo.InvariantCulture)} h"
                    : "no"),
                ("  cache a page for", $"{report.GameBanana.CacheHours.ToString(CultureInfo.InvariantCulture)} h"),
                ("  keep a download for",
                    $"{report.GameBanana.KeepDownloadsDays.ToString("0.#", CultureInfo.InvariantCulture)} days, "
                    + $"{report.GameBanana.DownloadHistory.ToString(CultureInfo.InvariantCulture)} at most"),
                ("  seconds between requests", report.GameBanana.SecondsBetweenRequests.ToString("0.##", CultureInfo.InvariantCulture)),
                ("  api", report.GameBanana.ApiBaseUrl),
            ]);
        }

        Console.Out.WriteLine();

        if (report.Games.Count == 0)
        {
            Console.Out.WriteLine("No game has a Mods folder saved yet.");
        }
        else
        {
            Console.Out.WriteLine("Games");

            foreach (var entry in report.Games)
            {
                var state = entry.ModsDirectory is null
                    ? "no Mods folder saved"
                    : entry.ModsDirectoryExists
                        ? entry.ModsDirectory
                        : $"{PathDisplay.Show(entry.ModsDirectory)}  (not there right now)";

                Console.Out.WriteLine($"  {entry.GameId}  {state}");
                Console.Out.WriteLine($"    skins: {entry.SkinDisplayMode}");

                if (entry.PinnedCharacters.Count > 0)
                {
                    Console.Out.WriteLine($"    pinned: {string.Join(", ", entry.PinnedCharacters)}");
                }
            }
        }

        Console.Out.WriteLine();
        Console.Out.WriteLine("Directories");
        CliOutput.WriteRows(
            [.. report.Directories.Select(directory => ($"  {directory.Purpose}", directory.Path))]);
    }
}
