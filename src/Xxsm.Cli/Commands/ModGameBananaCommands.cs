using Xxsm.Core.GameBanana;
using Xxsm.Packs.GameBanana;

namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm mod fetch</c>, <c>link</c>, <c>updates</c> and <c>update</c>: GameBanana, headless.</summary>
/// <remarks>Each refuses while GameBanana is switched off, and says which setting turns it on.</remarks>
internal static partial class ModGameBananaCommands
{
    /// <summary>Builds the commands.</summary>
    public static IReadOnlyList<Command> Create() => [CreateFetch(), CreateLink(), CreateUpdates(), CreateUpdate()];

    /// <summary><c>xxsm mod link</c>: give a mod its address; no request is made.</summary>
    private static Command CreateLink()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod's own folder.");

        var address = CliOptions.Argument<string?>("address",
            "The mod's address. A GameBanana mod page links it; any other address is kept but "
                + "leaves the mod unlinked.", arity: ArgumentArity.ZeroOrOne);

        var remove = CliOptions.Option<bool>("--remove", "Clear the mod's address, and with it the link.");

        return new Command(
            "link",
            "Give a mod its address, which links it to its GameBanana page so its updates can be "
            + "checked. Nothing is fetched and nothing else is written.")
        {
            folder, address, remove,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modFolder = parse.GetValue(folder)!;
            var removing = parse.GetValue(remove);
            var given = removing ? null : parse.GetValue(address);

            if (!removing && given is not { Length: > 0 })
            {
                CliOutput.WriteError("Give the mod's address, or --remove to clear it.");

                return 1;
            }

            var written = await provider
                .GetRequiredService<IModConfigStore>()
                .UpdateAsync(modFolder, config => config.WithModUrl(given), cancellationToken)
                .ConfigureAwait(false);

            var report = new ModLinkReport(modFolder, written.ModUrl, written.GameBanana?.ModId);

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(report);

                return 0;
            }

            Console.Out.WriteLine(report.ModId is { } linked
                ? $"'{PathDisplay.Show(modFolder)}' is linked to GameBanana mod {linked.ToString(CultureInfo.InvariantCulture)}. "
                  + "Its updates are checked from now on; nothing else was changed."
                : report.ModUrl is { Length: > 0 }
                    ? $"'{PathDisplay.Show(modFolder)}' has its address, but it is not a GameBanana mod page, so it is not linked."
                    : $"'{PathDisplay.Show(modFolder)}' has no address now, and is not linked to GameBanana.");

            return 0;
        });
    }

    /// <summary><c>xxsm mod fetch</c>: fill an installed mod in from its page; dry until <c>--apply</c>.</summary>
    private static Command CreateFetch()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod's own folder.");

        var url = CliOptions.Option<string?>("--url",
            "The mod's GameBanana address. Needed the first time; after that the address "
                + "recorded in .xxsm/mod.json is used.");

        var fields = CliOptions.Option<string[]>("--field",
            "Take only these fields: name, author, version, description, picture. "
                + "May be given more than once. Implies --all for the ones named.", multiple: true);

        var all = CliOptions.Option<bool>("--all",
            "Take every field the page has something for, replacing what is there.");

        var refresh = CliOptions.Option<bool>("--refresh", "Ask the site again instead of using the cached page.");

        var apply = CliOptions.Option<bool>("--apply", "Actually write the metadata. Without it nothing is written.");

        var dryRun = CliOptions.Option<bool>("--dry-run", "Show what would be written and write nothing. The default.");

        return new Command(
            "fetch", "Fill a mod in from its GameBanana page: name, author, version, description, picture.")
        {
            folder, url, fields, all, refresh, apply, dryRun,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modFolder = parse.GetValue(folder)!;
            var configs = provider.GetRequiredService<IModConfigStore>();

            var modId = await ResolveModIdAsync(configs, modFolder, parse.GetValue(url), cancellationToken)
                .ConfigureAwait(false);

            var page = await provider
                .GetRequiredService<IGameBananaClient>()
                .GetModAsync(modId, parse.GetValue(refresh), cancellationToken)
                .ConfigureAwait(false);

            var enrichment = provider.GetRequiredService<IModEnrichment>();
            var plan = await enrichment.PlanAsync(modFolder, page, cancellationToken).ConfigureAwait(false);

            var named = Fields(parse.GetValue(fields) ?? []);

            var take = named.Count > 0
                ? named
                : parse.GetValue(all)
                    ? plan.AllFields
                    : plan.BlankFields;

            var shouldApply = parse.GetValue(apply) && !parse.GetValue(dryRun);
            ModEnrichmentResult? result = null;

            if (shouldApply)
            {
                result = await enrichment.ApplyAsync(plan, take, cancellationToken).ConfigureAwait(false);
            }

            var report = new ModFetchReport(
                plan.ModFolder,
                page.ModId,
                page.PageUrl.AbsoluteUri,
                page.Name,
                page.Author,
                page.Version,
                page.Summary,
                shouldApply,
                [
                    .. plan.Entries.Select(entry => new ModFetchFieldReport(
                        CliOutput.Camel(entry.Field.ToString()),
                        entry.Current,
                        entry.Proposed,
                        take.Contains(entry.Field) && entry.Changes,
                        entry.Changes)),
                ],
                [.. (result?.Applied ?? []).Select(written => CliOutput.Camel(written.ToString()))],
                result?.PictureError);

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(report);

                return 0;
            }

            WriteFetch(report);

            return 0;
        });
    }

    private static async Task<long> ResolveModIdAsync(
        IModConfigStore configs, string modFolder, string? url, CancellationToken cancellationToken)
    {
        if (url is { Length: > 0 })
        {
            if (GameBananaUrl.TryParseModId(url, out var given))
            {
                return given;
            }

            throw new GameBananaException(GameBananaUrl.IsFileAddress(url)
                ? $"'{url}' names a single file, not a mod page. Paste the mod's own address instead."
                : $"'{url}' is not a GameBanana mod address. It should look like "
                  + "https://gamebanana.com/mods/541886.");
        }

        var config = await configs.ReadAsync(modFolder, cancellationToken).ConfigureAwait(false);

        if (config?.GameBanana?.ModId is > 0 and { } recorded)
        {
            return recorded;
        }

        if (GameBananaUrl.FindModId(config?.ModUrl) is { } fromUrl)
        {
            return fromUrl;
        }

        throw new GameBananaException(
            $"Nothing records where '{PathDisplay.Show(modFolder)}' came from, so there is no page to read. "
            + "Give --url with the mod's GameBanana address.");
    }

    private static List<ModEnrichmentField> Fields(string[] names)
    {
        var chosen = new List<ModEnrichmentField>();

        foreach (var name in names)
        {
            if (Enum.TryParse<ModEnrichmentField>(name, ignoreCase: true, out var parsed))
            {
                chosen.Add(parsed);

                continue;
            }

            throw new GameBananaException(
                $"'{name}' is not a field this can take. Use name, author, version, description or picture.");
        }

        return chosen;
    }

    private static ModUpdateStatusReport Describe(ModUpdateStatus status) => new(
        status.ModFolder,
        status.DisplayName,
        status.ModId,
        status.PageUrl.AbsoluteUri,
        status.InstalledVersion,
        status.LatestVersion,
        status.HasUpdate,
        status.Error);

    private static void WriteFetch(ModFetchReport report)
    {
        CliOutput.WriteRows(
        [
            ("Mod", PathDisplay.Show(report.ModFolder)),
            ("Page", report.PageUrl),
            ("Title", report.Name ?? "(unnamed)"),
            ("Author", report.Author ?? "(unknown)"),
            ("Version", report.Version ?? "(none)"),
        ]);

        if (report.Summary is { Length: > 0 } summary)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine(summary);
        }

        Console.Out.WriteLine();

        if (!report.Fields.Any(entry => entry.Changes))
        {
            Console.Out.WriteLine("The page says nothing this mod does not already have.");

            return;
        }

        foreach (var entry in report.Fields.Where(field => field.Changes))
        {
            Console.Out.WriteLine(
                $"  [{(entry.Selected ? "x" : " ")}] {entry.Field}  "
                + $"{Short(entry.Current) ?? "(empty)"}  ->  {Short(entry.Proposed)}");
        }

        Console.Out.WriteLine();

        if (report.Applied)
        {
            Console.Out.WriteLine(report.Written.Count == 0
                ? "Linked to the page. No field was taken."
                : $"Wrote {string.Join(", ", report.Written)}.");
        }
        else
        {
            Console.Out.WriteLine("Nothing written. Add --apply to take the ticked fields, or --all for every one.");
        }

        if (report.PictureError is { Length: > 0 } picture)
        {
            CliOutput.WriteError($"The picture was not taken: {picture}");
        }
    }
}
