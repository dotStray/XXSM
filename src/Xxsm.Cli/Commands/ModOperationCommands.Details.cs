using Xxsm.Packs.Pictures;

namespace Xxsm.Cli.Commands;

internal static partial class ModOperationCommands
{

    /// <summary><c>xxsm mod rename-folder</c>: renames the directory on disk, not the display name.</summary>
    private static Command CreateRenameFolder()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod or character folder to rename.");
        var newName = CliOptions.Argument<string>("new-name",
            "The name to give the folder. Any DISABLED_ prefix stays as it is.");

        return new Command(
            "rename-folder",
            "Rename a mod's or a character's folder on disk. Refuses a name that is taken, even by " +
            "capitalisation alone, and says which is free.")
        {
            folder,
            newName,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var result = await provider
                .GetRequiredService<IModFileOperations>()
                .RenameAsync(parse.GetValue(folder)!, parse.GetValue(newName)!, cancellationToken)
                .ConfigureAwait(false);

            Report(parse, result);
            return 0;
        });
    }

    /// <summary><c>xxsm mod propose-name</c> — what a folder could be called, without renaming it.</summary>
    private static Command CreateProposeName()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder that would be renamed.");
        var wanted = CliOptions.Argument<string>("name", "The name to ask about.");

        return new Command(
            "propose-name",
            "Ask what a mod folder could be called. Renames nothing.")
        {
            folder,
            wanted,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var proposal = await provider
                .GetRequiredService<IModFileOperations>()
                .ProposeFolderNameAsync(parse.GetValue(folder)!, parse.GetValue(wanted)!, cancellationToken)
                .ConfigureAwait(false);

            var report = new ModNameProposalReport(
                proposal.Wanted, proposal.Name, proposal.IsFree, proposal.CollidesWith);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Asked for", report.Wanted),
                    ("Free", report.Free ? "yes" : $"no — '{report.CollidesWith}' is already there"),
                    ("Suggestion", report.Name),
                ]);

                return 0;
            });
        });
    }

    /// <summary><c>xxsm mod set-name</c>: changes the label and nothing on disk, keeping unknown keys.</summary>
    private static Command CreateSetDisplayName()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder to label.");
        var displayName = CliOptions.Argument<string?>("name",
            "The name to show. Omit it with --clear to fall back to the folder name.", arity: ArgumentArity.ZeroOrOne);

        var clear = CliOptions.Option<bool>("--clear", "Remove the custom name, so the folder name is shown again.");

        return new Command(
            "set-name",
            "Set the name XXSM shows for a mod. The folder on disk is not touched.")
        {
            folder,
            displayName,
            clear,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modFolder = parse.GetValue(folder)!;
            var wanted = parse.GetValue(displayName);
            var clearing = parse.GetValue(clear);

            if (clearing == (wanted is { Length: > 0 }))
            {
                Console.Error.WriteLine(
                    "Give a name, or --clear to remove the one that is there. Not both, not neither.");
                return 1;
            }

            var store = provider.GetRequiredService<IModConfigStore>();
            var before = await store.ReadAsync(modFolder, cancellationToken).ConfigureAwait(false);
            var after = clearing ? null : wanted!.Trim();

            var changed = !string.Equals(before?.CustomName, after, StringComparison.Ordinal);

            if (changed)
            {
                await store
                    .UpdateAsync(modFolder, config => config with { CustomName = after }, cancellationToken)
                    .ConfigureAwait(false);
            }

            var report = new ModDisplayNameReport(
                modFolder, Path.GetFileName(modFolder.TrimEnd(Path.DirectorySeparatorChar)), after, changed);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Mod folder", PathDisplay.Show(report.Folder)),
                    ("Folder name", report.FolderName),
                    ("Shown as", report.DisplayName ?? $"{report.FolderName} (the folder's own name)"),
                    ("Changed", report.Changed ? "yes" : "no — it was already like that"),
                ]);

                return 0;
            });
        });
    }

    /// <summary><c>xxsm mod set-details</c>: author, version, description and notes; <c>""</c> clears one.</summary>
    private static Command CreateSetDetails()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder.");
        var author = CliOptions.Option<string?>("--author", "Who made it. \"\" clears it.");
        var version = CliOptions.Option<string?>("--version", "Its version. \"\" clears it.");
        var description = CliOptions.Option<string?>("--description", "What it is. \"\" clears it.");
        var notes = CliOptions.Option<string?>("--notes", "Your own notes. \"\" clears them.");

        return new Command(
            "set-details",
            "Set a mod's author, version, description or notes. What is left out is kept.")
        {
            folder, author, version, description, notes,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modFolder = parse.GetValue(folder)!;
            var store = provider.GetRequiredService<IModConfigStore>();
            var before = await store.ReadAsync(modFolder, cancellationToken).ConfigureAwait(false) ?? new ModConfig();

            // Left out keeps; "" clears; anything else is trimmed and stored.
            static string? Next(string? given, string? current) =>
                given is null ? current : given.Trim() is { Length: > 0 } value ? value : null;

            var after = before with
            {
                Author = Next(parse.GetValue(author), before.Author),
                Version = Next(parse.GetValue(version), before.Version),
                Description = Next(parse.GetValue(description), before.Description),
                Notes = Next(parse.GetValue(notes), before.Notes),
            };

            var changed = after.Author != before.Author || after.Version != before.Version
                          || after.Description != before.Description || after.Notes != before.Notes;

            if (changed)
            {
                await store
                    .UpdateAsync(
                        modFolder,
                        config => config with
                        {
                            Author = after.Author,
                            Version = after.Version,
                            Description = after.Description,
                            Notes = after.Notes,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var report = new ModDetailsReport(
                modFolder, after.Author, after.Version, after.Description, after.Notes, changed);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Mod folder", PathDisplay.Show(report.Folder)),
                    ("Author", report.Author ?? "(none)"),
                    ("Version", report.Version ?? "(none)"),
                    ("Description", report.Description ?? "(none)"),
                    ("Notes", report.Notes ?? "(none)"),
                    ("Changed", report.Changed ? "yes" : "no — it was already like that"),
                ]);

                return 0;
            });
        });
    }

    private static Command CreateSetPreview()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder.");
        var image = CliOptions.Argument<string>("image",
            "The picture to show for it: a png, jpg, webp, bmp or gif file, or the web address of one. " +
                "Copied in; the original is left alone.");

        return new Command("set-preview", "Choose the picture shown for a mod.") { folder, image }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var given = parse.GetValue(image)!;
            var picture = Uri.TryCreate(given, UriKind.Absolute, out var address) && address.Scheme is "http" or "https" or "data"
                ? await provider.GetRequiredService<IPictureDownloader>().DownloadAsync(address, cancellationToken).ConfigureAwait(false)
                : PreviewImageSource.FromFile(given);

            var preview = await provider
                .GetRequiredService<IModPreviewEditor>()
                .SetAsync(parse.GetValue(folder)!, picture, cancellationToken)
                .ConfigureAwait(false);

            var report = new ModPreviewSetReport(parse.GetValue(folder)!, preview.RelativePath, preview.Path);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows([("Folder", PathDisplay.Show(report.Folder)), ("Image", PathDisplay.Show(report.Image))]);
                return 0;
            });
        });
    }

    private static Command CreateClearPreview()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder.");

        return new Command(
            "clear-preview",
            "Remove the picture shown for a mod, so it shows none. A picture XXSM stored goes to the trash; " +
            "the author's own files are left alone.")
        {
            folder,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var cleared = await provider
                .GetRequiredService<IModPreviewEditor>()
                .ClearAsync(parse.GetValue(folder)!, cancellationToken)
                .ConfigureAwait(false);

            var report = new ModPreviewClearReport(parse.GetValue(folder)!, cleared);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Folder", PathDisplay.Show(report.Folder)),
                    ("Picture", report.Cleared ? "removed" : "there was none to remove"),
                ]);

                return 0;
            });
        });
    }
}
