namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <summary>The page says how wide it is; where the Problems panel goes follows.</summary>
    public void SetPageWidth(double width) => IsPageNarrow = width < ProblemsBesideWidth;

    /// <summary>Narrowing folds the panel; widening brings back whatever was chosen with the room to have it.</summary>
    partial void OnIsPageNarrowChanged(bool value) => IsProblemsCollapsed = value || _problemsFoldedWhenRoomy;

    /// <summary>Folds the Problems panel away or opens it, remembered only with the room to have it beside.</summary>
    [RelayCommand]
    public void ToggleProblems()
    {
        IsProblemsCollapsed = !IsProblemsCollapsed;

        if (IsPageNarrow)
        {
            return;
        }

        _problemsFoldedWhenRoomy = IsProblemsCollapsed;
        var collapsed = IsProblemsCollapsed;

        // Runs to the end whether or not the page stays on screen: it is one small write.
        Track(_runner.RunAsync(
            Heading,
            ct => _settings.UpdateAsync(settings => settings with { StudioProblemsCollapsed = collapsed }, ct),
            CancellationToken.None));
    }

    /// <summary>Narrows the Problems panel to one character's problems, as the row's cell counts them.</summary>
    /// <param name="row">The row whose cell was pressed.</param>
    [RelayCommand]
    public void ShowProblemsFor(StudioCharacterRowViewModel? row)
    {
        if (row is null || (row.ErrorCount + row.WarningCount) == 0)
        {
            return;
        }

        if (IsProblemsCollapsed)
        {
            ToggleProblems();
        }

        _problemKindFilter.Clear();

        foreach (var kind in ProblemKinds)
        {
            kind.SetSelected(false);
        }

        _problemCharacterFilter = row.InternalName;
        Select(row.InternalName);
        ApplyProblemFilter();
    }

    /// <summary>Shows every problem again, whatever kinds were picked and whatever cell was pressed.</summary>
    [RelayCommand]
    public void ClearProblemFilter()
    {
        _problemCharacterFilter = null;
        _problemKindFilter.Clear();

        foreach (var kind in ProblemKinds)
        {
            kind.SetSelected(false);
        }

        ApplyProblemFilter();
    }

    private void OnProblemKindToggled(StudioProblemKindViewModel kind)
    {
        // A kind and one character are two questions; picking a kind answers the other.
        _problemCharacterFilter = null;

        if (kind.IsSelected)
        {
            _problemKindFilter.Add(kind.Id);
        }
        else
        {
            _problemKindFilter.Remove(kind.Id);
        }

        ApplyProblemFilter();
    }

    /// <summary>Fills <see cref="VisibleProblems"/> from the picked kinds still present, never going empty.</summary>
    private void ApplyProblemFilter()
    {
        var picked = ProblemKinds.Where(k => k.IsSelected).Select(k => k.Id).ToHashSet(StringComparer.Ordinal);

        // The character's last problem may be the one just fixed: back to everything, not nothing.
        if (_problemCharacterFilter is { } only && !Problems.Any(p => IsAbout(p, only)))
        {
            _problemCharacterFilter = null;
        }

        VisibleProblems.Clear();
        foreach (var problem in Problems)
        {
            if ((picked.Count == 0 || picked.Contains(problem.Kind))
                && (_problemCharacterFilter is not { } character || IsAbout(problem, character)))
            {
                VisibleProblems.Add(problem);
            }
        }

        OnPropertiesChanged(nameof(HasProblemKinds), nameof(IsProblemFilterOn), nameof(ProblemFilterText));
    }

    /// <summary>Whether a problem is the character's own, by subject, as the table's cell counts them.</summary>
    private static bool IsAbout(StudioProblemViewModel problem, string internalName) =>
        string.Equals(problem.Subject, internalName, StringComparison.OrdinalIgnoreCase);

    private void FillProblemKinds()
    {
        CollectionItems.Replace(ProblemKinds, () => Problems
                     .GroupBy(p => p.Kind, StringComparer.Ordinal)
                     .OrderBy(g => PackProblemKinds.All.ToList().IndexOf(g.Key)), group => new StudioProblemKindViewModel(
                group.Key,
                ProblemKindLabel(group.Key),
                group.Count(),
                _problemKindFilter.Contains(group.Key),
                OnProblemKindToggled));
    }

    private string ProblemKindLabel(string kind) => kind switch
    {
        PackProblemKinds.NoHashes => Text[nameof(Strings.Studio_ProblemKind_NoHashes)],
        PackProblemKinds.SharedHashes => Text[nameof(Strings.Studio_ProblemKind_SharedHashes)],
        PackProblemKinds.Hashes => Text[nameof(Strings.Studio_ProblemKind_Hashes)],
        PackProblemKinds.Pictures => Text[nameof(Strings.Studio_ProblemKind_Pictures)],
        PackProblemKinds.Names => Text[nameof(Strings.Studio_ProblemKind_Names)],
        PackProblemKinds.Outfits => Text[nameof(Strings.Studio_ProblemKind_Outfits)],
        PackProblemKinds.Attributes => Text[nameof(Strings.Studio_ProblemKind_Attributes)],
        PackProblemKinds.Game => Text[nameof(Strings.Studio_ProblemKind_Game)],
        _ => Text[nameof(Strings.Studio_ProblemKind_Other)],
    };
}
