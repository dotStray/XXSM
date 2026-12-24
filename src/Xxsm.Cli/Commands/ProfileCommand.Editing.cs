namespace Xxsm.Cli.Commands;

internal static partial class ProfileCommand
{

    private static Command CreateSave()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var name = CliOptions.Argument<string>("name", "What to call the new profile.");
        var empty = CliOptions.Option<bool>("--empty",
            "Save a profile with no mods in it, whatever is on now. Applying it switches every mod off.");
        return new Command(
            "save",
            "Save which mods are switched on now as a new profile. A switched-on mod with no " +
            ".xxsm/mod.json is given one, so the profile can find it after a rename.")
        {
            name,
            empty,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var profiles = provider.GetRequiredService<IProfileService>();
            var saved = parse.GetValue(empty)
                ? await profiles.SaveEmptyAsync(modsDirectory, parse.GetValue(name)!, cancellationToken).ConfigureAwait(false)
                : await profiles.SaveAsync(modsDirectory, parse.GetValue(name)!, cancellationToken).ConfigureAwait(false);

            return WriteSaved(parse, saved, "Saved");
        });
    }

    private static Command CreateUpdate()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        return new Command("update", "Save which mods are switched on now over an existing profile.")
        {
            profile,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var saved = await provider.GetRequiredService<IProfileService>()
                .UpdateAsync(modsDirectory, parse.GetValue(profile)!, cancellationToken)
                .ConfigureAwait(false);

            return WriteSaved(parse, saved, "Saved over");
        });
    }

    private static Argument<string[]> ModsArgument(string description) => new("mod")
    {
        Description = description,
        Arity = ArgumentArity.OneOrMore,
    };

    /// <summary>A mod named on the command line: a folder as given, or inside the Mods folder.</summary>
    private static string ModFolder(string modsDirectory, string given) =>
        Path.IsPathRooted(given) || Directory.Exists(given)
            ? Path.GetFullPath(given)
            : Path.GetFullPath(Path.Combine(modsDirectory, given));

    private static Command CreateAdd()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        var folders = ModsArgument("Each mod's folder, switched on or off: a path, or one inside the Mods folder such as Klee/Red.");
        return new Command(
            "add",
            "Put mods in a profile without switching anything, so applying the profile switches them on. " +
            "A mod with no .xxsm/mod.json is given one, so the profile can find it after a rename.")
        {
            profile,
            folders,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var result = await provider.GetRequiredService<IProfileService>()
                .AddModsAsync(
                    modsDirectory,
                    parse.GetValue(profile)!,
                    [.. parse.GetValue(folders)!.Select(given => ModFolder(modsDirectory, given))],
                    cancellationToken)
                .ConfigureAwait(false);

            return WriteEdit(parse, result, "Added", "to", []);
        });
    }

    private static Command CreateRemove()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        var folders = ModsArgument(
            "Each mod to take out: its folder, or the path `profile show` lists, which is the only way to name a mod that has gone.");
        return new Command(
            "remove",
            "Take mods out of a profile. Switches nothing: the mods themselves are not touched.")
        {
            profile,
            folders,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);
            var service = provider.GetRequiredService<IProfileService>();
            var wanted = parse.GetValue(profile)!;
            var all = await service.ReadContentsAsync(modsDirectory, cancellationToken: cancellationToken).ConfigureAwait(false);
            var contents = all.FirstOrDefault(found => string.Equals(found.Profile.Id, wanted, StringComparison.Ordinal))
                ?? all.FirstOrDefault(found => string.Equals(found.Profile.Name, wanted, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new ProfileException($"There is no profile '{wanted}' for this Mods folder.");

            var entries = new List<ModProfileEntry>();
            var notInProfile = new List<string>();

            foreach (var given in parse.GetValue(folders)!)
            {
                var folder = ModFolder(modsDirectory, given);
                var matched = contents.Members
                    .Where(member => (member.Mod is { } mod && PathComparer.AreEqual(mod.Path, folder)) ||
                                     PathComparer.AreEqual(member.Entry.Path, given))
                    .Select(member => member.Entry)
                    .ToList();

                if (matched.Count == 0)
                {
                    notInProfile.Add(given);
                }

                entries.AddRange(matched);
            }

            var result = await service.RemoveEntriesAsync(modsDirectory, contents.Profile.Id, entries, cancellationToken)
                .ConfigureAwait(false);

            return WriteEdit(parse, result, "Took", "out of", notInProfile);
        });
    }

    private static Command CreateReplace()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        var old = CliOptions.Argument<string>("old",
            "The mod to replace: its folder, or the path `profile show` lists, which is how to name one that has gone.");
        var replacement = CliOptions.Argument<string>("new", "The mod to put in its place, switched on or off.");
        return new Command(
            "replace",
            "Put another mod in a profile where one is, such as one that has gone from the Mods folder. Switches nothing.")
        {
            profile,
            old,
            replacement,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);
            var service = provider.GetRequiredService<IProfileService>();
            var wanted = parse.GetValue(profile)!;
            var all = await service.ReadContentsAsync(modsDirectory, cancellationToken: cancellationToken).ConfigureAwait(false);
            var contents = all.FirstOrDefault(found => string.Equals(found.Profile.Id, wanted, StringComparison.Ordinal))
                ?? all.FirstOrDefault(found => string.Equals(found.Profile.Name, wanted, StringComparison.CurrentCultureIgnoreCase))
                ?? throw new ProfileException($"There is no profile '{wanted}' for this Mods folder.");
            var given = parse.GetValue(old)!;
            var folder = ModFolder(modsDirectory, given);
            var entry = contents.Members
                .FirstOrDefault(member => (member.Mod is { } mod && PathComparer.AreEqual(mod.Path, folder)) ||
                                          PathComparer.AreEqual(member.Entry.Path, given))?.Entry
                ?? throw new ProfileException($"'{contents.Profile.Name}' has nothing at '{given}'.");

            var result = await service
                .ReplaceEntryAsync(modsDirectory, contents.Profile.Id, entry, ModFolder(modsDirectory, parse.GetValue(replacement)!), cancellationToken)
                .ConfigureAwait(false);

            return WriteEdit(parse, result, "Put", "in", []);
        });
    }

    private static int WriteEdit(ParseResult parse, ProfileEditResult result, string verb, string preposition, List<string> notInProfile)
    {
        var report = new ProfileEditReport(
            Report(result.Profile, withEntries: false),
            [.. result.Changed.Select(entry => new ProfileEntryReport(entry.Id, entry.Path, entry.Name))],
            result.AlreadyThere,
            result.RecordedByFolder,
            notInProfile);

        return CliOutput.WriteReport(parse, report, () =>
        {
            Console.Out.WriteLine(report.Changed.Count == 0
                ? $"Nothing changed in '{report.Profile.Name}'."
                : $"{verb} {EnglishCount.Plural(report.Changed.Count, "mod", "mods")} {preposition} '{report.Profile.Name}'. " +
                  "Nothing was switched on or off.");

            foreach (var entry in report.Changed)
            {
                Console.Out.WriteLine($"  {PathDisplay.Show(entry.Path)}");
            }

            if (report.AlreadyThere > 0)
            {
                Console.Out.WriteLine($"  {EnglishCount.Plural(report.AlreadyThere, "mod was", "mods were")} in it already.");
            }

            foreach (var folder in report.RecordedByFolder)
            {
                Console.Out.WriteLine(
                    $"  by folder  {PathDisplay.Show(folder)}  (its details could not be read; renaming it will lose it from the profile)");
            }

            foreach (var given in notInProfile)
            {
                Console.Out.WriteLine($"  not in the profile  {given}");
            }

            return notInProfile.Count > 0 ? 1 : 0;
        }, () => notInProfile.Count > 0 ? 1 : 0);
    }

    private static Command CreateRename()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        var name = CliOptions.Argument<string>("new-name", "The profile's new name.");
        return new Command("rename", "Give a profile a different name.") { profile, name, mods, game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var renamed = await provider.GetRequiredService<IProfileService>()
                .RenameAsync(modsDirectory, parse.GetValue(profile)!, parse.GetValue(name)!, cancellationToken)
                .ConfigureAwait(false);

            return WriteProfile(parse, renamed);
        });
    }

    private static Command CreateLock(bool readOnly)
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        return new Command(
            readOnly ? "lock" : "unlock",
            readOnly
                ? "Make a profile read-only: it can still be applied, but not saved over, renamed or deleted."
                : "Make a read-only profile editable again.")
        {
            profile,
            mods,
            game,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var changed = await provider.GetRequiredService<IProfileService>()
                .SetReadOnlyAsync(modsDirectory, parse.GetValue(profile)!, readOnly, cancellationToken)
                .ConfigureAwait(false);

            return WriteProfile(parse, changed);
        });
    }

    private static Command CreateDelete()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        return new Command("delete", "Move a profile to the trash. It can be restored.") { profile, mods, game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var profiles = provider.GetRequiredService<IProfileService>();
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var found = (await profiles.PlanApplyAsync(modsDirectory, parse.GetValue(profile)!, cancellationToken)
                .ConfigureAwait(false)).Profile;
            var trashed = await profiles.DeleteAsync(modsDirectory, found.Id, cancellationToken).ConfigureAwait(false);

            var report = new ProfileDeleteReport(found.Id, found.Name, trashed.TrashedPath, trashed.InfoFilePath);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Deleted", report.Name),
                    ("Now at", PathDisplay.Show(report.TrashedPath)),
                    ("Put back with", $"xxsm profile restore \"{report.RestoreRecord}\""),
                ]);

                return 0;
            });
        });
    }

    private static Command CreateRestore()
    {
        var record = CliOptions.Argument<string>("record", "The .trashinfo file that xxsm profile delete printed.");

        return new Command("restore", "Put a deleted profile back.") { record }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var trashed = await provider.GetRequiredService<ITrashService>()
                .ReadRecordAsync(parse.GetValue(record)!, cancellationToken)
                .ConfigureAwait(false);

            await provider.GetRequiredService<IProfileService>()
                .RestoreAsync(trashed, cancellationToken)
                .ConfigureAwait(false);

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(new ProfileRestoreReport(trashed.OriginalPath));
            }

            Console.Out.WriteLine($"Restored {PathDisplay.Show(trashed.OriginalPath)}");

            return 0;
        });
    }
}
