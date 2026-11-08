namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm profile …</c>: saving which mods are on, and putting that back; by id or name.</summary>
internal static partial class ProfileCommand
{
    /// <summary>Builds the command.</summary>
    public static Command Create()
    {
        var command = new Command("profile", "Save which mods are switched on, and apply a saved set later.")
        {
            CreateList(),
            CreateShow(),
            CreateSave(),
            CreateUpdate(),
            CreateAdd(),
            CreateRemove(),
            CreateReplace(),
            CreateRename(),
            CreateLock(readOnly: true),
            CreateLock(readOnly: false),
            CreateDelete(),
            CreateRestore(),
            CreateApply(),
        };

        return command;
    }

    private static Argument<string> ProfileArgument() => new("profile")
    {
        Description = "The profile's name or id.",
    };

    private static Command CreateList()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        return new Command("list", "List the profiles saved for a Mods folder.") { mods, game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var profiles = provider.GetRequiredService<IProfileService>();
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var list = await profiles.ListAsync(modsDirectory, cancellationToken).ConfigureAwait(false);

            var report = new ProfileListReport(
                modsDirectory,
                profiles.GetProfilesDirectory(modsDirectory),
                [.. list.Profiles.Select(profile => Report(profile, withEntries: false))],
                list.Problems);

            return CliOutput.WriteReport(parse, report, () =>
            {
                CliOutput.WriteRows(
                [
                    ("Mods folder", PathDisplay.Show(report.ModsDirectory)),
                    ("Profiles", PathDisplay.Show(report.ProfilesDirectory)),
                ]);

                if (report.Profiles.Count == 0)
                {
                    Console.Out.WriteLine("  No profiles yet. Save one with: xxsm profile save \"<name>\"");
                }

                foreach (var profile in report.Profiles)
                {
                    Console.Out.WriteLine(
                        $"  {profile.Id}  {profile.Name}  ({EnglishCount.Plural(profile.EnabledCount, "mod", "mods")} on)" +
                        (profile.ReadOnly ? "  read-only" : string.Empty));
                }

                foreach (var problem in report.Problems)
                {
                    CliOutput.WriteError($"Could not read {PathDisplay.Show(problem.Path)}: {problem.Message}");
                }

                return report.Problems.Count > 0 ? 1 : 0;
            }, () => report.Problems.Count > 0 ? 1 : 0);
        });
    }

    private static Command CreateShow()
    {
        var mods = ModsFolderOptions.Mods();
        var game = ModsFolderOptions.Game();
        var profile = ProfileArgument();
        return new Command("show", "List the mods a profile switches on.") { profile, mods, game }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var profiles = provider.GetRequiredService<IProfileService>();
            var modsDirectory = await ModsFolderOptions.ResolveAsync(provider, parse, mods, game, cancellationToken)
                .ConfigureAwait(false);

            var plan = await profiles.PlanApplyAsync(modsDirectory, parse.GetValue(profile)!, cancellationToken)
                .ConfigureAwait(false);
            var report = Report(plan.Profile, withEntries: true);

            return CliOutput.WriteReport(parse, report, () =>
            {
                WriteProfile(report);

                foreach (var entry in report.Enabled ?? [])
                {
                    // Exact on purpose: Missing holds this profile's entries as stored, and case matters.
                    var gone = plan.Missing.Any(missing => missing.Path == entry.Path && missing.Id == entry.Id);
                    Console.Out.WriteLine($"  {(gone ? "gone" : "on  ")}  {entry.Path}");
                }

                return 0;
            });
        });
    }

    private static int WriteSaved(ParseResult parse, ProfileSaveResult saved, string verb)
    {
        var report = new ProfileSaveReport(Report(saved.Profile, withEntries: false), saved.RecordedByFolder);

        return CliOutput.WriteReport(parse, report, () =>
        {
            Console.Out.WriteLine($"{verb} '{report.Profile.Name}' ({report.Profile.Id}): " +
                                  $"{EnglishCount.Plural(report.Profile.EnabledCount, "mod", "mods")} switched on.");

            foreach (var folder in report.RecordedByFolder)
            {
                Console.Out.WriteLine(
                    $"  by folder  {PathDisplay.Show(folder)}  (its details could not be read; renaming it will lose it from the profile)");
            }

            return 0;
        });
    }

    private static int WriteProfile(ParseResult parse, ModProfile profile)
    {
        var report = Report(profile, withEntries: false);

        return CliOutput.WriteReport(parse, report, () =>
        {
            WriteProfile(report);
            return 0;
        });
    }

    private static void WriteProfile(ProfileReport report) =>
        CliOutput.WriteRows(
        [
            ("Profile", report.Name),
            ("Id", report.Id),
            ("Read-only", report.ReadOnly ? "yes" : "no"),
            ("Switched on", report.EnabledCount.ToString(CultureInfo.InvariantCulture)),
            ("Saved", report.UpdatedAt.ToString("u", CultureInfo.InvariantCulture)),
        ]);
}
