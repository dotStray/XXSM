namespace Xxsm.Cli.Commands;

/// <summary>The <c>xxsm mod</c> subcommands that change files, through the services the app uses.</summary>
internal static partial class ModOperationCommands
{
    /// <summary>Builds the subcommands.</summary>
    public static IEnumerable<Command> Create() =>
    [
        CreateList(),
        CreateSetEnabled("enable", enabled: true),
        CreateSetEnabled("disable", enabled: false),
        CreateDisableAll(),
        CreateRenameFolder(),
        CreateProposeName(),
        CreateSetDisplayName(),
        CreateSetDetails(),
        CreateMove(),
        CreateForgetFiling(),
        CreateMoveBack(),
        CreateInstall(),
        CreateDelete(
            "delete", "Move a mod to the trash. Nothing is ever unlinked.",
            "The mod folder to delete.",
            static (files, folder, mods, token) => files.DeleteAsync(folder, mods, token)),
        CreateDelete(
            "delete-empty", "Move a character folder with no mods in it to the trash. Refuses one that has a mod.",
            "The character folder to delete. It must have no mods in it.",
            static (files, folder, mods, token) => files.DeleteEmptyCharacterFolderAsync(folder, mods, token)),
        CreateRestore(),
        CreateMoveTrashOut(),
        CreateTidyLeftovers(),
        CreateSetPreview(),
        CreateClearPreview(),
    ];

    private static void Report(
        System.CommandLine.ParseResult parse,
        ModOperationResult result,
        string? filedUnder = null,
        string? filingError = null,
        bool movedByHand = false,
        string? previousFiling = null)
    {
        var report = new ModOperationReport(
            result.Kind.ToString().ToLowerInvariant(),
            result.FromPath,
            result.ToPath,
            result.Changed,
            CliOutput.Camel(result.Method.ToString()),
            result.DisambiguatedFromName,
            result.Trash is { } trashed ? CliOutput.Camel(trashed.Method.ToString()) : null,
            result.Kind == ModOperationKind.Delete ? result.Trash?.InfoFilePath : null,
            filedUnder,
            filingError,
            previousFiling);

        if (parse.GetValue(GlobalOptions.Json))
        {
            CliJson.Write(report);
            return;
        }

        var rows = new List<(string, string)>
        {
            ("Operation", report.Operation),
            ("From", report.From),
            ("To", report.To),
            ("Changed", report.Changed ? "yes" : "no — it was already like that"),
        };

        if (report.RenamedFrom is { Length: > 0 } renamed)
        {
            rows.Add(("Renamed", $"'{renamed}' was taken, so it became '{Path.GetFileName(report.To)}'"));
        }

        if (report.TrashMethod is { Length: > 0 } trash)
        {
            rows.Add(("Trash", trash));
        }

        if (report.TrashRecord is { Length: > 0 } trashRecord)
        {
            rows.Add(("Undo with", $"xxsm mod restore \"{trashRecord}\""));
        }

        if (report.FiledUnder is { Length: > 0 } filed)
        {
            rows.Add(("Filed by you", $"{filed} — auto-sort will leave it there"));
        }

        if (report.FilingError is { Length: > 0 } notRemembered)
        {
            rows.Add(("Not remembered", notRemembered));
        }

        if (movedByHand && report.Changed)
        {
            var restore = report.PreviousFiling is { Length: > 0 } previous ? $" --filed-under \"{previous}\"" : string.Empty;
            rows.Add(("Undo with", $"xxsm mod move-back \"{report.To}\" \"{report.From}\"{restore}"));
        }

        CliOutput.WriteRows(rows);
    }
}
