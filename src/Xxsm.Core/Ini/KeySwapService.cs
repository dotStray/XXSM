namespace Xxsm.Core.Ini;

/// <summary>The default <see cref="IKeySwapService"/>.</summary>
public sealed class KeySwapService(IIniFileService files, ILogger logger) : IKeySwapService
{
    private const string SectionPrefix = "Key";
    private readonly ILogger _logger = logger.ForContext<KeySwapService>();

    /// <inheritdoc />
    public async Task<KeySwapReadResult> ReadAsync(string modFolder, CancellationToken cancellationToken = default)
    {
        var root = ModInis.Root(modFolder);
        var sections = new List<KeySwapSection>();
        var problems = new List<string>();

        foreach (var file in ModInis.Find(root, problems))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var relative = ModInis.Relative(root, file);
            IniDocument document;

            try
            {
                document = await files.ReadAsync(file, ModScanBounds.Default.MaxIniBytes, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ModOperationException ex)
            {
                problems.Add($"{PathDisplay.Show(relative)}: {ex.Message}");
                continue;
            }

            if (document.Truncated)
            {
                problems.Add($"{PathDisplay.Show(relative)} is larger than {ModScanBounds.Default.MaxIniBytes / (1024 * 1024)} MB and was not read for key bindings.");
                continue;
            }

            sections.AddRange(Bindings(document, relative));
        }

        return new KeySwapReadResult(sections, problems);
    }

    /// <inheritdoc />
    public async Task WriteAsync(string modFolder, IReadOnlyList<KeySwapEdit> edits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(edits);

        var root = ModInis.Root(modFolder);
        var planned = new List<(string Path, IniDocument Document, List<IniEdit> Edits)>();

        foreach (var group in edits.GroupBy(edit => edit.File, StringComparer.Ordinal))
        {
            var path = ModInis.Resolve(root, group.Key);
            var document = await files.ReadAsync(path, int.MaxValue, cancellationToken).ConfigureAwait(false);
            var bindings = Bindings(document, group.Key).SelectMany(section => section.Fields).ToList();
            var fileEdits = new List<IniEdit>();
            var seenLines = new HashSet<int>();

            foreach (var edit in group)
            {
                if (!seenLines.Add(edit.Line))
                {
                    throw new ModOperationException(
                        $"Line {edit.Line} of {group.Key} was given more than once, so which value to write is " +
                        "not clear. Give each line one value. Nothing was changed.",
                        path);
                }

                var value = ValidValue(edit, group.Key);
                var field = bindings.FirstOrDefault(candidate => candidate.Line == edit.Line)
                            ?? throw new ModOperationException(
                                $"Line {edit.Line} of {group.Key} is not part of a key binding any more. " +
                                "Nothing was changed; read the bindings again.",
                                path);

                if (!string.Equals(field.Value, edit.ExpectedValue, StringComparison.Ordinal))
                {
                    throw new ModOperationException(
                        $"{field.Name} on line {edit.Line} of {group.Key} is now \"{field.Value}\", not " +
                        $"\"{edit.ExpectedValue}\" — the file has changed since it was read. Nothing was changed.",
                        path);
                }

                if (!string.Equals(field.Value, value, StringComparison.Ordinal))
                {
                    fileEdits.Add(new IniEdit(document.Lines.First(line => line.Number == edit.Line), value));
                }
            }

            if (fileEdits.Count > 0)
            {
                planned.Add((path, document, fileEdits));
            }
        }

        var rewritten = planned.Select(item => (item.Path, item.Edits, Bytes: IniEditor.Apply(item.Document, item.Edits))).ToList();

        foreach (var (path, fileEdits, bytes) in rewritten)
        {
            cancellationToken.ThrowIfCancellationRequested();

            ModInis.KeepOriginal(root, path, _logger);
            await files.WriteAsync(path, bytes, cancellationToken).ConfigureAwait(false);

            foreach (var edit in fileEdits)
            {
                _logger.Information(
                    "Changed {Key} on line {Line} of {Path} from {Before} to {After}",
                    edit.Entry.Key,
                    edit.Entry.Number,
                    path,
                    edit.Entry.Value,
                    edit.Value);
            }
        }
    }

    /// <summary>Every binding in a parsed INI, in file order.</summary>
    internal static IEnumerable<KeySwapSection> Bindings(IniDocument document, string relative)
    {
        foreach (var section in document.Sections)
        {
            if (section.IsPreamble || !section.NameStartsWith(SectionPrefix) || section.Find("key") is null)
            {
                continue;
            }

            var fields = new List<KeySwapField>();

            foreach (var entry in section.Entries)
            {
                var kind = entry.Key switch
                {
                    { } key when key.Equals("key", StringComparison.OrdinalIgnoreCase) => KeySwapFieldKind.Key,
                    { } key when key.Equals("back", StringComparison.OrdinalIgnoreCase) => KeySwapFieldKind.Back,
                    { Length: > 1 } key when key[0] == '$' => KeySwapFieldKind.Variable,
                    _ => (KeySwapFieldKind?)null,
                };

                if (kind is { } found)
                {
                    fields.Add(new KeySwapField(found, entry.Key!, entry.Number, entry.Value ?? string.Empty));
                }
            }

            yield return new KeySwapSection(relative, section.Name, section.GetValue("type"), fields);
        }
    }

    private static string ValidValue(KeySwapEdit edit, string file)
    {
        var value = edit.Value?.Trim() ?? string.Empty;

        if (value.Length == 0)
        {
            throw new ModOperationException(
                $"Line {edit.Line} of {PathDisplay.Show(file)} cannot be left empty: a binding with no key or value does nothing, " +
                "and 3DMigoto may complain. Nothing was changed.");
        }

        if (value.Contains('\n', StringComparison.Ordinal) || value.Contains('\r', StringComparison.Ordinal))
        {
            throw new ModOperationException(
                $"The value for line {edit.Line} of {PathDisplay.Show(file)} has a line break in it, which would split the setting in two. " +
                "Nothing was changed.");
        }

        return value;
    }
}

