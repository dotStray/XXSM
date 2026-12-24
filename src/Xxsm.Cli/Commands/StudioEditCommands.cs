using Xxsm.Packs.Characters;
using Xxsm.Packs.Hashes;
using Xxsm.Packs.Model;

namespace Xxsm.Cli.Commands;

/// <summary>The edits Pack Studio's table and editor make, one command each, saved at once.</summary>
internal static class StudioEditCommands
{
    /// <summary>Builds <c>xxsm studio character</c>.</summary>
    public static Command CreateCharacter() =>
        new("character", "Add, change, link and delete a draft's characters.")
        {
            CreateAdd(),
            CreateSet(),
            CreateLink(),
            CreateDefault(),
            CreateRename(),
            CreateDelete(),
            CreatePicture(),
            CreateHashes(),
        };

    private static Argument<string[]> Names() => new("characters")
    {
        Description = "The characters' internal names.",
        Arity = ArgumentArity.OneOrMore,
    };

    /// <summary>Loads a draft, applies one edit, saves it, and reports the change.</summary>
    internal static async Task<int> EditAsync(
        ParseResult parse,
        string gameId,
        Func<ServiceProvider, PackDraft, CancellationToken, Task<(PackDraft Draft, IReadOnlyList<string> Changed, IReadOnlyList<string> Notes)>> edit,
        CancellationToken cancellationToken)
    {
        await using var provider = CliHost.Build(parse);
        var draft = await StudioCommand.LoadAsync(provider, gameId, cancellationToken).ConfigureAwait(false);
        var (changed, names, notes) = await edit(provider, draft, cancellationToken).ConfigureAwait(false);

        await StudioCommand.SaveAsync(provider, changed, cancellationToken).ConfigureAwait(false);

        if (parse.GetValue(GlobalOptions.Json))
        {
            return CliJson.Write(new StudioEditReport(draft.GameId, names, notes));
        }

        Console.Out.WriteLine(names.Count == 0 ? "Nothing changed." : $"Changed: {string.Join(", ", names)}");

        foreach (var note in notes)
        {
            Console.Out.WriteLine($"  {note}");
        }

        return 0;
    }

    private static Command CreateAdd()
    {
        var game = StudioCommand.GameArgument();
        var name = CliOptions.Argument<string>("name", "The character's name. The only thing that is required.");
        var internalName = CliOptions.Option<string?>("--internal-name",
            "The id to use instead of one made from the name.");
        var skinOf = CliOptions.Option<string?>("--skin-of", "Make it an outfit of this character.");
        var aliases = CliOptions.Option<string[]>("--alias",
            "Another name for it. May be given more than once.", multiple: true);
        var notes = CliOptions.Option<string?>("--notes", "Free-text notes.");

        var command = new Command("add", "Add a character to a draft. Only a name is required.")
        {
            game, name, internalName, skinOf, aliases, notes,
        };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, (_, draft, _) =>
        {
            var added = DraftEdits.AddCharacter(draft, new NewCharacter
            {
                DisplayName = parse.GetValue(name)!,
                InternalName = parse.GetValue(internalName),
                BaseCharacterId = parse.GetValue(skinOf),
                Aliases = parse.GetValue(aliases),
                Notes = parse.GetValue(notes),
            });

            IReadOnlyList<string> changed = [added.InternalName];
            IReadOnlyList<string> said = added.RequestedInternalName is { } wanted
                ? [$"'{wanted}' was taken, so it is '{added.InternalName}'."]
                : [];

            return Task.FromResult((added.Draft, changed, said));
        }, cancellationToken));

        return command;
    }

    private static Command CreateSet()
    {
        var game = StudioCommand.GameArgument();
        var names = Names();
        var displayName = CliOptions.Option<string?>("--name", "A new name. Only with one character.");
        var attributes = CliOptions.Option<string[]>("--attribute",
            "Set an attribute as ID=VALUE; separate several values with ',' or ';', or leave VALUE empty to clear it. May be given more than once.", multiple: true);
        var aliasPrefix = CliOptions.Option<string?>("--alias-prefix",
            "Add an alias: this, then each character's name.");
        var aliasSuffix = CliOptions.Option<string?>("--alias-suffix",
            "Add an alias: each character's name, then this.");
        var hidden = CliOptions.Option<bool?>("--hidden", "Hide them from the grid, or show them with --hidden false.");
        var modFilesName = CliOptions.Option<string?>("--mod-files-name",
            "The folder mods are filed in. Only with one character.");
        var notes = CliOptions.Option<string?>("--notes", "Free-text notes.");

        var command = new Command("set", "Change characters' details. Several characters at once, like the table's bulk actions.")
        {
            game, names, displayName, attributes, aliasPrefix, aliasSuffix, hidden, modFilesName, notes,
        };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, (_, draft, _) =>
        {
            var ids = parse.GetValue(names)!;

            if ((parse.GetValue(displayName) is not null || parse.GetValue(modFilesName) is not null) && ids.Length != 1)
            {
                throw new ModOperationException("--name and --mod-files-name change one character at a time.");
            }

            var edit = new CharacterEdit
            {
                DisplayName = parse.GetValue(displayName) is { } name ? EditField<string>.To(name) : default,
                ModFilesName = parse.GetValue(modFilesName) is { } folder ? EditField<string>.To(folder) : default,
                Notes = parse.GetValue(notes) is { } text ? EditField<string>.To(text) : default,
                Hidden = parse.GetValue(hidden) is { } hide ? EditField<bool>.To(hide) : default,
            };

            var notesSaid = new List<string>();

            if (!edit.IsEmpty)
            {
                foreach (var id in ids)
                {
                    var result = DraftEdits.EditCharacter(draft, id, edit);
                    draft = result.Draft;
                    notesSaid.AddRange(result.Notes);
                }
            }

            foreach (var assignment in parse.GetValue(attributes) ?? [])
            {
                var parts = assignment.Split('=', 2);

                if (parts.Length != 2)
                {
                    throw new ModOperationException($"'{assignment}' is not ID=VALUE.");
                }

                draft = DraftEdits.SetAttribute(draft, ids, parts[0].Trim(), DraftEdits.ParseAttributeValue(draft, parts[0].Trim(), parts[1]));
            }

            if (parse.GetValue(aliasPrefix) is not null || parse.GetValue(aliasSuffix) is not null)
            {
                draft = DraftEdits.AddAlias(draft, ids, parse.GetValue(aliasPrefix), parse.GetValue(aliasSuffix));
            }

            return Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>((draft, ids, notesSaid));
        }, cancellationToken));

        return command;
    }

    private static Command CreateLink()
    {
        var game = StudioCommand.GameArgument();
        var names = Names();
        var skinOf = CliOptions.Option<string?>("--skin-of", "Make them outfits of this character.");
        var asBase = CliOptions.Option<bool>("--base",
            "Make them characters in their own right, not outfits of anyone.");

        var command = new Command("link", "Make characters outfits of another, or undo a wrong link with --base.")
        {
            game, names, skinOf, asBase,
        };

        command.SetAction((parse, cancellationToken) =>
        {
            if (parse.GetValue(asBase) == parse.GetValue(skinOf) is { Length: > 0 })
            {
                return Task.FromResult(CliOutput.Fail(parse, "Say either --skin-of <character> or --base."));
            }

            return EditAsync(parse, parse.GetValue(game)!, (_, draft, _) =>
            {
                var result = DraftEdits.SetBase(draft, parse.GetValue(names)!, parse.GetValue(asBase) ? null : parse.GetValue(skinOf));
                return Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>((result.Draft, parse.GetValue(names)!, result.Notes));
            }, cancellationToken);
        });

        return command;
    }

    private static Command CreateDefault()
    {
        var game = StudioCommand.GameArgument();
        var name = CliOptions.Argument<string>("character", "The outfit to make its family's default.");

        var command = new Command("default", "Make one outfit its family's default, used when a mod cannot be told apart.") { game, name };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, (_, draft, _) =>
            Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>(
                (DraftEdits.SetDefault(draft, parse.GetValue(name)!), [parse.GetValue(name)!], [])),
            cancellationToken));

        return command;
    }

    private static Command CreateRename()
    {
        var game = StudioCommand.GameArgument();
        var from = CliOptions.Argument<string>("character", "The character's internal name now.");
        var to = CliOptions.Argument<string>("new-internal-name", "Its new internal name.");

        var command = new Command("rename", "Give a character a different internal name, keeping its hashes and outfits.") { game, from, to };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, (_, draft, _) =>
            Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>(
                (DraftEdits.RenameCharacter(draft, parse.GetValue(from)!, parse.GetValue(to)!), [parse.GetValue(to)!], [])),
            cancellationToken));

        return command;
    }

    private static Command CreateDelete()
    {
        var game = StudioCommand.GameArgument();
        var names = Names();

        var command = new Command("delete", "Delete characters from the draft. Their outfits become characters in their own right.") { game, names };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, (_, draft, _) =>
        {
            var result = DraftEdits.DeleteCharacters(draft, parse.GetValue(names)!);
            IReadOnlyList<string> deleted = [.. draft.Variants.Select(v => v.InternalName).Except(result.Draft.Variants.Select(v => v.InternalName), StringComparer.Ordinal)];
            return Task.FromResult((result.Draft, deleted, result.Notes));
        }, cancellationToken));

        return command;
    }

    private static Command CreatePicture()
    {
        var game = StudioCommand.GameArgument();
        var name = CliOptions.Argument<string>("character", "The character.");
        var file = CliOptions.Argument<string>("file", "A PNG, JPEG or WebP picture. It is copied into the draft.");

        var command = new Command("picture", "Give a character a portrait from a picture file.") { game, name, file };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, async (provider, draft, token) =>
        {
            var id = draft.Variants.FirstOrDefault(v => string.Equals(v.InternalName, parse.GetValue(name), StringComparison.OrdinalIgnoreCase))?.InternalName
                     ?? throw new ModOperationException($"There is no character called '{parse.GetValue(name)}' in this draft.");

            var image = await provider.GetRequiredService<IStudioDraftStore>()
                .StoreImageAsync(draft.GameId, id, Path.GetFullPath(parse.GetValue(file)!), token)
                .ConfigureAwait(false);

            var result = DraftEdits.EditCharacter(draft, id, new CharacterEdit { Image = EditField<string>.To(image) });
            return (result.Draft, (IReadOnlyList<string>)[id], result.Notes);
        }, cancellationToken));

        return command;
    }

    private static Command CreateHashes()
    {
        var game = StudioCommand.GameArgument();
        var name = CliOptions.Argument<string>("character", "The character.");
        var paste = CliOptions.Option<bool>("--paste",
            "Add the hashes in text read from standard input: an INI section, a hash.json, or one hash per line.");
        var replace = CliOptions.Option<bool>("--replace",
            "With --paste: the pasted hashes become the character's whole list, and any others are removed.");
        var remove = CliOptions.Option<string[]>("--remove",
            "A hash to remove. May be given more than once.", multiple: true);

        var command = new Command("hashes", "Add hashes to a character from pasted text, replace them all, or remove some.")
        {
            game, name, paste, replace, remove,
        };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, async (_, draft, token) =>
        {
            var id = parse.GetValue(name)!;
            var notes = new List<string>();

            if (parse.GetValue(replace) && !parse.GetValue(paste))
            {
                throw new ModOperationException("--replace needs --paste: the pasted hashes are what replaces the list.");
            }

            if (parse.GetValue(paste))
            {
                var text = await Console.In.ReadToEndAsync(token).ConfigureAwait(false);
                var parsed = HashPaste.Parse(text);

                if (parse.GetValue(replace))
                {
                    if (parsed.IsEmpty && !string.IsNullOrWhiteSpace(text))
                    {
                        throw new ModOperationException("The pasted text holds no hashes; the character's list was not changed.");
                    }

                    var replaced = DraftEdits.ReplaceHashes(draft, id, parsed.Entries);
                    draft = replaced.Draft;
                    notes.Add(
                        $"Added {EnglishCount.Plural(replaced.Added, "hash", "hashes")} and removed " +
                        $"{EnglishCount.Plural(replaced.Removed, "hash", "hashes")}.");
                }
                else
                {
                    var added = DraftEdits.AddHashes(draft, id, parsed.Entries);
                    draft = added.Draft;
                    notes.Add($"Added {EnglishCount.Plural(added.Count, "hash", "hashes")}.");
                }

                notes.AddRange(parsed.Rejected.Select(r => $"Not a hash: {r.Text} — {r.Reason}"));
            }

            if (parse.GetValue(remove) is { Length: > 0 } hashes)
            {
                var removed = DraftEdits.RemoveHashes(draft, id, hashes);
                draft = removed.Draft;
                notes.Add($"Removed {EnglishCount.Plural(removed.Count, "hash", "hashes")}.");
            }

            return (draft, (IReadOnlyList<string>)[id], (IReadOnlyList<string>)notes);
        }, cancellationToken));

        return command;
    }

    /// <summary>Builds <c>xxsm studio attribute</c> — the attribute editor.</summary>
    public static Command CreateAttribute()
    {
        var setGame = StudioCommand.GameArgument();
        var setId = CliOptions.Argument<string>("attribute", "The attribute's id, such as element.");
        var label = CliOptions.Option<string?>("--label", "The name shown on its filter chip.");
        var number = CliOptions.Option<bool>("--number", "It holds a number, such as a rarity.");
        var values = CliOptions.Option<string[]>("--value",
            "One value it can have, as ID or ID=Label. May be given more than once.", multiple: true);

        var set = new Command("set", "Add an attribute to the game, or replace one. The grid's filter chips come from these.")
        {
            setGame, setId, label, number, values,
        };

        set.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(setGame)!, (_, draft, _) =>
        {
            var definition = new AttributeDefinition
            {
                DisplayName = parse.GetValue(label),
                Kind = parse.GetValue(number) ? "number" : null,
                Values = parse.GetValue(number)
                    ? null
                    : [.. (parse.GetValue(values) ?? []).Select(v => v.Split('=', 2, StringSplitOptions.TrimEntries))
                        .Select(p => new AttributeValueDefinition { Id = p[0], DisplayName = p.Length == 2 ? p[1] : null })],
            };

            return Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>(
                (DraftEdits.SetAttributeDefinition(draft, parse.GetValue(setId)!, definition), [parse.GetValue(setId)!], []));
        }, cancellationToken));

        var removeGame = StudioCommand.GameArgument();
        var removeId = CliOptions.Argument<string>("attribute", "The attribute's id.");
        var remove = new Command("remove", "Remove an attribute from the game and from every character.") { removeGame, removeId };

        remove.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(removeGame)!, (_, draft, _) =>
            Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>(
                (DraftEdits.RemoveAttributeDefinition(draft, parse.GetValue(removeId)!), [parse.GetValue(removeId)!], [])),
            cancellationToken));

        var orderGame = StudioCommand.GameArgument();
        var orderIds = CliOptions.Argument<string[]>("attributes",
            "Attribute ids in the order wanted. Any not named keep their order after these.", arity: ArgumentArity.OneOrMore);
        var order = new Command(
            "order",
            "Put the game's attributes in a new order: the order of the grid's filter rows and the table's columns.")
        {
            orderGame, orderIds,
        };

        order.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(orderGame)!, (_, draft, _) =>
        {
            var ordered = DraftEdits.OrderAttributes(draft, parse.GetValue(orderIds)!);
            return Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>(
                (ordered, [.. ordered.Game.Attributes?.Keys ?? []], []));
        }, cancellationToken));

        var addGame = StudioCommand.GameArgument();
        var addId = CliOptions.Argument<string>("attribute", "The attribute's id, such as element.");
        var addValue = CliOptions.Argument<string>("value",
            "The value's id, such as plasma. Give it a label later with 'set'.");
        var addValueCommand = new Command(
            "add-value",
            "Add one value to an attribute's list, keeping the others: the fix for a character set to a value its attribute does not list.")
        {
            addGame, addId, addValue,
        };

        addValueCommand.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(addGame)!, (_, draft, _) =>
        {
            var changed = DraftEdits.AddAttributeValue(draft, parse.GetValue(addId)!, parse.GetValue(addValue)!);

            return Task.FromResult<(PackDraft, IReadOnlyList<string>, IReadOnlyList<string>)>(
                ReferenceEquals(changed, draft)
                    ? (draft, [], [$"'{parse.GetValue(addValue)}' is already one of its values."])
                    : (changed, [parse.GetValue(addId)!], [$"Added '{parse.GetValue(addValue)}'."]));
        }, cancellationToken));

        return new Command("attribute", "Define the game's attributes, such as an element or a rarity.") { set, addValueCommand, remove, order };
    }

    /// <summary>Builds <c>xxsm studio game</c>.</summary>
    public static Command CreateGame()
    {
        var game = StudioCommand.GameArgument();
        var name = CliOptions.Option<string?>("--name", "The game's name.");
        var shortName = CliOptions.Option<string?>("--short-name", "A short form of the name.");
        var importer = CliOptions.Option<string?>("--importer", "The folder name XXMI uses for this game.");
        var icon = CliOptions.Option<string?>("--icon",
            "A PNG, JPEG or WebP picture for the game's icon. It is copied into the draft.");
        var mods = CliOptions.Option<string?>("--mods", "The game's Mods folder, which 'xxsm studio try' uses.");

        var command = new Command("game", "Change the game's own details.") { game, name, shortName, importer, icon, mods };

        command.SetAction((parse, cancellationToken) => EditAsync(parse, parse.GetValue(game)!, async (provider, draft, token) =>
        {
            var changed = new List<string>();

            var edit = new GameEdit
            {
                DisplayName = parse.GetValue(name) is { } n ? EditField<string>.To(n) : default,
                ShortName = parse.GetValue(shortName) is { } s ? EditField<string>.To(s) : default,
                Importer = parse.GetValue(importer) is { } i ? EditField<string>.To(i) : default,
            };

            if (parse.GetValue(icon) is { Length: > 0 } picture)
            {
                var stored = await provider.GetRequiredService<IStudioDraftStore>()
                    .StoreImageAsync(draft.GameId, "_game", Path.GetFullPath(picture), token)
                    .ConfigureAwait(false);
                edit = edit with { Icon = EditField<string>.To(stored) };
                changed.Add("icon");
            }

            draft = DraftEdits.EditGame(draft, edit);

            if (parse.GetValue(mods) is { Length: > 0 } folder)
            {
                draft = draft with { Info = draft.Info with { ModsDirectory = Path.GetFullPath(folder) } };
                changed.Add("mods folder");
            }

            if (edit.DisplayName.IsSet)
            {
                changed.Add("name");
            }

            if (edit.ShortName.IsSet)
            {
                changed.Add("short name");
            }

            if (edit.Importer.IsSet)
            {
                changed.Add("importer");
            }

            return (draft, (IReadOnlyList<string>)changed, (IReadOnlyList<string>)[]);
        }, cancellationToken));

        return command;
    }
}
