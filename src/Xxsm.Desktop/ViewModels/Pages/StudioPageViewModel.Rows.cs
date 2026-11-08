using Xxsm.Core.Diagnostics;

namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    private void Rebuild()
    {
        _rebuilding = true;

        try
        {
            Fill();
        }
        finally
        {
            _rebuilding = false;
        }

        ApplySelection();

        OnPropertiesChanged(
            nameof(DraftTitle), nameof(DraftIcon), nameof(HasUnsavedChanges), nameof(ErrorCount), nameof(WarningCount),
            nameof(CanExport), nameof(CanRunExport), nameof(CanInstallHere), nameof(HasProblems),
            nameof(ProblemsSummary), nameof(ProblemBadgeText), nameof(HasProblemBadge), nameof(IsProblemBadgeError));
        ApplyProblemFilter();
        OnPropertyChanged(nameof(BaseChoices));

        // The chooser drops its choice for a moment when given a new list; that is not the user choosing.
        var chosen = BulkAttribute;
        _isReplacingAttributeChoices = true;

        try
        {
            OnPropertiesChanged(nameof(AttributeChoices), nameof(HasAttributeChoices), nameof(AttributePlaceholder));

            // After the list is announced, on purpose: a chooser drops a selection not yet in its list.
            BulkAttribute =
                AttributeChoices.FirstOrDefault(choice =>
                    string.Equals(choice.Id, chosen?.Id, StringComparison.OrdinalIgnoreCase))
                ?? (AttributeChoices.Count > 0 ? AttributeChoices[0] : null);
        }
        finally
        {
            _isReplacingAttributeChoices = false;
        }

        OnBulkAttributeChosen(chosen, BulkAttribute);
        OnPropertyChanged(nameof(OutfitChoices));
    }

    private void Fill()
    {
        Problems.Clear();

        if (Session is { } session)
        {
            var draft = session.Current;
            var validation = PackValidator.Validate(draft, imageBytes: path => _store.GetImageSize(draft.GameId, path));

            var hashes = (draft.Hashes.Entries ?? [])
                .GroupBy(entry => entry.Variant, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<string>)[.. group.Select(entry => entry.Hash).Distinct(StringComparer.OrdinalIgnoreCase)],
                    StringComparer.OrdinalIgnoreCase);

            OutfitChoices = OutfitChoicesFor(draft);
            // Two ids differing only by capitals are a problem to show, not a reason to fail to open.
            var labels = OutfitChoices
                .GroupBy(c => c.InternalName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().Label, StringComparer.OrdinalIgnoreCase);

            var about = validation.Problems
                .Where(problem => problem.Subject is not null)
                .GroupBy(problem => problem.Subject!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(
                    group => group.Key,
                    group => (Errors: group.Count(p => p.Severity == DiagnosticSeverity.Error),
                              Warnings: group.Count(p => p.Severity != DiagnosticSeverity.Error)),
                    StringComparer.OrdinalIgnoreCase);

            var rows = new List<StudioCharacterRowViewModel>(draft.Variants.Count);
            var pictured = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            var ignored = (draft.Hashes.IgnoredHashes ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var variant in PackDrafts.Ordered(draft.Variants))
            {
                about.TryGetValue(variant.InternalName, out var counts);

                var own = hashes.GetValueOrDefault(variant.InternalName) ?? [];
                var ignoredHere = ignored.Count == 0 ? 0 : own.Count(hash => ignored.Contains(hash));

                rows.Add(new StudioCharacterRowViewModel(
                    variant,
                    own,
                    variant.BaseCharacterId is { } baseId ? labels.GetValueOrDefault(baseId) ?? baseId : string.Empty,
                    counts.Errors,
                    counts.Warnings,
                    PictureFor(draft.GameId, variant, pictured),
                    ignored,
                    ignoredHere == 0
                        ? null
                        : Text.Format(nameof(Strings.Studio_Column_HashesIgnored), own.Count, ignoredHere)));
            }

            SyncRows(rows);
            ReleasePictures(pictured);

            var names = new HashSet<string>(Rows.Select(r => r.InternalName), StringComparer.OrdinalIgnoreCase);

            CollectionItems.Append(Problems, validation.Problems, problem => ToProblem(problem, names));

            FillProblemKinds();

            ErrorCount = validation.ErrorCount;
            WarningCount = validation.WarningCount;

            BaseChoices =
            [
                .. draft.Variants
                    .Where(v => v.BaseCharacterId is null)
                    .Select(v => v.InternalName)
                    .Order(StringComparer.OrdinalIgnoreCase),
            ];

            IReadOnlyList<StudioAttributeColumn> attributes =
            [
                .. (draft.Game.Attributes ?? new Dictionary<string, AttributeDefinition>())
                    .Select(pair => new StudioAttributeColumn(
                        pair.Key,
                        string.IsNullOrWhiteSpace(pair.Value.DisplayName) ? pair.Key : pair.Value.DisplayName,
                        pair.Value.IsNumeric ? [] : [.. (pair.Value.Values ?? []).Select(v => v.Id)])),
            ];

            AttributeChoices = attributes;
            SetAttributeColumns(attributes);
        }
        else
        {
            Rows.Clear();
            ReleasePictures([]);
            ProblemKinds.Clear();
            ErrorCount = 0;
            WarningCount = 0;
            BaseChoices = [];
            AttributeChoices = [];
            OutfitChoices = [];
            SetAttributeColumns([]);
        }
    }

    /// <summary>Brings the table's rows in line with <paramref name="wanted"/>, touching only what differs.</summary>
    /// <remarks>Never emptied and refilled: a sorted, scrolled grid would draw blank space.</remarks>
    private void SyncRows(List<StudioCharacterRowViewModel> wanted)
    {
        var keep = wanted.Select(r => r.InternalName).ToHashSet(StringComparer.OrdinalIgnoreCase);

        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(Rows[i].InternalName))
            {
                Rows.RemoveAt(i);
            }
        }

        for (var i = 0; i < wanted.Count; i++)
        {
            var row = wanted[i];
            var at = -1;

            for (var j = i; j < Rows.Count; j++)
            {
                if (string.Equals(Rows[j].InternalName, row.InternalName, StringComparison.OrdinalIgnoreCase))
                {
                    at = j;
                    break;
                }
            }

            if (at < 0)
            {
                Rows.Insert(i, row);
                continue;
            }

            if (at != i)
            {
                Rows.Move(at, i);
            }

            if (!Rows[i].LooksLike(row))
            {
                Rows[i] = row;
            }
        }
    }

    private static List<StudioOutfitChoice> OutfitChoicesFor(PackDraft draft)
    {
        var shared = draft.Variants
            .GroupBy(v => v.DisplayName.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return
        [
            .. draft.Variants
                .Select(v => new StudioOutfitChoice(
                    v.InternalName,
                    string.IsNullOrWhiteSpace(v.DisplayName)
                        ? v.InternalName
                        : shared.Contains(v.DisplayName.Trim())
                            ? $"{v.DisplayName.Trim()} ({v.InternalName})"
                            : v.DisplayName.Trim()))
                .OrderBy(c => c.Label, StringComparer.OrdinalIgnoreCase),
        ];
    }

    private void SetAttributeColumns(IReadOnlyList<StudioAttributeColumn> columns)
    {
        if (StudioAttributeColumn.SameColumns(AttributeColumns, columns))
        {
            return;
        }

        AttributeColumns = columns;
        OnPropertyChanged(nameof(AttributeColumns));
    }

    private void ApplySelection()
    {
        SelectedRows = [.. Rows.Where(row => _selected.Contains(row.InternalName))];

        foreach (var row in Rows)
        {
            row.IsTicked = _selected.Contains(row.InternalName);
        }

        OnPropertiesChanged(
            nameof(SelectedRows), nameof(HasSelection), nameof(SelectionText), nameof(IsSelectionBarVisible));
    }

    private void NotifyList() => OnPropertiesChanged(nameof(HasDrafts), nameof(HasInstalledPacks), nameof(IsListEmpty));
}
