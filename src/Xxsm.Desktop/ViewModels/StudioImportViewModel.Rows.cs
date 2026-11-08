namespace Xxsm.Desktop.ViewModels;

public sealed partial class StudioImportViewModel
{

    private static string? JoinNotes(IEnumerable<string?> notes)
    {
        var text = string.Join(" ", notes.Where(n => !string.IsNullOrWhiteSpace(n)));
        return text.Length == 0 ? null : text;
    }

    private void ShowRows(PackDraft draft)
    {
        ClearRows();
        Messages.Clear();

        if (_characterPlan is { } characters)
        {
            foreach (var row in characters.Rows)
            {
                AddRow(new StudioImportRowViewModel(
                    row.InternalName,
                    CharacterDetail(row),
                    row.SelectedByDefault,
                    link: row.Link.IsSkin ? LinkText(row.Link) : null,
                    notes: JoinNotes([row.Note, .. row.Diagnostics.Select(d => d.Message)])));
            }

            AddMessages(characters.Diagnostics.Select(d => d.Message));
        }
        else if (_portraitPlan is { } pictures)
        {
            IReadOnlyList<string> names = [.. draft.Variants.Select(v => v.InternalName).Order(StringComparer.OrdinalIgnoreCase)];

            foreach (var row in pictures.Rows)
            {
                var matched = row.Match != PortraitMatch.None && row.InternalName is not null;

                AddRow(new StudioImportRowViewModel(
                    row.FileName,
                    matched
                        ? _text.Format(nameof(Strings.Studio_Import_Picture_For), row.InternalName)
                        : _text[nameof(Strings.Studio_Import_Picture_Nobody)],
                    row.SelectedByDefault,
                    notes: row.Note,
                    assignTo: matched ? row.InternalName : null,
                    characters: names));
            }

            AddMessages(pictures.Diagnostics.Select(d => d.Message));
        }
        else if (_sheetPlan is { } sheet)
        {
            foreach (var row in sheet.Rows)
            {
                AddRow(new StudioImportRowViewModel(
                    row.InternalName ?? _text.Format(nameof(Strings.Studio_Import_Sheet_Row), row.Line),
                    row.Action switch
                    {
                        SpreadsheetRowAction.Create => _text[nameof(Strings.Studio_Import_NewCharacter)],
                        SpreadsheetRowAction.Update => _text.Format(nameof(Strings.Studio_Import_Changes), string.Join(", ", row.ChangedFields)),
                        SpreadsheetRowAction.Unchanged => _text[nameof(Strings.Studio_Import_Unchanged)],
                        _ => _text[nameof(Strings.Studio_Import_Invalid)],
                    },
                    row.SelectedByDefault,
                    notes: JoinNotes(row.Notes)));
            }

            AddMessages(sheet.Diagnostics.Select(d => d.Message));
        }
        else if (_promotionPlan is { } promotion)
        {
            foreach (var row in promotion.Rows)
            {
                AddRow(new StudioImportRowViewModel(
                    string.Equals(row.DisplayName, row.InternalName, StringComparison.Ordinal)
                        ? row.InternalName
                        : _text.Format(nameof(Strings.Studio_Import_NameWithId), row.DisplayName, row.InternalName),
                    row.Action == PromotionAction.Add
                        ? _text[nameof(Strings.Studio_Import_NewCharacter)]
                        : _text.Format(nameof(Strings.Studio_Import_Changes), string.Join(", ", row.Fields)),
                    row.SelectedByDefault,
                    notes: JoinNotes(row.Notes)));
            }

            if (promotion.Rows.Count == 0)
            {
                Messages.Add(_text[nameof(Strings.Studio_Import_NothingToBring)]);
            }

            AddMessages(promotion.Diagnostics.Select(d => d.Message));
        }

        NotifyAll();
    }

    private string CharacterDetail(CharacterImportRow row) => row.Action switch
    {
        // Distinct hashes, as the table counts them.
        HashImportAction.Create => _text.Format(
            nameof(Strings.Studio_Import_New),
            _text.Hashes(row.Hashes.Select(h => h.Hash).Distinct(StringComparer.OrdinalIgnoreCase).Count())),
        HashImportAction.AddHashes => _text.Format(nameof(Strings.Studio_Import_AddsHashes), _text.Hashes(row.NewHashCount)),
        HashImportAction.Unchanged => _text[nameof(Strings.Studio_Import_Unchanged)],
        _ => _text[nameof(Strings.Studio_Import_Conflict)],
    };

    private string LinkText(SkinLinkProposal link) => _text.Format(
        nameof(Strings.Studio_Import_Link),
        link.BaseCharacterId,
        _text[link.Confidence switch
        {
            LinkConfidence.High => nameof(Strings.Studio_Import_Confidence_High),
            LinkConfidence.Medium => nameof(Strings.Studio_Import_Confidence_Medium),
            _ => nameof(Strings.Studio_Import_Confidence_Low),
        }]);

    private void BuildColumns(PackDraft draft)
    {
        ClearColumns();

        if (_sheetPlan is not { } sheet)
        {
            return;
        }

        _buildingColumns = true;

        try
        {
            var options = FieldOptions(draft);

            foreach (var column in sheet.Columns)
            {
                var selected = options.Find(o =>
                                   o.Field == column.Field
                                   && string.Equals(o.AttributeId, column.AttributeId, StringComparison.OrdinalIgnoreCase))
                               ?? options[0];

                var mapped = new StudioSheetColumnViewModel(column.Index, column.Header, options, selected);
                mapped.PropertyChanged += OnColumnChanged;
                SheetColumns.Add(mapped);
            }
        }
        finally
        {
            _buildingColumns = false;
        }
    }

    private List<StudioSheetFieldOption> FieldOptions(PackDraft draft)
    {
        List<StudioSheetFieldOption> options =
        [
            new(_text[nameof(Strings.Studio_Sheet_Ignore)], SpreadsheetField.Ignore, null),
            new(_text[nameof(Strings.Studio_Sheet_DisplayName)], SpreadsheetField.DisplayName, null),
            new(_text[nameof(Strings.Studio_Sheet_InternalName)], SpreadsheetField.InternalName, null),
            new(_text[nameof(Strings.Studio_Sheet_Base)], SpreadsheetField.BaseCharacter, null),
            new(_text[nameof(Strings.Studio_Sheet_Default)], SpreadsheetField.IsDefault, null),
            new(_text[nameof(Strings.Studio_Sheet_Aliases)], SpreadsheetField.Aliases, null),
            new(_text[nameof(Strings.Studio_Sheet_ModFilesName)], SpreadsheetField.ModFilesName, null),
            new(_text[nameof(Strings.Studio_Sheet_ReleaseDate)], SpreadsheetField.ReleaseDate, null),
            new(_text[nameof(Strings.Studio_Sheet_Notes)], SpreadsheetField.Notes, null),
            new(_text[nameof(Strings.Studio_Sheet_Hidden)], SpreadsheetField.Hidden, null),
            new(_text[nameof(Strings.Studio_Sheet_Image)], SpreadsheetField.Image, null),
        ];

        CollectionItems.Append(
            options,
            (draft.Game.Attributes?.Keys ?? []).Order(StringComparer.OrdinalIgnoreCase),
            id => new StudioSheetFieldOption(_text.Format(nameof(Strings.Studio_Sheet_Attribute), id), SpreadsheetField.Attribute, id));

        return options;
    }

    private void OnColumnChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_buildingColumns
            || e.PropertyName != nameof(StudioSheetColumnViewModel.Selected)
            || _sheetPlan is not { } sheet
            || _session() is not { } session
            || SheetColumns.Any(c => c.Selected is null))
        {
            return;
        }

        List<SpreadsheetColumn> mapping =
            [.. SheetColumns.Select(c => new SpreadsheetColumn(c.Index, c.Header, c.Selected!.Field, c.Selected.AttributeId))];

        _sheetPlan = SpreadsheetImporter.Build(session.Current, sheet.Source, sheet.Table, mapping);
        ShowRows(session.Current);
    }

    private void AddRow(StudioImportRowViewModel row)
    {
        row.PropertyChanged += OnRowChanged;
        Rows.Add(row);
    }

    private void AddMessages(IEnumerable<string> messages)
    => CollectionItems.Append(Messages, messages);

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(StudioImportRowViewModel.Include))
        {
            OnPropertiesChanged(nameof(CanApply), nameof(Summary));
        }
    }

    private void ClearRows()
    {
        foreach (var row in Rows)
        {
            row.PropertyChanged -= OnRowChanged;
        }

        Rows.Clear();
    }

    private void ClearColumns()
    {
        foreach (var column in SheetColumns)
        {
            column.PropertyChanged -= OnColumnChanged;
        }

        SheetColumns.Clear();
    }
}
