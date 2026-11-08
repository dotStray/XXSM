using Xxsm.Core.Diagnostics;
using Xxsm.Packs.Characters;
using Xxsm.Packs.Portraits;

namespace Xxsm.Cli.Commands;

internal static partial class CharacterCommand
{

    // Writing

    private static Command CreateCreate()
    {
        var name = CliOptions.Argument<string>("name", "The character's name. The only thing that is required.");

        var game = GameOption();
        var pack = PackOption();

        var internalName = CliOptions.Option<string?>("--internal-name", "Override the id derived from the name.");

        var baseCharacter = CliOptions.Option<string?>("--skin-of",
            "Make this an alternate outfit of another character.");

        var modFilesName = CliOptions.Option<string?>("--mod-files-name",
            "Override the Mods sub-folder name. Defaults to the internal name.");

        var image = CliOptions.Option<string?>("--image",
            "A portrait: a picture file, which is copied into XXSM's data folder, or an https:// URL.");

        var aliases = CliOptions.Option<string[]>("--alias",
            "An extra name the sorter should accept. May be given more than once.", multiple: true);

        var notes = CliOptions.Option<string?>("--notes", "Free-text notes.");

        var hidden = CliOptions.Option<bool>("--hidden",
            "Keep it out of the grid from the start. Mods still sort under it.");

        return new Command("create", "Create a character. Only a name is required.")
        {
            name, game, pack, internalName, baseCharacter, modFilesName, image, aliases, notes, hidden,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var result = await provider.GetRequiredService<ICharacterEditor>()
                .CreateAsync(
                    data,
                    new NewCharacter
                    {
                        DisplayName = parse.GetValue(name)!,
                        InternalName = parse.GetValue(internalName),
                        BaseCharacterId = parse.GetValue(baseCharacter),
                        ModFilesName = parse.GetValue(modFilesName),
                        Image = parse.GetValue(image) is { Length: > 0 } picture
                            ? await PortraitAsync(provider, data.GameId, picture, cancellationToken).ConfigureAwait(false)
                            : null,
                        Aliases = parse.GetValue(aliases),
                        Notes = parse.GetValue(notes),
                        Hidden = parse.GetValue(hidden),
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            return Report(parse, result, "Created");
        });
    }

    private static Command CreateEdit()
    {
        var name = CliOptions.Argument<string>("name", "The character's internal name.");
        var game = GameOption();
        var pack = PackOption();

        var displayName = CliOptions.Option<string?>("--name", "The name shown in the app.");
        var modFilesName = CliOptions.Option<string?>("--mod-files-name", "The Mods sub-folder name.");
        var image = CliOptions.Option<string?>("--image",
            "A portrait: a picture file, which is copied into XXSM's data folder, or an https:// URL.");
        var notes = CliOptions.Option<string?>("--notes", "Free-text notes.");

        var baseCharacter = CliOptions.Option<string?>("--skin-of",
            "Make this an alternate outfit of another character.");

        var detach = CliOptions.Option<bool>("--detach",
            "Stop this being an outfit of anything, making it a base character.");

        var clearImage = CliOptions.Option<bool>("--clear-image",
            "Remove the portrait, so initials are drawn instead.");

        var aliases = CliOptions.Option<string[]>("--alias",
            "Replace the aliases the sorter accepts. Give none to clear them.", multiple: true);

        var hide = CliOptions.Option<bool?>("--hidden",
            "Hide this character from the grid, or show it again with --hidden false.");

        var reset = new Option<string[]>("--reset")
        {
            Description =
                "Put a field back to the pack's value. Give no field to reset the whole "
                + "character. May be given more than once.",
            AllowMultipleArgumentsPerToken = true,
            Arity = ArgumentArity.ZeroOrMore,
        };

        var resetAll = CliOptions.Option<bool>("--reset-all",
            "Discard every edit to this character and go back to the pack's version.");

        var unlock = CliOptions.Option<bool>("--unlock",
            "Keep your values but let future pack updates change them again.");

        var keepLocked = CliOptions.Option<string[]>("--keep-locked",
            "With --unlock, the fields to keep protected. May be given more than once.", multiple: true);

        return new Command("edit", "Edit a character. Editing a pack character locks it.")
        {
            name, game, pack, displayName, modFilesName, image, notes, baseCharacter,
            detach, clearImage, aliases, hide, reset, resetAll, unlock, keepLocked,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var editor = provider.GetRequiredService<ICharacterEditor>();
            var id = parse.GetValue(name)!;

            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            if (parse.GetValue(resetAll))
            {
                var reverted = await editor.ResetAsync(data, id, fields: null, cancellationToken)
                    .ConfigureAwait(false);

                return Report(parse, reverted, "Reset");
            }

            if (parse.GetValue(reset) is { Length: > 0 } fields)
            {
                var partial = await editor.ResetAsync(data, id, fields, cancellationToken).ConfigureAwait(false);
                return Report(parse, partial, "Reset");
            }

            if (parse.GetValue(unlock))
            {
                var unlocked = await editor
                    .UnlockAsync(data, id, parse.GetValue(keepLocked), cancellationToken)
                    .ConfigureAwait(false);

                return Report(parse, unlocked, "Unlocked");
            }

            var edit = new CharacterEdit
            {
                DisplayName = Field(parse, displayName),
                ModFilesName = Field(parse, modFilesName),
                Notes = Field(parse, notes),
                Image = parse.GetValue(clearImage)
                    ? EditField<string>.Cleared()
                    : parse.GetValue(image) is { Length: > 0 } picture
                        ? EditField<string>.To(
                            await PortraitAsync(provider, data.GameId, picture, cancellationToken).ConfigureAwait(false))
                        : Field(parse, image),
                BaseCharacterId = parse.GetValue(detach)
                    ? EditField<string>.Cleared()
                    : Field(parse, baseCharacter),
                Aliases = WasGiven(parse, aliases)
                    ? EditField<IReadOnlyList<string>>.To(parse.GetValue(aliases) ?? [])
                    : EditField<IReadOnlyList<string>>.Unchanged,
                Hidden = parse.GetValue(hide) is { } hiddenValue
                    ? EditField<bool>.To(hiddenValue)
                    : EditField<bool>.Unchanged,
            };

            if (edit.IsEmpty)
            {
                CliOutput.WriteError(
                    "Nothing to change. Pass one of the options above, or --reset to go back to the pack.");

                return 1;
            }

            var result = await editor.EditAsync(data, id, edit, cancellationToken).ConfigureAwait(false);
            return Report(parse, result, "Edited");
        });
    }

    private static Command CreateDelete()
    {
        var name = CliOptions.Argument<string>("name", "The custom character's internal name.");
        var game = GameOption();
        var pack = PackOption();
        var mods = ModsFolderOptions.Mods();

        var rehome = CliOptions.Option<string?>("--rehome-to", "Where its mods should go. Defaults to Others/.");

        return new Command("delete", "Delete a character you created, re-homing its mods first.")
        {
            name, game, pack, mods, rehome,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions
                .ResolveAsync(provider, parse, mods, parse.GetValue(game)!, cancellationToken)
                .ConfigureAwait(false);

            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var result = await provider.GetRequiredService<ICharacterEditor>()
                .DeleteAsync(data, parse.GetValue(name)!, modsDirectory, parse.GetValue(rehome), cancellationToken)
                .ConfigureAwait(false);

            var report = new CharacterDeleteReport(
                result.InternalName,
                result.Changed,
                result.RehomedTo,
                result.RehomedMods,
                [.. result.Diagnostics.Select(Message)],
                result.RestoreRecordPath);

            return CliOutput.WriteReport(parse, report, () =>
            {
                Console.Out.WriteLine(
                    result.Changed
                        ? $"Deleted {result.InternalName}."
                        : $"{result.InternalName} was not in your overlay; nothing to delete.");

                if (result.RehomedTo is { Length: > 0 } destination)
                {
                    Console.Out.WriteLine(
                        $"Moved {EnglishCount.Plural(result.RehomedMods.Count, "mod", "mods")} to {destination}/:");

                    foreach (var mod in result.RehomedMods)
                    {
                        Console.Out.WriteLine($"  {mod}");
                    }
                }

                WriteNotes(result.Diagnostics);

                if (result.RestoreRecordPath is { Length: > 0 } record)
                {
                    Console.Out.WriteLine($"To undo: xxsm character restore \"{record}\"");
                }

                return 0;
            });
        });
    }

    private static Command CreateRestore()
    {
        var record = CliOptions.Argument<string>("record", "The record `xxsm character delete` printed.");

        var pack = PackOption();

        return new Command(
            "restore", "Bring a deleted character back and move its mods home. Never overwrites anything.")
        {
            record, pack,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var editor = provider.GetRequiredService<ICharacterEditor>();
            var path = parse.GetValue(record)!;
            var deletion = await editor.ReadDeletionAsync(path, cancellationToken).ConfigureAwait(false);

            var data = await LoadAsync(provider, deletion.GameId, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var result = await editor.RestoreDeletedAsync(data, deletion, path, cancellationToken).ConfigureAwait(false);

            var report = new CharacterRestoreReport(
                result.InternalName,
                result.DisplayName,
                result.IsComplete,
                result.RestoredMods,
                [.. result.Skipped.Select(skip => new SkipReport(skip.Path, skip.Reason))],
                [.. result.Diagnostics.Select(Message)]);

            return CliOutput.WriteReport(parse, report, () =>
            {
                Console.Out.WriteLine(
                    result.IsComplete
                        ? $"{result.DisplayName} is back."
                        : $"{result.DisplayName} is back, but not every mod could be moved back.");

                if (result.RestoredMods.Count > 0)
                {
                    Console.Out.WriteLine(
                        $"Moved {EnglishCount.Plural(result.RestoredMods.Count, "mod", "mods")} back:");

                    foreach (var mod in result.RestoredMods)
                    {
                        Console.Out.WriteLine($"  {mod}");
                    }
                }

                foreach (var skip in result.Skipped)
                {
                    CliOutput.WriteError($"{PathDisplay.Show(skip.Path)}: {skip.Reason}");
                }

                if (!result.IsComplete)
                {
                    Console.Out.WriteLine(
                        $"Put them back where they were and run it again: xxsm character restore \"{PathDisplay.Show(path)}\"");
                }

                WriteNotes(result.Diagnostics);
                return result.IsComplete ? 0 : 1;
            }, () => result.IsComplete ? 0 : 1);
        });
    }

    // Shared

    /// <summary>A portrait given on the command line: a web address as it is, a file copied in.</summary>
    private static async Task<string> PortraitAsync(
        ServiceProvider provider, string gameId, string given, CancellationToken cancellationToken)
    {
        if (Uri.TryCreate(given, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            return given;
        }

        var path = uri is { IsFile: true } ? uri.LocalPath : Path.GetFullPath(given);

        return await provider.GetRequiredService<ICharacterPortraitStore>()
            .StoreAsync(gameId, PreviewImageSource.FromFile(path), cancellationToken)
            .ConfigureAwait(false);
    }

    private static EditField<string> Field(ParseResult parse, Option<string?> option) =>
        WasGiven(parse, option) ? EditField<string>.To(parse.GetValue(option)) : EditField<string>.Unchanged;

    /// <summary>Whether an option appeared on the command line at all, even as an empty string.</summary>
    private static bool WasGiven(ParseResult parse, Option option) =>
        parse.GetResult(option) is { Implicit: false };

    private static int Report(ParseResult parse, CharacterEditResult result, string verb)
    {
        if (parse.GetValue(GlobalOptions.Json))
        {
            return CliJson.Write(Describe(result));
        }

        Console.Out.WriteLine(
            result.Changed
                ? $"{verb} {result.DisplayName} ({result.InternalName}), now {Origin(result.Origin)}, " +
                  $"{EnglishCount.Plural(result.HashCount, "hash", "hashes")}."
                : $"Nothing changed for {result.DisplayName} ({result.InternalName}).");

        WriteNotes(result.Diagnostics);
        return 0;
    }

    private static string Message(Diagnostic diagnostic) => diagnostic.Message;
}
