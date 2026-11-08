namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Opens a mod's own folder in the file manager.</summary>
    /// <param name="row">The row to open, or null for the selection.</param>
    [RelayCommand]
    private Task OpenModFolderAsync(ModRowViewModel? row)
    {
        if ((row ?? SelectedRow) is not { } target)
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            target.DisplayName,
            ct => _folderLauncher.OpenAsync(target.Path, ct),
            ActivationToken);
    }

    /// <summary>Opens the selected mod's own page in the browser.</summary>
    [RelayCommand(CanExecute = nameof(CanOpenModUrl))]
    private async Task OpenModUrlAsync() =>
        await _runner.RunAsync(
            Heading,
            ct => _urlLauncher.OpenAsync(EditModUrl.Trim(), ct),
            ActivationToken).ConfigureAwait(true);

    private bool CanOpenModUrl() => EditModUrl.Trim().Length > 0;

    /// <summary>Puts the edit boxes back to what is on disk.</summary>
    [RelayCommand]
    private void RevertEdits() => ResetEdits();

    /// <summary>Applies the pane's edits: the keys and defaults, the folder rename, then the label, address and details.</summary>
    /// <remarks>Both names are checked for a clash before either is applied, so a save never half-happens.</remarks>
    [RelayCommand(CanExecute = nameof(CanSaveEdits))]
    private Task SaveEditsAsync()
    {
        if (SelectedRow is not { } row)
        {
            return Task.CompletedTask;
        }

        var wantedName = EditName.Trim();
        var wantedFolder = EditFolderName.Trim();
        var wantedUrl = EditModUrl.Trim();
        var wantedDetails = new ModDetails(
            Detail(EditAuthor), Detail(EditVersion), Detail(EditDescription), Detail(EditNotes));

        EditNotice = null;

        if (wantedName.Length == 0 || wantedFolder.Length == 0)
        {
            EditNotice = Text[nameof(Strings.CharacterDetail_Edit_NameRequired)];
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            Heading,
            ct => SaveEditsAsync(row, wantedName, wantedFolder, wantedUrl, wantedDetails, ct),
            ActivationToken);
    }

    private bool CanSaveEdits() => HasSelectedRow && IsEditDirty;

    private async Task SaveEditsAsync(
        ModRowViewModel row,
        string wantedName,
        string wantedFolder,
        string wantedUrl,
        ModDetails wantedDetails,
        CancellationToken cancellationToken)
    {
        var renaming = !string.Equals(wantedFolder, row.BareFolderName, StringComparison.Ordinal);
        var relabelling = !string.Equals(wantedName, row.DisplayName, StringComparison.Ordinal);

        if (renaming)
        {
            var proposal = await _modFiles
                .ProposeFolderNameAsync(row.Path, wantedFolder, cancellationToken)
                .ConfigureAwait(true);

            if (!proposal.IsFree)
            {
                Offer(
                    nameof(Strings.CharacterDetail_Edit_FolderTaken),
                    proposal,
                    name => EditFolderName = name);

                return;
            }
        }

        if (relabelling)
        {
            var proposal = ModNames.ProposeAmong(
                wantedName,
                Rows.Where(other => !PathComparer.AreEqual(other.Path, row.Path))
                    .Select(other => other.DisplayName));

            if (!proposal.IsFree)
            {
                Offer(
                    nameof(Strings.CharacterDetail_Edit_NameTaken),
                    proposal,
                    name => EditName = name);

                return;
            }
        }

        // The keys and a menu's change first, while the folder is where they were read from.
        await KeySwaps.SaveAsync(cancellationToken).ConfigureAwait(true);

        if (!await SavePendingIniAsync(row.Path, wantedName, cancellationToken).ConfigureAwait(true))
        {
            return;
        }

        var path = row.Path;

        if (renaming)
        {
            var renamed = await _modFiles
                .RenameAsync(path, wantedFolder, cancellationToken).ConfigureAwait(true);

            path = renamed.ToPath;
        }

        // A label equal to the folder is dropped: that is what no custom name looks like.
        var label = string.Equals(wantedName, wantedFolder, StringComparison.Ordinal)
            ? null
            : wantedName;

        var url = wantedUrl.Length == 0 ? null : wantedUrl;

        var redescribing = wantedDetails != new ModDetails(row.Author, row.Version, row.Description, row.Notes);

        if (relabelling ||
            redescribing ||
            !string.Equals(url, row.ModUrl, StringComparison.Ordinal))
        {
            await _modConfigs
                .UpdateAsync(
                    path,
                    config => config.WithModUrl(url) with
                    {
                        CustomName = label,
                        Author = wantedDetails.Author,
                        Version = wantedDetails.Version,
                        Description = wantedDetails.Description,
                        Notes = wantedDetails.Notes,
                    },
                    cancellationToken)
                .ConfigureAwait(true);
        }

        _reselectPath = path;

        await _rescan(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Shows the clash, writes the free name into the box being typed in, and renames nothing.</summary>
    private void Offer(string noticeKey, ModNameProposal proposal, Action<string> prefill)
    {
        EditNotice = Text.Format(noticeKey, proposal.CollidesWith ?? proposal.Wanted, proposal.Name);
        prefill(proposal.Name);
    }

    /// <summary>Brings the edit boxes back into line with the selected mod.</summary>
    private void ResetEdits()
    {
        EditNotice = null;
        EditName = SelectedRow?.DisplayName ?? string.Empty;
        EditFolderName = SelectedRow?.BareFolderName ?? string.Empty;
        EditModUrl = SelectedRow?.ModUrl ?? string.Empty;
        EditAuthor = SelectedRow?.Author ?? string.Empty;
        EditVersion = SelectedRow?.Version ?? string.Empty;
        EditDescription = SelectedRow?.Description ?? string.Empty;
        EditNotes = SelectedRow?.Notes ?? string.Empty;
        KeySwaps.Revert();
        DropPendingIni();
    }

    /// <summary>The four details the pane edits beside the name and address, as stored.</summary>
    private sealed record ModDetails(string? Author, string? Version, string? Description, string? Notes);
}
