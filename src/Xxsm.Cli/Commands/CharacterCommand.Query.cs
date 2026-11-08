using Xxsm.Core.Diagnostics;
using Xxsm.Packs.Characters;
using Xxsm.Packs.Hashes;
using Xxsm.Packs.Model;

namespace Xxsm.Cli.Commands;

internal static partial class CharacterCommand
{

    // Reading

    private static Command CreateList()
    {
        var game = GameOption();
        var pack = PackOption();

        var customised = CliOptions.Option<bool>("--customised", "Only the characters you have created or edited.");

        var pending = CliOptions.Option<bool>("--hashes-pending", "Only the characters with no hashes yet.");

        var hidden = CliOptions.Option<bool>("--include-hidden", "Include characters you have hidden from the grid.");

        return new Command("list", "List a game's characters.") { game, pack, customised, pending, hidden }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var rows = (parse.GetValue(hidden) ? data.Variants : [.. data.VisibleVariants])
                .Where(variant => !parse.GetValue(customised) || variant.IsCustomised)
                .Where(variant => !parse.GetValue(pending) || variant.IsHashesPending)
                .OrderBy(variant => variant.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .Select(Describe)
                .ToList();

            return CliOutput.WriteReport(parse, rows, () =>
            {
                if (rows.Count == 0)
                {
                    Console.Out.WriteLine("No characters match.");
                    return 0;
                }

                foreach (var row in rows)
                {
                    var badges = new List<string>();

                    if (row.Origin != "pack")
                    {
                        badges.Add(row.Origin);
                    }

                    if (row.HashesPending)
                    {
                        badges.Add("hashes pending");
                    }

                    if (row.Hidden)
                    {
                        badges.Add("hidden");
                    }

                    if (row.BaseCharacterId is { Length: > 0 } baseId)
                    {
                        badges.Add($"skin of {baseId}");
                    }

                    Console.Out.WriteLine(
                        $"{row.DisplayName}  ({row.InternalName})  " +
                        $"{EnglishCount.Plural(row.HashCount, "hash", "hashes")}" +
                        (badges.Count > 0 ? $"  [{string.Join(", ", badges)}]" : string.Empty));
                }

                Console.Out.WriteLine();
                Console.Out.WriteLine($"{EnglishCount.Plural(rows.Count, "character", "characters")}.");

                return 0;
            });
        });
    }

    private static Command CreateShow()
    {
        var name = CliOptions.Argument<string>("name", "The character's internal name.");
        var game = GameOption();
        var pack = PackOption();

        return new Command("show", "Show everything about one character.") { name, game, pack }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var variant = data.Find(parse.GetValue(name)!);

            if (variant is null)
            {
                CliOutput.WriteError($"There is no character called '{parse.GetValue(name)}'.");
                return 1;
            }

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(Describe(variant));
            }

            CliOutput.WriteRows(
            [
                ("Name", variant.DisplayName),
                ("Internal name", variant.InternalName),
                ("Skin of", variant.BaseCharacterId ?? "—"),
                ("Family", variant.FamilyId),
                ("Default of its family", variant.IsDefaultVariant ? "yes" : "no"),
                ("Mods folder", variant.ModFilesName),
                ("Portrait", variant.Image ?? "— (initials are drawn instead)"),
                ("Aliases", variant.Aliases.Count == 0 ? "—" : string.Join(", ", variant.Aliases)),
                ("Hashes", variant.Hashes.Count.ToString(CultureInfo.InvariantCulture)),
                ("Origin", Origin(variant.Origin)),
                ("Locked", Locked(variant)),
                ("Hidden", variant.Hidden ? "yes" : "no"),
                ("Notes", variant.Notes ?? "—"),
            ]);

            if (variant.Hashes.Count > 0)
            {
                Console.Out.WriteLine();

                foreach (var group in variant.Hashes.GroupBy(hash => hash.Kind).OrderBy(g => g.Key))
                {
                    Console.Out.WriteLine(
                        $"  {CliOutput.Camel(group.Key.ToString())}: {string.Join(", ", group.Select(h => h.Hash))}");
                }
            }

            return 0;
        });
    }

    private static void WriteNotes(IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Console.Out.WriteLine($"  note: {diagnostic.Message}");
        }
    }

    private static void WriteHashes(HashPasteResult result)
    {
        Console.Out.WriteLine(
            $"Read as {CliOutput.Camel(result.Shape.ToString())}: " +
            $"{EnglishCount.Plural(result.Hashes.Count, "hash", "hashes")}, " +
            $"{EnglishCount.Plural(result.IgnoredLines, "other line", "other lines")} ignored.");

        foreach (var (kind, count) in result.CountByKind())
        {
            Console.Out.WriteLine(
                $"  {CliOutput.Camel(kind.ToString())}: {count.ToString(CultureInfo.InvariantCulture)}");
        }

        if (result.Hashes.Count > 0)
        {
            Console.Out.WriteLine();

            foreach (var hash in result.Hashes)
            {
                Console.Out.WriteLine(
                    $"  {hash.Entry.Hash}  {CliOutput.Camel(hash.Entry.Kind.ToString())}" +
                    $"{(hash.KindWasInferred ? " (guessed)" : string.Empty)}  {hash.Evidence}");
            }
        }

        if (result.Rejected.Count > 0)
        {
            Console.Out.WriteLine();
            Console.Out.WriteLine("Not kept:");

            foreach (var rejection in result.Rejected)
            {
                var where = rejection.Line is { } line
                    ? $"line {line.ToString(CultureInfo.InvariantCulture)}: "
                    : string.Empty;

                Console.Out.WriteLine($"  {where}{rejection.Text} — {rejection.Reason}");
            }
        }
    }

    private static CharacterReport Describe(MergedVariant variant) => new(
        variant.InternalName,
        variant.DisplayName,
        variant.BaseCharacterId,
        variant.IsDefaultVariant,
        variant.ModFilesName,
        Origin(variant.Origin),
        variant.IsLocked,
        variant.LockedFields,
        variant.Hashes.Count,
        variant.IsHashesPending,
        variant.Hidden,
        variant.Aliases);

    private static CharacterEditReport Describe(CharacterEditResult result) => new(
        result.InternalName,
        result.DisplayName,
        Origin(result.Origin),
        result.Changed,
        result.RequestedInternalName,
        result.HashCount,
        [.. result.Diagnostics.Select(Message)]);

    private static HashReadReport Describe(HashPasteResult result, LearnedFromMod? learned) => new(
        CliOutput.Camel(result.Shape.ToString()),
        [
            .. result.Hashes.Select(hash => new ParsedHashReport(
                hash.Entry.Hash,
                CliOutput.Camel(hash.Entry.Kind.ToString()),
                hash.KindWasInferred,
                hash.Entry.Component,
                hash.Evidence)),
        ],
        [.. result.CountByKind().Select(pair => new KindCountReport(CliOutput.Camel(pair.Kind.ToString()), pair.Count))],
        result.Rejected,
        result.IgnoredLines,
        learned?.MatchedVariantId,
        learned is null ? null : CliOutput.Camel(learned.Decision.DecidedBy.ToString()),
        learned?.Decision.Confidence ?? 0,
        learned?.SuggestedName,
        learned?.Decision.Explanation);

    private static string Origin(VariantOrigin origin) => origin switch
    {
        VariantOrigin.Modified => "modified",
        VariantOrigin.Custom => "custom",
        _ => "pack",
    };

    private static string Locked(MergedVariant variant) => variant.IsLocked
        ? "yes — pack updates will not change it"
        : variant.LockedFields.Count > 0
            ? $"only {string.Join(", ", variant.LockedFields)}"
            : "no";
}
