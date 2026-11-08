namespace Xxsm.Packs.Registry;

public sealed partial class PackService
{

    private async Task<PackOperationResult> DownloadAndInstallAsync(
        PackCatalogEntry entry,
        PackCatalogVersion target,
        bool overwrite,
        IProgress<PackInstallProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!GamePackLoader.IsValidId(entry.GameId) || !GamePackLoader.IsValidVersion(target.PackVersion))
        {
            throw new PackRegistryException(
                $"The registry lists '{entry.GameId}' version '{target.PackVersion}', which cannot safely " +
                "name a file: a game id may hold only letters, digits, underscores and hyphens, and a " +
                "version only those and dots. Nothing was downloaded.");
        }

        var archive = Path.Combine(
            paths.DownloadsDirectory,
            $"{entry.GameId}-{target.PackVersion}.zip");

        var uri = ResolveDownloadUri(entry, target);

        long? published = target.Version.SizeBytes > 0 ? target.Version.SizeBytes : null;
        progress?.Report(new PackInstallProgress(PackInstallStage.Downloading, 0, published));

        var downloaded = progress is null
            ? null
            : new Relay<(long Done, long? Total)>(step =>
                progress.Report(new PackInstallProgress(PackInstallStage.Downloading, step.Done, step.Total ?? published)));

        try
        {
            var bytes = await fetcher
                .DownloadAsync(uri, archive, downloaded, published, cancellationToken)
                .ConfigureAwait(false);

            progress?.Report(new PackInstallProgress(PackInstallStage.Checking, bytes, bytes));

            // Verified before install, never after.
            await VerifyChecksumAsync(archive, target, uri, cancellationToken).ConfigureAwait(false);

            var previous = entry.ActiveVersion is { Length: > 0 }
                ? await installer.FindActivePackDirectoryAsync(entry.GameId, cancellationToken)
                    .ConfigureAwait(false)
                : null;

            var currentPack = previous is { Length: > 0 }
                ? await loader.LoadAsync(previous, cancellationToken).ConfigureAwait(false)
                : null;

            progress?.Report(new PackInstallProgress(PackInstallStage.Installing, bytes, bytes));

            // The archive must be the pack the registry said it was.
            var installed = await installer
                .InstallAsync(archive, overwrite, new ExpectedPack(entry.GameId, target.PackVersion), cancellationToken)
                .ConfigureAwait(false);

            var (plan, changes) = await ApplyOverlayAsync(entry.GameId, currentPack, installed, cancellationToken)
                .ConfigureAwait(false);

            _logger.Information(
                "Installed {GameId} {Version} from {Uri} ({Bytes} bytes)",
                installed.GameId,
                installed.PackVersion,
                uri,
                bytes);

            return new PackOperationResult
            {
                GameId = installed.GameId,
                Outcome = PackOperationOutcome.Installed,
                PackVersion = installed.PackVersion,
                PreviousVersion = entry.ActiveVersion,
                Directory = installed.Directory,
                Message = entry.ActiveVersion is { Length: > 0 } from
                    ? $"{installed.GameId} updated from {from} to {installed.PackVersion}."
                    : $"{installed.GameId} {installed.PackVersion} installed.",
                Changes = changes,
                SkippedUpdates = plan?.SkippedUpdates ?? [],
                AdoptionCandidates = plan?.AdoptionCandidates ?? [],
            };
        }
        finally
        {
            OwnScratch.TryDeleteFile(archive, _logger);
        }
    }

    /// <summary>Runs the update planner and saves the result, so an update never changes an edited variant.</summary>
    private async Task<(PackUpdatePlan? Plan, PackChanges? Changes)> ApplyOverlayAsync(
        string gameId,
        GamePack? currentPack,
        PackInstallResult installed,
        CancellationToken cancellationToken)
    {
        var newPack = await loader.LoadAsync(installed.Directory, cancellationToken).ConfigureAwait(false);

        // One turn with every other change to this overlay: a character edit saved meanwhile must survive.
        var plan = await overlays.UpdateAsync(
            gameId,
            overlay =>
            {
                var planned = planner.Plan(currentPack, newPack, overlay);
                var hasSomethingToSay = planned.SkippedUpdates.Count > 0 || planned.AdoptionCandidates.Count > 0;

                return hasSomethingToSay || File.Exists(overlays.GetOverlayPath(gameId))
                    ? OverlayUpdate.Write(planned.Overlay, planned)
                    : OverlayUpdate.Keep(planned);
            },
            cancellationToken).ConfigureAwait(false);

        // Recorded for the review; an update that withholds nothing clears the old record.
        await skipped
            .SaveAsync(
                new SkippedUpdateRecord
                {
                    GameId = gameId,
                    PackVersion = installed.PackVersion,
                    RecordedAt = DateTimeOffset.UtcNow,
                    Updates = plan.SkippedUpdates,
                },
                cancellationToken)
            .ConfigureAwait(false);

        return (plan, await RecordChangesAsync(gameId, currentPack, newPack, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Works out and keeps what an update changed; a first install clears the list.</summary>
    private async Task<PackChanges?> RecordChangesAsync(
        string gameId, GamePack? currentPack, GamePack newPack, CancellationToken cancellationToken)
    {
        if (currentPack is null)
        {
            await _changes.ClearAsync(gameId, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(currentPack.PackVersion, newPack.PackVersion, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var changes = await changesComparer.CompareAsync(currentPack, newPack, cancellationToken).ConfigureAwait(false);
        await _changes.SaveAsync(changes, cancellationToken).ConfigureAwait(false);
        return changes;
    }

    private static async Task VerifyChecksumAsync(
        string archive, PackCatalogVersion target, Uri uri, CancellationToken cancellationToken)
    {
        // Mandatory: a pack source that leaves the checksum out cannot switch the check off.
        if (target.Version.Sha256 is not { Length: > 0 } expected)
        {
            throw new PackRegistryException(
                $"The pack source published no checksum for {target.PackVersion}, so the download cannot be " +
                "checked. Nothing has been installed.");
        }

        await using var stream = File.OpenRead(archive);

        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        var actual = Convert.ToHexString(hash);

        if (!string.Equals(actual, expected.Replace("sha256:", null), StringComparison.OrdinalIgnoreCase))
        {
            throw new PackRegistryException(
                $"The download of {target.PackVersion} does not match the checksum the registry " +
                $"published. Expected {expected}, got {actual.ToLower(CultureInfo.InvariantCulture)}. " +
                "Nothing has been installed.");
        }
    }

    /// <summary>Where a version downloads from: https, or a file when the pack source is a folder here.</summary>
    private Uri ResolveDownloadUri(PackCatalogEntry entry, PackCatalogVersion target)
    {
        var index = entry.Registry is { Length: > 0 } registry ? _registry.ResolveIndexUri(registry) : null;
        Uri uri;

        try
        {
            uri = Uri.TryCreate(target.Version.Url, UriKind.Absolute, out var absolute)
                ? absolute
                : index is not null
                    ? new Uri(index, target.Version.Url)
                    : throw new PackRegistryException(
                        $"'{target.Version.Url}' is a relative address and there is no registry to resolve it against.");
        }
        catch (UriFormatException ex)
        {
            throw new PackRegistryException(
                $"The pack source gives '{target.Version.Url}' as the address of {target.PackVersion}, which is not " +
                "an address. Nothing was downloaded.",
                ex);
        }

        if (uri.IsFile)
        {
            return index?.IsFile == true
                ? uri
                : throw new PackRegistryException(
                    $"The pack source on the web gives a file on this computer ('{PathDisplay.Show(uri.LocalPath)}') as the address of " +
                    $"{target.PackVersion}. Nothing was downloaded.");
        }

        return Xxsm.Core.Io.UntrustedLocation.IsWebAddress(uri.OriginalString, out _)
            ? uri
            : throw new PackRegistryException(
                $"The pack source gives '{uri}' as the address of {target.PackVersion}; XXSM downloads packs only " +
                "over https. Nothing was downloaded.");
    }
}
