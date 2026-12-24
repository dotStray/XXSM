using Xxsm.Packs.Characters;
using Xxsm.Packs.Hashes;
using Xxsm.Packs.Model;

namespace Xxsm.Cli.Commands;

internal static partial class CharacterCommand
{

    // Hashes

    private static Command CreateHashes() =>
        new("hashes", "Read, add and remove a character's hashes.")
        {
            CreateHashesParse(),
            CreateHashesAdd(),
            CreateHashesRemove(),
        };

    private static Command CreateHashesParse()
    {
        var file = CliOptions.Argument<string?>("file",
            "A file to read. Omit it to read standard input.", arity: ArgumentArity.ZeroOrOne);

        var command = new Command(
            "parse", "Show what XXSM makes of pasted hash text, without saving anything.") { file };

        command.SetAction(async (parse, cancellationToken) =>
        {
            var (text, source) = await ReadTextAsync(parse.GetValue(file), cancellationToken).ConfigureAwait(false);
            var result = HashPaste.Parse(text, source);

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(Describe(result, learned: null));
            }

            WriteHashes(result);
            return result.IsEmpty && result.Rejected.Count > 0 ? 1 : 0;
        });

        return command;
    }

    private static Command CreateHashesAdd()
    {
        var name = CliOptions.Argument<string>("name", "The character's internal name.");
        var game = GameOption();
        var pack = PackOption();

        var file = CliOptions.Option<string?>("--file", "Read the hash text from a file instead of standard input.");

        return new Command("add", "Add hashes to a character from pasted text or a file.")
        {
            name, game, pack, file,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var (text, source) = await ReadTextAsync(parse.GetValue(file), cancellationToken).ConfigureAwait(false);
            var parsed = HashPaste.Parse(text, source);

            if (parsed.IsEmpty)
            {
                CliOutput.WriteError("No hashes were understood. Try: xxsm character hashes parse");
                if (parse.GetValue(GlobalOptions.Json))
                {
                    return CliJson.Write(Describe(parsed, learned: null), 1);
                }

                WriteHashes(parsed);
                return 1;
            }

            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var result = await provider.GetRequiredService<ICharacterEditor>()
                .AddHashesAsync(data, parse.GetValue(name)!, parsed.Entries, cancellationToken)
                .ConfigureAwait(false);

            return Report(parse, result, "Added hashes to");
        });
    }

    private static Command CreateHashesRemove()
    {
        var name = CliOptions.Argument<string>("name", "The character's internal name.");

        var hashes = CliOptions.Argument<string[]>("hashes", "The hashes to remove.", arity: ArgumentArity.OneOrMore);

        var game = GameOption();
        var pack = PackOption();

        return new Command("remove", "Remove hashes from a character.") { name, hashes, game, pack }
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var result = await provider.GetRequiredService<ICharacterEditor>()
                .RemoveHashesAsync(data, parse.GetValue(name)!, parse.GetValue(hashes)!, cancellationToken)
                .ConfigureAwait(false);

            return Report(parse, result, "Removed hashes from");
        });
    }

    private static Command CreateLearn()
    {
        var folder = CliOptions.Argument<string>("folder", "The mod folder to read.");
        var game = GameOption();
        var pack = PackOption();

        var addTo = CliOptions.Option<string?>("--add-to",
            "Record what was found against this character, instead of only reporting it.");

        var createAs = CliOptions.Option<string?>("--create",
            "Create a character with this name and record what was found against it.");

        return new Command("learn", "Read every hash in a mod folder, and say which character it names.")
        {
            folder, game, pack, addTo, createAs,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var data = await LoadAsync(provider, parse.GetValue(game)!, parse.GetValue(pack), cancellationToken)
                .ConfigureAwait(false);

            var learned = await provider.GetRequiredService<IModHashLearner>()
                .LearnAsync(parse.GetValue(folder)!, data, default, null, cancellationToken)
                .ConfigureAwait(false);

            var editor = provider.GetRequiredService<ICharacterEditor>();
            CharacterEditResult? written = null;

            if (parse.GetValue(createAs) is { Length: > 0 } newName)
            {
                written = await editor
                    .CreateAsync(
                        data,
                        new NewCharacter { DisplayName = newName, Hashes = Entries(learned) },
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (parse.GetValue(addTo) is { Length: > 0 } existing)
            {
                written = await editor
                    .AddHashesAsync(data, existing, Entries(learned), cancellationToken)
                    .ConfigureAwait(false);
            }

            if (parse.GetValue(GlobalOptions.Json))
            {
                CliJson.Write(new CharacterLearnReport(
                    Describe(
                        new HashPasteResult
                        {
                            Hashes = learned.Hashes,
                            Rejected = [],
                            Shape = HashPasteShape.Ini,
                            IgnoredLines = 0,
                        },
                        learned),
                    written is null ? null : Describe(written)));

                return 0;
            }

            Console.Out.WriteLine(
                $"{EnglishCount.Plural(learned.Hashes.Count, "hash", "hashes")} found in " +
                $"{EnglishCount.Plural(learned.Files.Count, "file", "files")}.");

            foreach (var (kind, count) in CountByKind(learned.Hashes))
            {
                Console.Out.WriteLine(
                    $"  {CliOutput.Camel(kind.ToString())}: {count.ToString(CultureInfo.InvariantCulture)}");
            }

            Console.Out.WriteLine();
            Console.Out.WriteLine(
                learned.WasMatched
                    ? $"These name {data.Find(learned.MatchedVariantId!)?.DisplayName ?? learned.MatchedVariantId}."
                    : "These name no character XXSM knows about.");

            Console.Out.WriteLine($"  {learned.Decision.Explanation}");

            if (!learned.WasMatched)
            {
                Console.Out.WriteLine();
                Console.Out.WriteLine(
                    $"To make a character from it:  xxsm character learn '{parse.GetValue(folder)}' " +
                    $"--game {parse.GetValue(game)} --create '{learned.SuggestedName}'");
            }

            if (written is not null)
            {
                Console.Out.WriteLine();
                Report(parse, written, parse.GetValue(createAs) is { Length: > 0 } ? "Created" : "Added hashes to");
            }

            WriteNotes(learned.Diagnostics);
            return 0;
        });
    }

    private static IReadOnlyList<PackHashEntry> Entries(LearnedFromMod learned) =>
        [.. learned.Hashes.Select(hash => hash.Entry)];

    private static IReadOnlyList<(HashKind Kind, int Count)> CountByKind(IReadOnlyList<ParsedHash> hashes) =>
    [
        .. hashes
            .GroupBy(hash => hash.Entry.Kind)
            .Select(group => (Kind: group.Key, Count: group.Count()))
            .OrderByDescending(pair => pair.Count)
            .ThenBy(pair => pair.Kind),
    ];

    private static async Task<(string Text, string Source)> ReadTextAsync(
        string? file, CancellationToken cancellationToken)
    {
        if (file is { Length: > 0 })
        {
            return (await File.ReadAllTextAsync(file, cancellationToken).ConfigureAwait(false),
                Path.GetFileName(file));
        }

        return (await Console.In.ReadToEndAsync(cancellationToken).ConfigureAwait(false), "standard input");
    }
}
