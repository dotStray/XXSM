namespace Xxsm.Cli.Commands;

internal static partial class ModAddCommand
{

    /// <summary>The reading <c>--as</c> asked for, or XXSM's own when it gave none or there is no other.</summary>
    private static InstallGrouping Grouping(InstallPlan plan, string? wanted) => wanted switch
    {
        "one" when !plan.Suggested.IsOneMod && plan.Alternative is { } one => one,
        "separate" when plan.Suggested.IsOneMod && plan.Alternative is { } separate => separate,
        _ => plan.Suggested,
    };

    private static void Write(
        InstallPlan plan,
        InstallGrouping read,
        List<InstallChoice> choices,
        InstallResult? result,
        bool applied,
        bool listFiles)
    {
        Console.Out.WriteLine($"Source  {PathDisplay.Show(plan.Source)}{(plan.IsArchive ? "  (archive)" : string.Empty)}");
        Console.Out.WriteLine($"Mods    {PathDisplay.Show(plan.ModsDirectory)}");
        Console.Out.WriteLine();

        if (!plan.HasCandidates)
        {
            Console.Out.WriteLine("Nothing in it looks like a mod.");
            WriteDiagnostics(plan);
            return;
        }

        if (plan.GroupingReason is { } why && plan.Alternative is { } other)
        {
            Console.Out.WriteLine(
                ReferenceEquals(read, plan.Suggested)
                    ? $"{why} --as {(other.IsOneMod ? "one" : "separate")} installs " +
                      $"{EnglishCount.Plural(other.Candidates.Count, "mod", "mods")} instead."
                    : $"Read as {(read.IsOneMod ? "one mod" : "separate mods")}, as --as asked. {why}");
            Console.Out.WriteLine();
        }

        Console.Out.WriteLine($"{EnglishCount.Plural(read.Candidates.Count, "mod", "mods")} found:");
        Console.Out.WriteLine();

        foreach (var candidate in read.Candidates)
        {
            var selected = choices.Any(choice =>
                ReferenceEquals(choice.Candidate, candidate));

            Console.Out.WriteLine(
                $"  [{(selected ? "x" : " ")}] {candidate.Name}  ->  {candidate.SuggestedFolderName}/");

            Console.Out.WriteLine($"        {candidate.Reason}");

            Console.Out.WriteLine(
                $"        {EnglishCount.Plural(candidate.Learned.Hashes.Count, "hash", "hashes")}, " +
                $"{EnglishCount.Plural(candidate.FileCount, "file", "files")}, " +
                $"{CliOutput.Bytes(candidate.Bytes)}" +
                (candidate.PreviewPath is null ? string.Empty : ", has a preview image"));

            if (candidate.VariantIsUncertain)
            {
                Console.Out.WriteLine("        the outfit is a guess, not a hash match");
            }

            if (candidate.RelativePath is { Length: > 0 } relative)
            {
                Console.Out.WriteLine($"        at {PathDisplay.Show(relative)}");
            }

            if (listFiles)
            {
                foreach (var file in candidate.Files)
                {
                    Console.Out.WriteLine($"          {PathDisplay.Show(file)}");
                }

                if (candidate.FileListIsTruncated)
                {
                    Console.Out.WriteLine(
                        $"          … and {EnglishCount.Plural(candidate.FileCount - candidate.Files.Count, "file", "files")} more");
                }
            }

            Console.Out.WriteLine();
        }

        if (read.StrandedFiles.Count > 0)
        {
            Console.Out.WriteLine(
                $"{EnglishCount.Plural(read.StrandedFiles.Count, "file", "files")} in the source belong to no " +
                "mod and will not be installed:");

            foreach (var file in read.StrandedFiles)
            {
                Console.Out.WriteLine($"  {PathDisplay.Show(file)}");
            }

            Console.Out.WriteLine();
        }

        WriteDiagnostics(plan);

        if (result is null)
        {
            Console.Out.WriteLine(
                applied
                    ? "Nothing was selected, so nothing was installed."
                    : $"Dry run — nothing was written. Add --apply to install " +
                      $"{EnglishCount.Plural(choices.Count, "mod", "mods")}.");

            return;
        }

        Console.Out.WriteLine($"Installed {EnglishCount.Plural(result.InstalledCount, "mod", "mods")}.");

        if (result.SwitchedOff is { ChangedCount: > 0 } run)
        {
            Console.Out.WriteLine(
                $"Switched off {EnglishCount.Plural(run.ChangedCount, "other mod", "other mods")} in its character folder. " +
                $"'xxsm switches undo --run {run.RunId}' switches them back on.");
        }

        foreach (var outcome in result.Outcomes.Where(outcome => outcome.Succeeded))
        {
            Console.Out.WriteLine($"  {outcome.DestinationFolderName}/{outcome.Result!.ToName}");
        }

        foreach (var failure in result.Failures)
        {
            CliOutput.WriteError($"  failed: {failure.Choice.Candidate.Name} — {failure.Error}");
        }

        // Installed, but the metadata did not reach the disk: its own line, not a failure.
        foreach (var partial in result.MetadataFailures)
        {
            CliOutput.WriteError(
                $"  installed, but its details could not be saved: " +
                $"{partial.Choice.Candidate.Name} — {partial.MetadataError}");
        }
    }

    private static void WriteDiagnostics(InstallPlan plan)
    {
        foreach (var diagnostic in plan.Diagnostics)
        {
            Console.Out.WriteLine($"note: {diagnostic.Message}");
        }

        if (plan.Diagnostics.Count > 0)
        {
            Console.Out.WriteLine();
        }
    }

    private static InstallSwitching Switching(string? given) => given switch
    {
        "only" => InstallSwitching.OnlyThis,
        "on" => InstallSwitching.AsItIs,
        _ => InstallSwitching.Off,
    };

    private static ModAddReport Describe(
        InstallPlan plan, InstallGrouping read, IReadOnlyList<InstallChoice> choices, InstallResult? result, bool applied) => new(
        plan.Source,
        plan.IsArchive,
        plan.ModsDirectory,
        applied && result is not null,
        [
            .. read.Candidates.Select(candidate => new InstallCandidateReport(
                candidate.Name,
                candidate.RelativePath,
                candidate.SuggestedVariantId,
                candidate.SuggestedFolderName,
                candidate.Reason,
                candidate.Learned.Hashes.Count,
                candidate.FileCount,
                candidate.Bytes,
                candidate.WasIdentified,
                candidate.VariantIsUncertain,
                candidate.PreviewPath,
                choices.Any(choice => ReferenceEquals(choice.Candidate, candidate)),
                candidate.Files)),
        ],
        read.StrandedFiles,
        [
            .. (result?.Outcomes ?? []).Select(outcome => new InstallOutcomeReport(
                outcome.Choice.Candidate.Name,
                outcome.DestinationFolderName,
                outcome.InstalledPath,
                outcome.Succeeded,
                outcome.Error,
                outcome.MetadataError)),
        ],
        [.. plan.Diagnostics.Select(diagnostic => diagnostic.Message)],
        result?.SwitchedOff?.RunId,
        [.. (result?.SwitchedOff?.Outcomes ?? []).Where(outcome => outcome.Changed).Select(outcome => outcome.Switch.ModFolder)],
        read.IsOneMod ? "one" : "separate",
        plan.GroupingReason,
        plan.Alternative is null ? null : (ReferenceEquals(read, plan.Suggested) ? plan.Alternative : plan.Suggested).Candidates.Count);
}
