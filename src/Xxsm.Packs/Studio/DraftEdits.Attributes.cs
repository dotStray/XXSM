namespace Xxsm.Packs.Studio;

public static partial class DraftEdits
{

    /// <summary>Reads a value typed for an attribute: a number, a list on commas or semicolons, or one value.</summary>
    /// <param name="draft">The draft, whose game declares the attribute.</param>
    /// <param name="attributeId">The attribute's id. Capitals do not matter.</param>
    /// <param name="text">What was typed.</param>
    /// <returns>The value, or null when nothing was typed, which clears the attribute.</returns>
    /// <exception cref="ModOperationException">The game has no such attribute, or it holds a number and the text
    /// is not one.</exception>
    public static AttributeValue? ParseAttributeValue(PackDraft draft, string attributeId, string? text)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var attributes = draft.Game.Attributes ?? new Dictionary<string, AttributeDefinition>();
        var id = attributes.Keys.FirstOrDefault(k => Same(k, attributeId))
                 ?? throw new ModOperationException($"The game has no attribute called '{attributeId}'. Add it to the game first.");

        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var definition = attributes[id];

        if (definition.IsNumeric)
        {
            if (parts.Length != 1
                || !double.TryParse(
                    parts[0],
                    System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var number))
            {
                throw new ModOperationException(
                    $"'{text.Trim()}' is not a number, and {definition.DisplayName ?? id} holds a number, such as 4 or 4.5.");
            }

            return AttributeValue.FromNumber(number);
        }

        return parts.Length switch
        {
            0 => null,
            1 => AttributeValue.FromString(parts[0]),
            _ => AttributeValue.FromArray(parts),
        };
    }

    /// <summary>Sets one attribute on characters, or clears it.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="internalNames">The characters.</param>
    /// <param name="attributeId">An attribute the game declares.</param>
    /// <param name="value">The value, or null to clear it.</param>
    /// <exception cref="ModOperationException">The game has no such attribute, or a character does not
    /// exist.</exception>
    public static PackDraft SetAttribute(
        PackDraft draft,
        IReadOnlyCollection<string> internalNames,
        string attributeId,
        AttributeValue? value)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(internalNames);

        var declared = (draft.Game.Attributes ?? new Dictionary<string, AttributeDefinition>())
            .Keys
            .FirstOrDefault(k => Same(k, attributeId))
            ?? throw new ModOperationException($"The game has no attribute called '{attributeId}'. Add it to the game first.");

        var variants = draft.Variants.ToList();

        foreach (var name in internalNames)
        {
            var index = IndexOf(variants, name);
            var attributes = new Dictionary<string, AttributeValue>(
                variants[index].Attributes ?? new Dictionary<string, AttributeValue>(), StringComparer.OrdinalIgnoreCase);

            attributes.Remove(declared);

            if (value is not null)
            {
                attributes[declared] = value;
            }

            variants[index] = variants[index] with { Attributes = attributes.Count == 0 ? null : attributes };
        }

        return draft with { Variants = variants };
    }

    /// <summary>Adds one value to a listed attribute, such as <c>plasma</c> to an element.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="attributeId">The attribute.</param>
    /// <param name="valueId">The value's id. Its label is left for the attribute editor.</param>
    /// <returns>The changed draft, or the same draft when the value is listed already.</returns>
    /// <exception cref="ModOperationException">There is no such attribute, it holds a number, or the value
    /// cannot be an id.</exception>
    public static PackDraft AddAttributeValue(PackDraft draft, string attributeId, string valueId)
    {
        ArgumentNullException.ThrowIfNull(draft);

        var (key, definition) = (draft.Game.Attributes ?? new Dictionary<string, AttributeDefinition>())
            .FirstOrDefault(a => Same(a.Key, attributeId));

        if (definition is null)
        {
            throw new ModOperationException($"The game has no attribute called '{attributeId}'.");
        }

        if (definition.IsNumeric)
        {
            throw new ModOperationException(
                $"{definition.DisplayName ?? key} holds a number, so it has no list of values to add to.");
        }

        var id = Blank(valueId) ?? throw NotAnId(valueId, "a value id");

        if (!PackDrafts.IsValidId(id))
        {
            throw NotAnId(id, "a value id");
        }

        var values = (definition.Values ?? []).ToList();

        if (values.Any(v => Same(v.Id, id)))
        {
            return draft;
        }

        values.Add(new AttributeValueDefinition { Id = id });

        return SetAttributeDefinition(draft, key, definition with { Values = values });
    }

    /// <summary>Edits the game's own details.</summary>
    /// <exception cref="ModOperationException">The name would be blank.</exception>
    public static PackDraft EditGame(PackDraft draft, GameEdit edit)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(edit);

        var game = draft.Game;

        if (edit.DisplayName.IsSet)
        {
            game = game with
            {
                DisplayName = Blank(edit.DisplayName.Value) ?? throw new ModOperationException("A game needs a name."),
            };
        }

        if (edit.ShortName.IsSet)
        {
            game = game with { ShortName = Blank(edit.ShortName.Value) };
        }

        if (edit.Importer.IsSet)
        {
            game = game with { Importer = Blank(edit.Importer.Value) };
        }

        if (edit.Icon.IsSet)
        {
            game = game with { Icon = Blank(edit.Icon.Value) };
        }

        if (edit.DisabledPrefix.IsSet)
        {
            game = game with { DisabledPrefix = Blank(edit.DisabledPrefix.Value) ?? PackSchema.DefaultDisabledPrefix };
        }

        return draft with { Game = game };
    }

    /// <summary>Adds an attribute to the game, or replaces one in place.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="attributeId">The attribute's id, such as <c>element</c>.</param>
    /// <param name="definition">Its label and, for an enumerated one, its values.</param>
    /// <exception cref="ModOperationException">The id, or one of its value ids, cannot be an id.</exception>
    public static PackDraft SetAttributeDefinition(PackDraft draft, string attributeId, AttributeDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(definition);

        var id = Blank(attributeId) ?? throw NotAnId(attributeId, "an attribute id");
        if (!PackDrafts.IsValidId(id))
        {
            throw NotAnId(id, "an attribute id");
        }

        if ((definition.Values ?? []).FirstOrDefault(v => !PackDrafts.IsValidId(v.Id)) is { } bad)
        {
            throw NotAnId(bad.Id, "a value id");
        }

        var attributes = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
        var replaced = false;

        foreach (var (key, existing) in draft.Game.Attributes ?? new Dictionary<string, AttributeDefinition>())
        {
            if (Same(key, id))
            {
                attributes[key] = definition;
                replaced = true;
            }
            else
            {
                attributes[key] = existing;
            }
        }

        if (!replaced)
        {
            attributes[id] = definition;
        }

        return draft with { Game = draft.Game with { Attributes = attributes } };
    }

    /// <summary>Puts the game's attributes in a new order: filter rows and Studio columns.</summary>
    /// <param name="draft">The draft.</param>
    /// <param name="attributeIds">The attributes to lead the list; any not named follow in their old order.</param>
    /// <returns>The changed draft, or the same draft when the order is already this one.</returns>
    /// <exception cref="ModOperationException">An id is not one of the game's attributes, or is named
    /// twice.</exception>
    public static PackDraft OrderAttributes(PackDraft draft, IReadOnlyList<string> attributeIds)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(attributeIds);

        var declared = draft.Game.Attributes ?? new Dictionary<string, AttributeDefinition>();
        var ordered = new List<string>(declared.Count);

        foreach (var wanted in attributeIds)
        {
            var key = declared.Keys.FirstOrDefault(k => Same(k, wanted))
                      ?? throw new ModOperationException(
                          $"The game has no attribute called '{wanted}'. Its attributes are: " +
                          $"{(declared.Count == 0 ? "none" : string.Join(", ", declared.Keys))}.");

            if (ordered.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                throw new ModOperationException($"'{wanted}' is named twice.");
            }

            ordered.Add(key);
        }

        ordered.AddRange(declared.Keys.Where(k => !ordered.Contains(k, StringComparer.OrdinalIgnoreCase)));

        if (ordered.SequenceEqual(declared.Keys, StringComparer.Ordinal))
        {
            return draft;
        }

        var attributes = new Dictionary<string, AttributeDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in ordered)
        {
            attributes[key] = declared[key];
        }

        return draft with { Game = draft.Game with { Attributes = attributes } };
    }

    /// <summary>Removes an attribute from the game and from every character that set it.</summary>
    /// <returns>The changed draft, or the same draft when the game has no such attribute.</returns>
    public static PackDraft RemoveAttributeDefinition(PackDraft draft, string attributeId)
    {
        ArgumentNullException.ThrowIfNull(draft);

        if (draft.Game.Attributes is not { } declared || !declared.Keys.Any(k => Same(k, attributeId)))
        {
            return draft;
        }

        var attributes = declared
            .Where(pair => !Same(pair.Key, attributeId))
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);

        var variants = draft.Variants.Select(v =>
        {
            if (v.Attributes is not { } values || !values.Keys.Any(k => Same(k, attributeId)))
            {
                return v;
            }

            var kept = values.Where(pair => !Same(pair.Key, attributeId))
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.OrdinalIgnoreCase);
            return v with { Attributes = kept.Count == 0 ? null : kept };
        });

        return draft with
        {
            Game = draft.Game with { Attributes = attributes.Count == 0 ? null : attributes },
            Variants = [.. variants],
        };
    }
}
