namespace Xxsm.Packs.Studio;

/// <summary>The default <see cref="ISpreadsheetImporter"/>. A blank cell leaves a value as it is.</summary>
public sealed partial class SpreadsheetImporter(IStudioDraftStore store, ILogger logger) : ISpreadsheetImporter
{
    /// <summary>The largest file read. A roster of thousands of characters is well under this.</summary>
    public const long MaxFileBytes = 16L * 1024 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly ILogger _logger = logger.ForContext<SpreadsheetImporter>();

    /// <inheritdoc />
    public async Task<SpreadsheetImportPlan> PlanAsync(
        PackDraft draft,
        string file,
        IReadOnlyList<SpreadsheetColumn>? columns = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentException.ThrowIfNullOrWhiteSpace(file);

        var resolved = PathComparer.Resolve(file);

        if (!File.Exists(resolved))
        {
            throw new ModOperationException($"There is no file at '{PathDisplay.Show(resolved)}'.", resolved);
        }

        string text;

        try
        {
            if (new FileInfo(resolved).Length > MaxFileBytes)
            {
                throw new ModOperationException(
                    $"'{PathDisplay.Show(resolved)}' is too large to be a list of characters.", resolved);
            }

            var bytes = await File.ReadAllBytesAsync(resolved, cancellationToken).ConfigureAwait(false);
            text = Decode(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException($"Could not read '{PathDisplay.Show(resolved)}': {ex.Message}", resolved, ex);
        }

        var table = DelimitedText.Parse(text);
        var plan = Build(draft, resolved, table, columns ?? SuggestColumns(table.Header, draft.Game));

        _logger.Information(
            "Planned a spreadsheet import from {Source}: {Rows} rows, {Create} to create, {Update} to update, {Invalid} invalid",
            resolved,
            plan.Rows.Count,
            plan.CreateCount,
            plan.UpdateCount,
            plan.InvalidCount);

        return plan;
    }

    /// <inheritdoc />
    public async Task<StudioImportOutcome> ApplyAsync(
        PackDraft draft,
        SpreadsheetImportPlan plan,
        IReadOnlyList<SpreadsheetImportChoice>? choices,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        ArgumentNullException.ThrowIfNull(plan);

        var decided = (choices ?? []).GroupBy(c => c.Line).ToDictionary(g => g.Key, g => g.Last().Include);
        var variants = draft.Variants.ToList();
        var created = new List<string>();
        var updated = new List<string>();
        var skipped = new List<string>();

        foreach (var row in plan.Rows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!(decided.TryGetValue(row.Line, out var include) ? include : row.SelectedByDefault))
            {
                continue;
            }

            if (row.Variant is null || row.Action is SpreadsheetRowAction.Invalid)
            {
                skipped.Add($"Row {Number(row.Line)}: {string.Join(" ", row.Notes)}");
                continue;
            }

            var variant = row.Variant;

            if (row.ImageFile is not null)
            {
                try
                {
                    var image = await store.StoreImageAsync(draft.GameId, variant.InternalName, row.ImageFile, cancellationToken)
                        .ConfigureAwait(false);
                    variant = variant with { Image = image };
                }
                catch (ModOperationException ex)
                {
                    skipped.Add($"Row {Number(row.Line)}: the portrait was not added. {ex.Message}");
                }
            }

            var index = variants.FindIndex(v => string.Equals(v.InternalName, variant.InternalName, StringComparison.OrdinalIgnoreCase));

            if (index < 0)
            {
                variants.Add(variant);
                created.Add(variant.InternalName);
            }
            else
            {
                variants[index] = variant;
                updated.Add(variant.InternalName);
            }
        }

        _logger.Information(
            "Applied a spreadsheet import from {Source}: created {Created}, updated {Updated}, skipped {Skipped}",
            plan.Source,
            created.Count,
            updated.Count,
            skipped.Count);

        if (created.Count + updated.Count == 0)
        {
            return new StudioImportOutcome(draft, [], [], skipped);
        }

        var record = new StudioImportRecord
        {
            Kind = StudioImportKinds.Spreadsheet,
            Source = plan.Source,
            ImportedAt = now,
            Variants = [.. created, .. updated],
        };

        return new StudioImportOutcome(
            draft with { Variants = variants, Info = draft.Info with { Imports = [.. draft.Info.Imports ?? [], record] } },
            created,
            updated,
            skipped);
    }

    /// <summary>Suggests each column's use from its header, compared as names are, and the game's attributes.</summary>
    /// <param name="header">The header row.</param>
    /// <param name="game">The game, whose attributes a column may be named after.</param>
    /// <returns>One mapping per column; anything not recognised is <see cref="SpreadsheetField.Ignore"/>.</returns>
    public static IReadOnlyList<SpreadsheetColumn> SuggestColumns(IReadOnlyList<string> header, GameDefinition game)
    {
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(game);

        var attributes = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (id, definition) in game.Attributes ?? new Dictionary<string, AttributeDefinition>())
        {
            attributes.TryAdd(SortName.Normalize(id), id);

            if (!string.IsNullOrWhiteSpace(definition.DisplayName))
            {
                attributes.TryAdd(SortName.Normalize(definition.DisplayName), id);
            }
        }

        var taken = new HashSet<SpreadsheetField>();
        var takenAttributes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var columns = new List<SpreadsheetColumn>(header.Count);

        for (var index = 0; index < header.Count; index++)
        {
            var key = SortName.Normalize(header[index]);

            if (attributes.TryGetValue(key, out var attributeId) && takenAttributes.Add(attributeId))
            {
                columns.Add(new SpreadsheetColumn(index, header[index], SpreadsheetField.Attribute, attributeId));
                continue;
            }

            var field = HeaderWords.GetValueOrDefault(key);

            columns.Add(field != SpreadsheetField.Ignore && taken.Add(field)
                ? new SpreadsheetColumn(index, header[index], field)
                : new SpreadsheetColumn(index, header[index], SpreadsheetField.Ignore));
        }

        return columns;
    }

    /// <summary>Reads the file as UTF-8, or as Latin-1 when it is not, as older spreadsheet programs save.</summary>
    private static string Decode(byte[] bytes)
    {
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static string Number(int line) => line.ToString(CultureInfo.InvariantCulture);

    /// <summary>Header words each built-in field answers to, in normalised form.</summary>
    private static readonly Dictionary<string, SpreadsheetField> HeaderWords = BuildHeaderWords();

    private static Dictionary<string, SpreadsheetField> BuildHeaderWords()
    {
        var words = new (SpreadsheetField Field, string[] Headers)[]
        {
            (SpreadsheetField.InternalName, ["internal name", "internalName", "id", "key"]),
            (SpreadsheetField.DisplayName, ["name", "display name", "displayName", "character"]),
            (SpreadsheetField.BaseCharacter, ["base", "base character", "baseCharacterId", "outfit of", "skin of"]),
            (SpreadsheetField.IsDefault, ["default", "is default", "isDefaultVariant"]),
            (SpreadsheetField.Aliases, ["aliases", "alias", "other names"]),
            (SpreadsheetField.ModFilesName, ["mod files name", "modFilesName", "folder", "mod folder"]),
            (SpreadsheetField.ReleaseDate, ["release date", "releaseDate", "release", "released"]),
            (SpreadsheetField.Notes, ["notes", "note"]),
            (SpreadsheetField.Hidden, ["hidden", "hide"]),
            (SpreadsheetField.Image, ["image", "portrait", "picture", "icon"]),
        };

        var map = new Dictionary<string, SpreadsheetField>(StringComparer.Ordinal);

        foreach (var (field, headers) in words)
        {
            foreach (var header in headers)
            {
                map.TryAdd(SortName.Normalize(header), field);
            }
        }

        return map;
    }
}
