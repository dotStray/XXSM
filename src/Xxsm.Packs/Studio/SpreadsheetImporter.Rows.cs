namespace Xxsm.Packs.Studio;

public sealed partial class SpreadsheetImporter
{

    /// <summary>Works out what importing a table would do with a given column mapping. Pure.</summary>
    /// <param name="draft">The draft it would be imported into.</param>
    /// <param name="source">The file the table came from; relative portrait paths are found beside it.</param>
    /// <param name="table">The table.</param>
    /// <param name="columns">What each column is for.</param>
    public static SpreadsheetImportPlan Build(
        PackDraft draft,
        string source,
        DelimitedTable table,
        IReadOnlyList<SpreadsheetColumn> columns)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        ArgumentNullException.ThrowIfNull(table);
        ArgumentNullException.ThrowIfNull(columns);

        var diagnostics = new List<Diagnostic>();

        if (table.UnterminatedQuote)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Warning,
                StudioImportCodes.UnreadableFile,
                "A cell starts with a quote mark that is never closed, so everything after it was read as one cell. " +
                "Check the file for a stray quote."));
        }

        if (table.Header.Count == 0)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Warning, StudioImportCodes.NothingFound, $"'{PathDisplay.Show(source)}' is empty."));
        }

        var mapped = columns.Where(c => c.Field != SpreadsheetField.Ignore).ToList();

        if (table.Header.Count > 0
            && !mapped.Exists(c => c.Field is SpreadsheetField.InternalName or SpreadsheetField.DisplayName))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticSeverity.Warning,
                StudioImportCodes.NothingFound,
                "No column is used for a character's name or internal name, so no row can say which character " +
                "it is. Choose which column holds the names."));
        }

        var folder = Path.GetDirectoryName(source) ?? string.Empty;
        var existing = CharacterImports.VariantsById(draft);
        var byDisplayName = existing.Values
            .Where(v => !string.IsNullOrWhiteSpace(v.DisplayName))
            .GroupBy(v => v.DisplayName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var sheetNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in table.Rows)
        {
            var (id, display) = Identify(row, mapped, existing, byDisplayName);
            if (id is not null && PackDrafts.IsValidId(id))
            {
                sheetNames.TryAdd(id, id);
                if (display is not null)
                {
                    sheetNames.TryAdd(display, id);
                }
            }
        }

        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<SpreadsheetImportRow>(table.Rows.Count);

        foreach (var row in table.Rows)
        {
            rows.Add(BuildRow(row, mapped, draft.Game, folder, existing, byDisplayName, sheetNames, seen));
        }

        return new SpreadsheetImportPlan
        {
            Source = source,
            Table = table,
            Columns = columns,
            Rows = rows,
            Diagnostics = diagnostics,
        };
    }

    private static SpreadsheetImportRow BuildRow(
        DelimitedRow row,
        List<SpreadsheetColumn> mapped,
        GameDefinition game,
        string folder,
        Dictionary<string, PackVariant> existing,
        Dictionary<string, PackVariant> byDisplayName,
        Dictionary<string, string> sheetNames,
        Dictionary<string, int> seen)
    {
        var notes = new List<string>();
        var (id, display) = Identify(row, mapped, existing, byDisplayName);

        if (id is null)
        {
            return Invalid(row.Line, null, "It has no name, so there is no telling which character it is.");
        }

        if (!PackDrafts.IsValidId(id))
        {
            return Invalid(
                row.Line,
                null,
                $"'{id}' cannot be an internal name — only letters, digits, underscores and hyphens are allowed.");
        }

        if (seen.TryGetValue(id, out var firstLine))
        {
            return Invalid(row.Line, id, $"It is the same character as row {Number(firstLine)}.");
        }

        seen[id] = row.Line;

        var before = existing.GetValueOrDefault(id);
        var variant = before ?? new PackVariant
        {
            InternalName = id,
            DisplayName = display ?? id,
            ModFilesName = id,
            IsDefaultVariant = true,
        };

        string? imageFile = null;
        var setsDefault = false;
        var setsBase = false;

        foreach (var column in mapped)
        {
            var value = row.Cell(column.Index).Trim();

            if (value.Length == 0)
            {
                continue;
            }

            switch (column.Field)
            {
                case SpreadsheetField.DisplayName:
                    variant = variant with { DisplayName = value };
                    break;

                case SpreadsheetField.BaseCharacter:
                    if (sheetNames.TryGetValue(value, out var baseFromSheet)
                        || (existing.TryGetValue(value, out var baseVariant) && (baseFromSheet = baseVariant.InternalName) is not null)
                        || (byDisplayName.TryGetValue(value, out baseVariant) && (baseFromSheet = baseVariant.InternalName) is not null))
                    {
                        if (!string.Equals(baseFromSheet, id, StringComparison.OrdinalIgnoreCase))
                        {
                            variant = variant with { BaseCharacterId = baseFromSheet };
                            setsBase = true;
                        }
                    }
                    else
                    {
                        notes.Add($"{column.Header} says '{value}', which is not a character in the pack or the sheet.");
                        variant = variant with { BaseCharacterId = value };
                        setsBase = true;
                    }

                    break;

                case SpreadsheetField.IsDefault:
                    if (ParseYesNo(value) is { } isDefault)
                    {
                        variant = variant with { IsDefaultVariant = isDefault };
                        setsDefault = true;
                    }
                    else
                    {
                        notes.Add($"'{value}' in {column.Header} is not yes or no, so it was left as it is.");
                    }

                    break;

                case SpreadsheetField.Hidden:
                    if (ParseYesNo(value) is { } hidden)
                    {
                        variant = variant with { Hidden = hidden };
                    }
                    else
                    {
                        notes.Add($"'{value}' in {column.Header} is not yes or no, so it was left as it is.");
                    }

                    break;

                case SpreadsheetField.Aliases:
                    variant = variant with { Aliases = SplitList(value) };
                    break;

                case SpreadsheetField.ModFilesName:
                    variant = variant with { ModFilesName = value };
                    break;

                case SpreadsheetField.ReleaseDate:
                    variant = variant with { ReleaseDate = value };
                    break;

                case SpreadsheetField.Notes:
                    variant = variant with { Notes = value };
                    break;

                case SpreadsheetField.Image:
                    var (image, file, note) = ResolveImage(value, folder);
                    if (note is not null)
                    {
                        notes.Add(note);
                    }

                    if (image is not null)
                    {
                        variant = variant with { Image = image };
                    }

                    imageFile = file ?? imageFile;
                    break;

                case SpreadsheetField.Attribute when column.AttributeId is not null:
                    var (attribute, attributeNote) = ParseAttribute(value, column, game);
                    if (attributeNote is not null)
                    {
                        notes.Add(attributeNote);
                    }

                    if (attribute is not null)
                    {
                        var values = new Dictionary<string, AttributeValue>(
                            variant.Attributes ?? new Dictionary<string, AttributeValue>(), StringComparer.OrdinalIgnoreCase)
                        {
                            [column.AttributeId] = attribute,
                        };
                        variant = variant with { Attributes = values };
                    }

                    break;
            }
        }

        if (setsBase && !setsDefault)
        {
            variant = variant with { IsDefaultVariant = variant.BaseCharacterId is null };
        }

        var changed = before is null ? [] : ChangedFields(before, variant);
        var action = before is null
            ? SpreadsheetRowAction.Create
            : changed.Count > 0 || imageFile is not null ? SpreadsheetRowAction.Update : SpreadsheetRowAction.Unchanged;

        return new SpreadsheetImportRow
        {
            Line = row.Line,
            InternalName = variant.InternalName,
            Action = action,
            Variant = variant,
            ChangedFields = changed,
            ImageFile = imageFile,
            SelectedByDefault = action is SpreadsheetRowAction.Create or SpreadsheetRowAction.Update,
            Notes = notes,
        };
    }

    /// <summary>Which character a row is about: by internal name, else display name, else a new id.</summary>
    private static (string? Id, string? Display) Identify(
        DelimitedRow row,
        List<SpreadsheetColumn> mapped,
        Dictionary<string, PackVariant> existing,
        Dictionary<string, PackVariant> byDisplayName)
    {
        string? Value(SpreadsheetField field) =>
            mapped.Find(c => c.Field == field) is { } column && row.Cell(column.Index).Trim() is { Length: > 0 } text
                ? text
                : null;

        var id = Value(SpreadsheetField.InternalName);
        var display = Value(SpreadsheetField.DisplayName);

        if (id is not null)
        {
            return (existing.TryGetValue(id, out var byId) ? byId.InternalName : id, display);
        }

        if (display is null)
        {
            return (null, null);
        }

        if (byDisplayName.TryGetValue(display, out var named))
        {
            return (named.InternalName, display);
        }

        var slug = CharacterNames.Slugify(display);
        return (existing.TryGetValue(slug, out var bySlug) ? bySlug.InternalName : slug, display);
    }

    private static (string? Image, string? File, string? Note) ResolveImage(string value, string folder)
    {
        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
        {
            return (value, null, null);
        }

        var candidate = Path.IsPathRooted(value) ? value : Path.Combine(folder, value);

        if (PathComparer.TryResolveExisting(candidate, out var found) && File.Exists(found))
        {
            return StudioDraftStore.ImageExtensions.Contains(Path.GetExtension(found).ToLowerInvariant(), StringComparer.Ordinal)
                ? (null, found, null)
                : (null, null, $"'{value}' is not a PNG, JPEG or WebP picture, so the portrait was left as it is.");
        }

        if (value.StartsWith(PackSchema.ImagesDirectory + "/", StringComparison.OrdinalIgnoreCase))
        {
            return (value, null, null);
        }

        return (null, null, $"The picture '{value}' was not found, so the portrait was left as it is.");
    }

    private static (AttributeValue? Value, string? Note) ParseAttribute(string value, SpreadsheetColumn column, GameDefinition game)
    {
        var definition = (game.Attributes ?? new Dictionary<string, AttributeDefinition>())
            .FirstOrDefault(a => string.Equals(a.Key, column.AttributeId, StringComparison.OrdinalIgnoreCase))
            .Value;

        if (definition?.IsNumeric == true)
        {
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                ? (AttributeValue.FromNumber(number), null)
                : (null, $"'{value}' in {column.Header} is not a number, so it was left as it is.");
        }

        var ids = SplitList(value)
            .Select(v => (definition?.Values ?? [])
                .FirstOrDefault(d => string.Equals(d.Id, v, StringComparison.OrdinalIgnoreCase)
                                     || string.Equals(d.DisplayName, v, StringComparison.OrdinalIgnoreCase))
                ?.Id ?? v)
            .ToList();

        return ids.Count switch
        {
            0 => (null, null),
            1 => (AttributeValue.FromString(ids[0]), null),
            _ => (AttributeValue.FromArray(ids), null),
        };
    }

    private static List<string> SplitList(string value) =>
        [.. value.Split([';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    private static bool? ParseYesNo(string value) =>
        value.ToUpperInvariant() switch
        {
            "YES" or "Y" or "TRUE" or "1" or "X" => true,
            "NO" or "N" or "FALSE" or "0" => false,
            _ => null,
        };

    private static List<string> ChangedFields(PackVariant before, PackVariant after)
    {
        var changed = new List<string>();

        void Check(string name, bool same)
        {
            if (!same)
            {
                changed.Add(name);
            }
        }

        Check(OverlayFields.DisplayName, before.DisplayName == after.DisplayName);
        Check(OverlayFields.BaseCharacterId, string.Equals(before.BaseCharacterId, after.BaseCharacterId, StringComparison.OrdinalIgnoreCase));
        Check(OverlayFields.IsDefaultVariant, before.IsDefaultVariant == after.IsDefaultVariant);
        Check(OverlayFields.Aliases, (before.Aliases ?? []).SequenceEqual(after.Aliases ?? []));
        Check(OverlayFields.ModFilesName, before.ModFilesName == after.ModFilesName);
        Check(OverlayFields.ReleaseDate, before.ReleaseDate == after.ReleaseDate);
        Check(OverlayFields.Notes, before.Notes == after.Notes);
        Check(OverlayFields.Hidden, before.Hidden == after.Hidden);
        Check(OverlayFields.Image, before.Image == after.Image);
        Check(OverlayFields.Attributes, SameAttributes(before.Attributes, after.Attributes));

        return changed;
    }

    private static bool SameAttributes(
        IReadOnlyDictionary<string, AttributeValue>? one,
        IReadOnlyDictionary<string, AttributeValue>? two)
    {
        one ??= new Dictionary<string, AttributeValue>();
        two ??= new Dictionary<string, AttributeValue>();

        return one.Count == two.Count
               && one.All(pair => two.TryGetValue(pair.Key, out var other)
                                  && pair.Value.Ids.SequenceEqual(other.Ids, StringComparer.OrdinalIgnoreCase));
    }

    private static SpreadsheetImportRow Invalid(int line, string? id, string reason) => new()
    {
        Line = line,
        InternalName = id,
        Action = SpreadsheetRowAction.Invalid,
        SelectedByDefault = false,
        Notes = [reason],
    };
}
