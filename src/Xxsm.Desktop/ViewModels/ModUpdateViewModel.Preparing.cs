namespace Xxsm.Desktop.ViewModels;

public sealed partial class ModUpdateViewModel
{

    /// <summary>Takes the comparison, and anything said about it, off the screen.</summary>
    private void ClearPlan()
    {
        _plan?.Dispose();
        _plan = null;
        Changes.Clear();
        Problem = null;
        BlockedPageUrl = null;
        FileNote = null;
        FileText = null;
        EditWarning = null;
        UnchangedText = null;
        HasIniChanges = false;
        KeepIniChanges = true;
        IniReplaced.Clear();
        IniMissingText = null;
        OnPropertyChanged(nameof(HasIniReplaced));
    }

    private async Task PrepareAsync(long? fileId)
    {
        if (_modFolder is not { } modFolder)
        {
            return;
        }

        _preparing?.Cancel();
        var preparing = new CancellationTokenSource();
        _preparing = preparing;

        ClearPlan();
        IsChoosingFile = false;
        IsPreparing = true;
        ProgressPercent = null;
        ProgressText = _text[nameof(Strings.ModUpdate_Reading)];
        RaisePlanChanged();

        ModUpdatePlan? plan = null;
        var source = _source;
        var gameId = _gameId;
        var choose = false;

        await _work.RunAsync(
            _text[nameof(Strings.ModUpdate_Heading)],
            async ct =>
            {
                try
                {
                    if (source is null)
                    {
                        source = await _updater.ReadAsync(modFolder, ct).ConfigureAwait(true);

                        // Several files: the user chooses, before one downloads.
                        if (source.Page.HasFileChoice && fileId is null)
                        {
                            choose = true;
                            return;
                        }
                    }

                    plan = await _updater
                        .PlanAsync(source, gameId, fileId, Watch, ct)
                        .ConfigureAwait(true);
                }
                catch (GameBananaDownloadBlockedException ex)
                {
                    Problem = ex.Message;
                    BlockedPageUrl = ex.PageUrl.AbsoluteUri;
                }
                catch (XxsmException ex)
                {
                    Problem = ex.Message;
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Closed, or another file chosen: whoever cancelled has the panel now.
                }
            },
            preparing.Token).ConfigureAwait(true);

        StopWatching();

        if (!ReferenceEquals(_preparing, preparing))
        {
            plan?.Dispose();
            return;
        }

        _preparing = null;
        preparing.Dispose();
        IsPreparing = false;
        ProgressText = null;
        ProgressPercent = null;

        if (source is not null && _source is null)
        {
            ShowSource(source);
        }

        if (choose && source is not null)
        {
            FileChooser.Show(source.Page, source.InstalledFile?.IdRow);
            IsChoosingFile = true;
            RaisePlanChanged();
            return;
        }

        if (plan is null)
        {
            RaisePlanChanged();
            return;
        }

        Show(plan);
        await ReadIniChangesAsync(plan).ConfigureAwait(true);
    }

    /// <summary>Offers to keep the key and default changes when the installed version has any.</summary>
    private async Task ReadIniChangesAsync(ModUpdatePlan plan)
    {
        try
        {
            var changes = await _iniOriginals.ReadAsync(plan.ModFolder, CancellationToken.None).ConfigureAwait(true);

            if (!ReferenceEquals(_plan, plan) || !(changes.HasKeyChanges || changes.HasDefaultChanges))
            {
                return;
            }

            var preview = await _iniOriginals.PreviewCarryAsync(plan.ModFolder, plan.Root.Path, CancellationToken.None).ConfigureAwait(true);

            if (!ReferenceEquals(_plan, plan))
            {
                return;
            }

            HasIniChanges = true;
            EditWarning = null;

            CollectionItems.Append(IniReplaced, preview.Replaced, item => new ModUpdateIniLine(
                    $"{item.File} [{item.Change.Section}] {item.Change.Name}", item.NewAuthorValue ?? string.Empty, item.Change.Current));

            IniMissingText = preview.Missing.Count > 0
                ? _text.Format(nameof(Strings.ModUpdate_Carried_Missing), string.Join(", ", preview.Missing.Select(item => $"[{item.Change.Section}] {item.Change.Name} = {item.Change.Current}")))
                : null;
            OnPropertyChanged(nameof(HasIniReplaced));
        }
        catch (ModOperationException)
        {
            HasIniChanges = false;
        }
    }

    /// <summary>What became of the key and default changes, for the notice; empty when there is nothing to say.</summary>
    private string Carried(IniCarryReport? carried)
    {
        if (carried is null || carried.IsEmpty)
        {
            return string.Empty;
        }

        static string Lines(IEnumerable<IniCarried> items) =>
            string.Join(", ", items.Select(item => $"[{item.Change.Section}] {item.Change.Name} = {item.Change.Current}"));

        var text = " " + _text[nameof(Strings.ModUpdate_Carried)];

        if (carried.Clashed.Count > 0)
        {
            text += " " + _text.Format(nameof(Strings.ModUpdate_Carried_Clashed), Lines(carried.Clashed));
        }

        if (carried.Missing.Count > 0)
        {
            text += " " + _text.Format(nameof(Strings.ModUpdate_Carried_Missing), Lines(carried.Missing));
        }

        if (carried.OtherChangesLeft.Count > 0)
        {
            text += " " + _text.Format(nameof(Strings.ModUpdate_Carried_Other), string.Join(", ", carried.OtherChangesLeft));
        }

        return text;
    }

    private void ShowSource(ModUpdateSource source)
    {
        _source = source;

        VersionText = (source.InstalledVersion, source.Page.Version) switch
        {
            ({ Length: > 0 } from, { Length: > 0 } to) => _text.Format(nameof(Strings.ModUpdate_Versions), from, to),
            (_, { Length: > 0 } to) => to,
            _ => null,
        };

        PageDateText = source.Page.DateModified is { } changed
            ? _text.Format(
                nameof(Strings.ModUpdate_PageChanged),
                Resources.TextDates.Date(changed))
            : null;
    }

    private void Show(ModUpdatePlan plan)
    {
        _plan = plan;
        ModName ??= plan.DisplayName;

        FileText = _source?.Page.HasFileChoice == true
            ? _text.Format(
                nameof(Strings.ModUpdate_FromFile),
                plan.File.Description?.Trim() is { Length: > 0 } description ? description : plan.File.File ?? string.Empty)
            : null;

        FileNote = plan.RootWasChosen
            ? _text.Format(nameof(Strings.ModUpdate_RootChosen), plan.Root.Name)
            : null;

        EditWarning = plan.ReplacesAnEditedIni ? _text[nameof(Strings.ModUpdate_EditedIni)] : null;
        UnchangedText = plan.UnchangedCount > 0
            ? _text.Format(nameof(Strings.ModUpdate_Unchanged), _text.Files(plan.UnchangedCount))
            : null;

        CollectionItems.Append(Changes, plan.Changes, change => new ModUpdateChangeRowViewModel(change, _text[change.Kind switch
        {
            ModUpdateChangeKind.Added => nameof(Strings.ModUpdate_Added),
            ModUpdateChangeKind.Removed => nameof(Strings.ModUpdate_Removed),
            _ => nameof(Strings.ModUpdate_Replaced),
        }]));

        RaisePlanChanged();
    }
}
