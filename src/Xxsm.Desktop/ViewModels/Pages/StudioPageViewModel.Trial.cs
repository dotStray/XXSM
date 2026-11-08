namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <summary>Whether a folder has been chosen to try against.</summary>
    public bool HasTryFolder => !string.IsNullOrWhiteSpace(TryModsFolder);

    /// <summary>"26 mods looked at; 3 mods would move. Nothing was moved.", or null before a run.</summary>
    public string? TrySummary { get; private set; }

    /// <summary>Whether Try it has run.</summary>
    public bool HasTryResult => TrySummary is not null;

    /// <summary>Opens the Try it panel, starting at the draft's own Mods folder.</summary>
    [RelayCommand]
    public void OpenTry()
    {
        if (Session is not { } session)
        {
            return;
        }

        if (!HasTryFolder)
        {
            TryModsFolder = session.Current.Info.ModsDirectory;
        }

        IsTryOpen = true;
    }

    /// <summary>Closes the Try it panel.</summary>
    [RelayCommand]
    public void CloseTry() => IsTryOpen = false;

    /// <summary>Chooses the folder to try against.</summary>
    [RelayCommand]
    public Task BrowseTryModsAsync() =>
        PickFolderAsync(Text[nameof(Strings.Studio_Wizard_PickMods)], TryModsFolder, folder => TryModsFolder = folder);

    /// <summary>Plans a sort of the chosen folder with the draft installed. Moves nothing.</summary>
    [RelayCommand]
    public Task RunTryAsync()
    {
        if (Session is not { } session || TryModsFolder is not { Length: > 0 } folder)
        {
            return Task.CompletedTask;
        }

        return RunBusyAsync(
            Text[nameof(Strings.Studio_Try_Running)],
            async ct =>
            {
                var draft = session.Current;

                _tryPlan = await _trial.PlanAsync(draft, folder, cancellationToken: ct).ConfigureAwait(true);

                // Kept with the draft, so the next Try it starts there.
                if (draft.Info.ModsDirectory is not { } remembered || !PathComparer.AreEqual(remembered, folder))
                {
                    session.Apply(session.Current with { Info = session.Current.Info with { ModsDirectory = folder } });
                }

                ShowTryRows();
            });
    }

    partial void OnTryShowEveryModChanged(bool value) => ShowTryRows();

    private void ShowTryRows()
    {
        TryRows.Clear();

        if (_tryPlan is { } plan)
        {
            CollectionItems.Append(
                TryRows,
                TryShowEveryMod ? plan.Rows : plan.Moves,
                row => new StudioTryRowViewModel(row));

            TrySummary = Text.Format(nameof(Strings.Studio_Try_Summary), Text.Mods(plan.Rows.Count), Text.Mods(plan.Moves.Count));
        }
        else
        {
            TrySummary = null;
        }

        OnPropertiesChanged(nameof(TrySummary), nameof(HasTryResult));
    }
}
