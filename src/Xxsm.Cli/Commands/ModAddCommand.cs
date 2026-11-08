using Xxsm.Core.GameBanana;
using Xxsm.Packs.Downloads;
using Xxsm.Packs.GameBanana;

namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm mod add</c>: the install flow, from a folder, an archive or a GameBanana address.</summary>
/// <remarks>Dry by default; <c>--apply</c> installs.</remarks>
internal static partial class ModAddCommand
{
    /// <summary>Builds the command.</summary>
    /// <param name="load">Loads the merged pack data for a game.</param>
    public static Command Create(
        Func<ServiceProvider, string, string?, CancellationToken, Task<GameData>> load)
    {
        ArgumentNullException.ThrowIfNull(load);

        var source = CliOptions.Argument<string>("source",
            "A mod folder, a folder of mods, an archive, or a GameBanana mod address. "
                + "A folder or archive is left untouched.");

        var game = CliOptions.Option<string>("--game",
            "Which game to install into, and to sort against.", required: true);

        var pack = CliOptions.Option<string?>("--pack", "Use a pack directory directly instead of the installed one.");

        var mods = ModsFolderOptions.Mods();

        var character = CliOptions.Option<string?>("--character",
            "Install everything under this character, overriding the sorter. "
                + "Takes an internal name.");

        var only = CliOptions.Option<string[]>("--only",
            "Install only the mods at these paths inside the source, as 'source' reports "
                + "them. May be given more than once. Omit it to install everything found.", multiple: true);

        var name = CliOptions.Option<string?>("--name",
            "The folder name to give the installed mod. Only meaningful for a single mod.");

        var displayName = CliOptions.Option<string?>("--display-name",
            "What to call the mod in the interface, written as customName. The folder "
                + "name is what shows without it. Only meaningful for a single mod.");

        var author = CliOptions.Option<string?>("--author", "Who made the mod. Only meaningful for a single mod.");

        var url = CliOptions.Option<string?>("--url", "The mod's own page address. Only meaningful for a single mod.");

        var notes = CliOptions.Option<string?>("--notes",
            "Free text to keep with the mod. Only meaningful for a single mod.");

        var preview = CliOptions.Option<string?>("--preview",
            "A picture to show for the mod, copied into it. Only meaningful for a single mod.");

        var files = CliOptions.Option<bool>("--files", "List the files each mod holds, as the install screen does.");

        var apply = CliOptions.Option<bool>("--apply", "Actually copy the mods in. Without it nothing is written.");

        var dryRun = CliOptions.Option<bool>("--dry-run", "Show what would happen and write nothing. The default.");

        var fileId = CliOptions.Option<long?>("--file",
            "For a GameBanana address, which of the mod's files to download, by its id. Needed "
                + "when the page has several; without it they are listed and nothing is downloaded.");

        var again = CliOptions.Option<bool>("--again",
            "For a GameBanana address, download it even when it is already installed or already "
                + "on the download list. Without it an installed copy stops the run, and a download "
                + "waiting on the list is installed instead of fetching the file a second time.");

        var switching = new Option<string>("--switch")
        {
            Description = "How the mods arrive: off (the default), only (the one mod on and the other mods in its character " +
                          "folder off; needs one mod going to a character), or on (as they came).",
            DefaultValueFactory = _ => "off",
        };
        switching.AcceptOnlyFromAmong("off", "only", "on");

        var grouping = CliOptions.Option<string?>("--as",
            "For a source of several folders: one (one mod made of parts) or separate (each folder its own " +
                          "mod). Without it XXSM decides: separate when the folders are for different characters or " +
                          "change the same things, otherwise one.");
        grouping.AcceptOnlyFromAmong("one", "separate");

        return new Command(
            "add", "Install a folder or an archive, working out where each mod in it belongs.")
        {
            source, game, pack, mods, character, only, name, displayName, author, url, notes,
            preview, files, apply, dryRun, fileId, again, switching, grouping,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var shouldApply = parse.GetValue(apply) && !parse.GetValue(dryRun);

            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, parse.GetValue(game)!, cancellationToken)
                .ConfigureAwait(false);

            var data = await load(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var installer = provider.GetRequiredService<IModInstaller>();
            var given = parse.GetValue(source)!;

            var isAddress = GameBananaUrl.TryParseModId(given, out var modId);
            DownloadContents? existing = null;

            if (isAddress && !parse.GetValue(again))
            {
                var copies = await provider
                    .GetRequiredService<IModCopies>()
                    .FindAsync(modId, parse.GetValue(game), modsDirectory, cancellationToken)
                    .ConfigureAwait(false);

                if (copies.IsInstalled)
                {
                    CliOutput.WriteError(
                        "You already have this mod, installed as "
                        + string.Join(", ", copies.Installed.Select(copy => $"'{copy.ModFolder}'"))
                        + ". Add --again to download and install another copy.");

                    return 1;
                }

                existing = await OpenExistingAsync(provider, copies, parse.GetValue(fileId), cancellationToken)
                    .ConfigureAwait(false);

                if (existing is not null && parse.GetValue(GlobalOptions.Json) is false)
                {
                    Console.Out.WriteLine(
                        $"Using download {existing.Record.Id}, which is already on the list. "
                        + "Nothing was downloaded; --again fetches the file afresh.");
                }
            }

            var fetched = existing ?? (isAddress
                ? await FetchAsync(
                        provider,
                        modId,
                        parse.GetValue(fileId),
                        parse.GetValue(game),
                        parse.GetValue(GlobalOptions.Json),
                        cancellationToken)
                    .ConfigureAwait(false)
                : null);

            if (fetched is not null && existing is null && parse.GetValue(GlobalOptions.Json) is false)
            {
                Console.Out.WriteLine(
                    $"GameBanana  {fetched.Mod.Name ?? "(unnamed)"} by {fetched.Mod.Author ?? "(unknown)"}"
                    + $"  {PathDisplay.Show(fetched.File.File)}  {CliOutput.Bytes(fetched.Record.Bytes)}"
                    + (fetched.Record.Md5Verified ? "  (checksum verified)" : string.Empty));
            }

            using var plan = await installer
                .PlanAsync(
                    fetched?.ArchivePath ?? given,
                    data,
                    modsDirectory,
                    parse.GetValue(character),
                    settings: null,
                    cancellationToken)
                .ConfigureAwait(false);

            var wanted = parse.GetValue(only) ?? [];
            var read = Grouping(plan, parse.GetValue(grouping));

            var chosen = read.Candidates
                .Where(candidate => wanted.Length == 0
                                    || wanted.Any(path => PathComparer.AreEqual(path, candidate.RelativePath)))
                .ToList();

            if (wanted.Length > 0 && chosen.Count == 0)
            {
                CliOutput.WriteError(
                    "None of the paths given by --only is in the source. " +
                    "Run without --apply to see what it contains.");

                return 1;
            }

            // The metadata options describe one mod, so they apply only when the source held one.
            var single = chosen.Count == 1;

            // Author, version, description and address go on every mod; title and screenshot only on a single one.
            var fill = fetched is not null
                && (await provider.GetRequiredService<IAppSettingsStore>()
                        .ReadAsync(cancellationToken).ConfigureAwait(false))
                    .GameBanana.FetchOnInstallOrDefault;

            var choices = chosen
                .Select(candidate => new InstallChoice(
                    candidate,
                    Name: single ? parse.GetValue(name) : null,
                    DisplayName: single
                        ? parse.GetValue(displayName) ?? (fill ? fetched!.Mod.Name : null)
                        : null,
                    Author: (single ? parse.GetValue(author) : null) ?? (fill ? fetched!.Mod.Author : null),
                    ModUrl: (single ? parse.GetValue(url) : null) ?? fetched?.Mod.PageUrl.AbsoluteUri,
                    Notes: single ? parse.GetValue(notes) : null,
                    PreviewImage: single && parse.GetValue(preview) is { Length: > 0 } picture
                        ? PreviewImageSource.FromFile(picture)
                        : single && fill ? fetched?.Picture : null,
                    Version: fill ? fetched!.Mod.Version : null,
                    Description: fill ? GameBananaText.ForStorage(fetched!.Mod.Description) : null,
                    GameBanana: fetched is null
                        ? null
                        : provider
                            .GetRequiredService<IGameBananaInstallSource>()
                            .ProvenanceOf(fetched.Mod, fetched.File)))
                .ToList();

            InstallResult? result = null;

            if (shouldApply && choices.Count > 0)
            {
                result = await installer.ApplyAsync(plan, choices, data, Switching(parse.GetValue(switching)), cancellationToken)
                    .ConfigureAwait(false);

                if (fetched is not null && result.InstalledCount > 0)
                {
                    await provider
                        .GetRequiredService<IDownloadManager>()
                        .MarkInstalledAsync(
                            fetched.Record.Id,
                            result.Outcomes.FirstOrDefault(outcome => outcome.Succeeded)?.InstalledPath,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            else if (fetched is not null && parse.GetValue(GlobalOptions.Json) is false)
            {
                Console.Out.WriteLine(
                    $"The archive is kept as download {fetched.Record.Id}. "
                    + "'xxsm mod downloads' lists it; add --apply to install it.");
            }

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(Describe(plan, read, choices, result, shouldApply), result?.Failures.Count > 0 ? 1 : 0);
            }

            Write(plan, read, choices, result, shouldApply, parse.GetValue(files));
            return result?.Failures.Count > 0 ? 1 : 0;
        });
    }
}
