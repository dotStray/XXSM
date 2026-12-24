namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm pack list</c>, <c>install</c>, <c>update</c> and <c>pin</c>: the registry side of packs.</summary>
internal static partial class PackRegistryCommands
{
    /// <summary>The registry to use instead of the configured ones: a URL, a folder or an <c>index.json</c>.</summary>
    private static Option<string[]> RegistryOption() => new("--registry")
    {
        Description =
            "Registry to use instead of the configured ones: a URL, or a path to a folder " +
            "or index.json. May be given more than once; later ones win on ties.",
        AllowMultipleArgumentsPerToken = false,
    };

    /// <summary>Builds <c>xxsm pack list</c>.</summary>
    public static Command CreateList()
    {
        var registry = RegistryOption();

        var installedOnly = CliOptions.Option<bool>("--installed",
            "Only what is on this machine. Never touches the network.");

        return new Command("list", "List Game Packs on offer and installed.")
        {
            registry,
            installedOnly,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var packs = provider.GetRequiredService<IPackService>();

            var sources = parse.GetValue(installedOnly)
                ? []
                : Sources(parse.GetValue(registry));

            var catalog = await packs
                .GetCatalogAsync(parse.GetValue(installedOnly) ? [] : sources, cancellationToken)
                .ConfigureAwait(false);

            var report = new PackCatalogReport(
                [.. catalog.Entries.Select(Map)],
                catalog.Failures,
                catalog.AutoUpdate);

            return CliOutput.WriteReport(parse, report, () =>
            {
                WriteCatalog(catalog);

                // Being offline is not a failure: listing what is installed worked.
                return 0;
            });
        });
    }

    /// <summary>Builds <c>xxsm pack install</c>.</summary>
    public static Command CreateInstall()
    {
        var game = CliOptions.Argument<string>("game", "The game id, as xxsm pack list reports it.");

        var version = CliOptions.Option<string?>("--version",
            "The pack version to install. Defaults to the newest usable one.");

        var overwrite = CliOptions.Option<bool>("--overwrite", "Reinstall a version that is already on disk.");

        var registry = RegistryOption();

        return new Command("install", "Download, verify and install a Game Pack.")
        {
            game,
            version,
            overwrite,
            registry,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var packs = provider.GetRequiredService<IPackService>();

            var result = await packs
                .InstallAsync(
                    parse.GetValue(game)!,
                    parse.GetValue(version),
                    Sources(parse.GetValue(registry)),
                    parse.GetValue(overwrite),
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(Map(result));
            }

            WriteOperation(result);
            return 0;
        });
    }

    /// <summary>Builds <c>xxsm pack update</c>.</summary>
    public static Command CreateUpdate()
    {
        var game = CliOptions.Option<string?>("--game",
            "Update one game. Without it, every game with a pack installed.");

        var registry = RegistryOption();

        return new Command("update", "Update installed Game Packs to the newest usable version.")
        {
            game,
            registry,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var packs = provider.GetRequiredService<IPackService>();

            var results = await packs
                .UpdateAsync(parse.GetValue(game), Sources(parse.GetValue(registry)), cancellationToken)
                .ConfigureAwait(false);

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new PackUpdateReport([.. results.Select(Map)]));
            }

            if (results.Count == 0)
            {
                Console.Out.WriteLine("No Game Packs are installed, so there is nothing to update.");
                return 0;
            }

            foreach (var result in results)
            {
                WriteOperation(result);
            }

            return 0;
        });
    }

    /// <summary>Builds <c>xxsm pack pin</c>.</summary>
    public static Command CreatePin()
    {
        var game = CliOptions.Argument<string>("game", "The game id.");

        var version = CliOptions.Argument<string?>("version",
            "The pack version to hold this game at. Omit with --clear to unpin.", arity: ArgumentArity.ZeroOrOne);

        var clear = CliOptions.Option<bool>("--clear", "Remove the pin.");

        return new Command("pin", "Hold a game at one pack version, or let it follow the newest.")
        {
            game,
            version,
            clear,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var packs = provider.GetRequiredService<IPackService>();

            var gameId = parse.GetValue(game)!;
            var wanted = parse.GetValue(version);
            var unpin = parse.GetValue(clear);

            PackGamePreference? preference = null;

            if (unpin || wanted is { Length: > 0 })
            {
                preference = await packs
                    .PinAsync(gameId, unpin ? null : wanted, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (preference is null)
            {
                // Nothing to change: report the current state rather than nothing.
                var catalog = await packs.GetCatalogAsync([], cancellationToken).ConfigureAwait(false);
                preference = catalog.Find(gameId)?.Preference ?? new PackGamePreference();
            }

            var message = preference.PinnedVersion is { Length: > 0 } pinned
                ? $"{gameId} is pinned to {pinned}: XXSM uses it once it is installed, and updates leave it alone."
                : $"{gameId} is not pinned and follows the newest usable pack.";

            var report = new PackPinReport(gameId, preference.PinnedVersion, message);

            Console.Out.WriteLine(parse.GetValue(GlobalOptions.Json)
                ? CliJson.Serialize(report)
                : message);

            return 0;
        });
    }

    /// <summary>Null when the user named none, so the configured registries are used.</summary>
    private static string[]? Sources(string[]? registries) =>
        registries is { Length: > 0 } ? registries : null;

    /// <summary>Builds <c>xxsm pack auto-update</c>; with no argument it says how it is set.</summary>
    public static Command CreateAutoUpdate()
    {
        var state = CliOptions.Argument<string?>("state",
            "on or off. Omit to see how it is set.", arity: ArgumentArity.ZeroOrOne);
        state.AcceptOnlyFromAmong("on", "off");

        return new Command(
            "auto-update",
            "Whether XXSM installs a newer pack by itself when it finds one (on), or says so and waits (off).")
        {
            state,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var packs = provider.GetRequiredService<IPackService>();

            bool enabled;

            if (parse.GetValue(state) is { } wanted)
            {
                enabled = (await packs.SetAutoUpdateAsync(wanted == "on", cancellationToken).ConfigureAwait(false)).AutoUpdate;
            }
            else
            {
                enabled = (await packs.GetCatalogAsync([], cancellationToken).ConfigureAwait(false)).AutoUpdate;
            }

            var message = enabled
                ? "Game packs update by themselves: when XXSM starts, and once a day while it is open, it installs any newer pack. A pinned game is left alone."
                : "Game packs do not update by themselves: XXSM says when a newer pack is ready, and waits for Update.";

            Console.Out.WriteLine(parse.GetValue(GlobalOptions.Json)
                ? CliJson.Serialize(new PackAutoUpdateReport(enabled, message))
                : message);

            return 0;
        });
    }

    /// <summary>Builds <c>xxsm pack changes</c>: what the last update changed, read back.</summary>
    public static Command CreateChanges()
    {
        var game = CliOptions.Argument<string>("game", "The game id.");

        return new Command("changes", "Show what the last pack update changed: What's new.")
        {
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<IPackChangesStore>();
            var gameId = parse.GetValue(game)!;

            var changes = await store.ReadAsync(gameId, cancellationToken).ConfigureAwait(false);

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new PackChangesReport(gameId, changes));
            }

            if (changes is null)
            {
                Console.Out.WriteLine($"No update of {gameId}'s pack has been installed since it was first installed.");
                return 0;
            }

            WriteChanges(changes);
            return 0;
        });
    }

    /// <summary>Builds <c>xxsm pack skipped</c>: the review of what the last update withheld, read back.</summary>
    public static Command CreateSkipped()
    {
        var game = CliOptions.Argument<string>("game", "The game id.");

        var forget = CliOptions.Option<bool>("--forget",
            "Throw the list away. Nothing about the characters themselves changes.");

        return new Command(
            "skipped",
            "Show what the last pack update withheld from characters you have edited. " +
            "Take one with: xxsm character edit <name> --reset <field>.")
        {
            game,
            forget,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<ISkippedUpdatesStore>();
            var gameId = parse.GetValue(game)!;

            if (parse.GetValue(forget))
            {
                var forgotten = await store.ClearAsync(gameId, cancellationToken).ConfigureAwait(false);
                if (parse.GetValue(GlobalOptions.Json))
                {
                    return CliJson.Write(new SkippedUpdatesForgetReport(gameId, forgotten));
                }

                Console.Out.WriteLine(forgotten
                    ? $"Forgot what the last update withheld from {gameId}."
                    : $"There was nothing recorded for {gameId}.");

                return 0;
            }

            var record = await store.ReadAsync(gameId, cancellationToken).ConfigureAwait(false);

            var report = new SkippedUpdatesRecordReport(
                gameId,
                record?.PackVersion,
                record?.RecordedAt,
                record is null ? [] : [.. record.Updates.Select(Map)]);

            return CliOutput.WriteReport(parse, report, () =>
            {
                if (record is null)
                {
                    Console.Out.WriteLine($"The last pack update withheld nothing from {gameId}.");
                    return 0;
                }

                Console.Out.WriteLine(
                    $"{gameId}: {record.Updates.Count} character(s) kept your version when " +
                    $"{record.PackVersion ?? "the pack"} was installed.");

                foreach (var skipped in record.Updates)
                {
                    Console.Out.WriteLine();
                    Console.Out.WriteLine($"  {skipped.DisplayName} ({skipped.InternalName})");

                    foreach (var change in skipped.Changes)
                    {
                        Console.Out.WriteLine(
                            $"      {change.Field}: the pack says {Quote(change.PackNew)}, " +
                            $"yours stays {Quote(change.UserValue)}");
                    }
                }

                return 0;
            });
        });
    }
}
