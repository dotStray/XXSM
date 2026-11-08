namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class SettingsPageViewModel
{

    /// <summary>Adds what is in the box, or opens the folder picker when the box is empty.</summary>
    /// <returns>A task that completes when a source has been added, or the user cancelled.</returns>
    [RelayCommand]
    public async Task AddOrBrowseRegistryAsync()
    {
        var typed = NewRegistry.Trim();

        if (typed.Length > 0)
        {
            await AddRegistryAsync(typed).ConfigureAwait(true);
            return;
        }

        var chosen = await _folders
            .PickFolderAsync(Text[nameof(Strings.Settings_Registries_Heading)], null, ActivationToken)
            .ConfigureAwait(true);

        if (chosen is { Length: > 0 })
        {
            await AddRegistryAsync(chosen).ConfigureAwait(true);
        }
    }

    /// <summary>Asks whether to remove a source, rather than removing it.</summary>
    /// <param name="registry">The row to ask about.</param>
    [RelayCommand]
    public void AskRemoveRegistry(RegistrySourceViewModel? registry)
    {
        if (registry is null)
        {
            return;
        }

        // Only one row asks at a time.
        foreach (var other in Registries)
        {
            other.IsConfirmingRemoval = ReferenceEquals(other, registry);
        }
    }

    /// <summary>Puts a row back after the user declined to remove it.</summary>
    [RelayCommand]
    public void CancelRemoveRegistry(RegistrySourceViewModel? registry)
    {
        foreach (var row in Registries)
        {
            if (registry is null || ReferenceEquals(row, registry))
            {
                row.IsConfirmingRemoval = false;
            }
        }
    }

    /// <summary>Removes one registry, once it has been confirmed.</summary>
    [RelayCommand]
    public Task RemoveRegistryAsync(RegistrySourceViewModel? registry)
    {
        if (registry is null || !Registries.Remove(registry))
        {
            return Task.CompletedTask;
        }

        return SaveRegistriesAsync();
    }

    /// <summary>Adds a source whether or not it answers, saves it, and says which it was.</summary>
    private async Task AddRegistryAsync(string location)
    {
        var registry = location.Trim();

        if (registry.Length == 0
            || Registries.Any(existing =>
                string.Equals(existing.Location, registry, StringComparison.OrdinalIgnoreCase)))
        {
            NewRegistry = string.Empty;
            return;
        }

        Registries.Add(new RegistrySourceViewModel(registry));
        NewRegistry = string.Empty;

        await SaveRegistriesAsync().ConfigureAwait(true);

        await _runner.RunAsync(
            Text[nameof(Strings.Settings_Registries_Heading)],
            async ct =>
            {
                var catalog = await _packs.GetCatalogAsync([registry], ct).ConfigureAwait(true);

                var failure = catalog.Failures.Count > 0 ? catalog.Failures[0] : null;

                _notifications.Add(
                    failure is null ? NotificationSeverity.Information : NotificationSeverity.Warning,
                    registry,
                    failure is null
                        ? Text.Format(
                            nameof(Strings.Settings_Registries_Added),
                            registry,
                            catalog.Entries.Count)
                        : Text.Format(
                            nameof(Strings.Settings_Registries_Unreachable), failure.Message));
            },
            ActivationToken).ConfigureAwait(true);
    }

    private async Task SaveRegistriesAsync()
    {
        var registries = Registries.Select(entry => entry.Location).ToList();

        await SaveSerializedAsync(
            Text[nameof(Strings.Settings_Registries_Heading)],
            async ct =>
            {
                var current = await _packPreferences.ReadAsync(ct).ConfigureAwait(true);

                await _packPreferences
                    .WriteAsync(current with { Registries = registries }, ct)
                    .ConfigureAwait(true);

                OnPropertiesChanged(nameof(UsesDefaultRegistry), nameof(GameBananaCanCheckNow));
                Saved();
            }).ConfigureAwait(true);
    }
}
