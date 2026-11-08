namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    /// <summary>Opens the panel on the hashes some families share.</summary>
    /// <param name="families">The families, by their heads' internal names.</param>
    public void OpenSharing(IReadOnlyList<string> families)
    {
        ArgumentNullException.ThrowIfNull(families);

        if (Session is not { } session)
        {
            return;
        }

        var shared = HashSharing.Between(session.Current, families);

        SharingTitle = Text.Format(nameof(Strings.Studio_Sharing_TitleFamilies), NamesOf(families));
        SharingIntro = Text[nameof(Strings.Studio_Sharing_IntroFamilies)];
        FillSharing(shared);
    }

    /// <summary>Opens the panel on every character that carries one hash.</summary>
    public void OpenCarriers(string hash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hash);

        if (Session is not { } session)
        {
            return;
        }

        var carriers = HashSharing.Carriers(session.Current, hash);

        SharingTitle = Text.Format(nameof(Strings.Studio_Sharing_TitleHash), hash);
        SharingIntro = Text.Format(nameof(Strings.Studio_Sharing_IntroHash), hash, Text.Characters(carriers.Count));
        FillSharing(carriers.Count == 0 ? [] : [new SharedHash(hash, carriers)]);
    }

    private void FillSharing(IReadOnlyList<SharedHash> shared)
    {
        _shared = shared;
        _sharingHashes = [.. shared.Select(s => s.Hash)];

        CollectionItems.Replace(
            SharingHashes,
            () => shared,
            hash => new StudioSharedHashRowViewModel(hash.Hash, NamesOf(hash.Characters)));

        CollectionItems.Replace(SharingCharacters, () => shared
                     .SelectMany(s => s.Characters)
                     .GroupBy(c => c, StringComparer.OrdinalIgnoreCase)
                     .OrderByDescending(g => g.Count())
                     .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase), carrier => new StudioSharingCharacterViewModel(
                carrier.Key,
                NameOf(carrier.Key),
                shared.Count == 1
                    ? string.Empty
                    : Text.Format(nameof(Strings.Studio_Sharing_Carries), carrier.Count(), shared.Count)));

        SharingIgnoreText = shared.Count == 1
            ? Text[nameof(Strings.Studio_Sharing_IgnoreOne)]
            : Text.Format(nameof(Strings.Studio_Sharing_IgnoreMany), shared.Count);

        IsSharingOpen = true;
    }

    /// <summary>Keeps the hashes on one character's family only; every other character loses them.</summary>
    /// <param name="character">The character to keep them on.</param>
    [RelayCommand]
    public void KeepSharedOn(StudioSharingCharacterViewModel? character)
    {
        if (character is null || _sharingHashes.Count == 0)
        {
            return;
        }

        var hashes = _sharingHashes;

        if (Edit(draft => DraftEdits.KeepHashesOn(draft, character.InternalName, hashes).Draft))
        {
            IsSharingOpen = false;
            _notifications.Add(
                NotificationSeverity.Information,
                DraftTitle,
                Text.ForCount(hashes.Count, nameof(Strings.Studio_Sharing_Kept_One), nameof(Strings.Studio_Sharing_Kept), Text.Hashes(hashes.Count), character.DisplayName));
        }
    }

    /// <summary>Offers to ignore the shared hashes, measured first: that can lose a character its mods.</summary>
    [RelayCommand]
    public void IgnoreShared()
    {
        if (Session is not { } session || _sharingHashes.Count == 0)
        {
            return;
        }

        var cost = _ignoreCosts.Measure(session.Current, _sharingHashes);

        if (cost.IsFree)
        {
            ApplyIgnore();
            return;
        }

        CollectionItems.Replace(IgnoreCostLosses, () => cost.Losses, loss => Text.Format(
                nameof(Strings.Studio_IgnoreCost_Loss),
                NameOf(loss.InternalName),
                loss.GoesToInstead is { } other && !loss.IsAmbiguous
                    ? NameOf(other)
                    : Text[nameof(Strings.Studio_IgnoreCost_Others)]));

        IgnoreCost = cost;
        OnPropertyChanged(nameof(IgnoreCostTitle));
    }

    /// <summary>Ignores them anyway, having been told what it costs.</summary>
    [RelayCommand]
    public void IgnoreAnyway()
    {
        IgnoreCost = null;
        ApplyIgnore();
    }

    /// <summary>Closes the question and leaves the hashes alone.</summary>
    [RelayCommand]
    public void CancelIgnore() => IgnoreCost = null;

    private void ApplyIgnore()
    {
        var hashes = _sharingHashes;

        if (hashes.Count > 0 && Edit(draft => DraftEdits.IgnoreHashes(draft, hashes).Draft))
        {
            IsSharingOpen = false;
            _notifications.Add(
                NotificationSeverity.Information,
                DraftTitle,
                Text.Format(nameof(Strings.Studio_Sharing_Ignored), Text.Hashes(hashes.Count)));
        }
    }

    /// <summary>Opens one character's hashes, with the shared ones marked.</summary>
    [RelayCommand]
    public void OpenSharedHashesOf(StudioSharingCharacterViewModel? character)
    {
        if (character is null || RowFor(character.InternalName) is not { } row)
        {
            return;
        }

        var reasons = _shared.ToDictionary(
            h => h.Hash,
            h => NamesOf([.. h.Characters.Where(c => !string.Equals(c, character.InternalName, StringComparison.OrdinalIgnoreCase))]),
            StringComparer.OrdinalIgnoreCase);

        IsSharingOpen = false;
        SelectAll([row.InternalName]);
        OpenHashes(
            row,
            [
                .. row.Hashes
                    .Where(reasons.ContainsKey)
                    .Select(h => new StudioMarkedHashViewModel(h, Text.Format(nameof(Strings.Studio_Hashes_Mark_Shared), reasons[h]))),
            ]);
    }

    /// <summary>Closes the shared-hashes panel.</summary>
    [RelayCommand]
    public void CloseSharing() => IsSharingOpen = false;
}
