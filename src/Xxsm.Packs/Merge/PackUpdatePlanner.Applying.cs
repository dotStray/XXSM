using Xxsm.Packs.Portraits;

namespace Xxsm.Packs.Merge;

public sealed partial class PackUpdatePlanner
{
    /// <summary>Protects corrections before switching between two installed versions.</summary>
    internal async Task SwitchAsync(string gameId, string? previous, string? next, IGamePackLoader loader,
        IOverlayStore overlays, ISkippedUpdatesStore skipped, IAppPaths paths, CancellationToken cancellationToken)
    {
        if (previous is null || next is null || PathComparer.AreEqual(previous, next))
        {
            return;
        }

        var oldPack = await loader.LoadAsync(previous, cancellationToken).ConfigureAwait(false);
        var newPack = await loader.LoadAsync(next, cancellationToken).ConfigureAwait(false);
        await ApplyAsync(gameId, oldPack, newPack, overlays, skipped, paths, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Runs the update planner and saves the result, so an update never changes an edited variant.</summary>
    internal async Task<PackUpdatePlan> ApplyAsync(string gameId, GamePack? currentPack, GamePack newPack,
        IOverlayStore overlays, ISkippedUpdatesStore skipped, IAppPaths paths, CancellationToken cancellationToken)
    {
        // One turn with every other change to this overlay: a character edit saved meanwhile must survive.
        var pictures = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        var plan = await overlays.UpdatePreparedAsync(
            gameId,
            async overlay =>
            {
                if (currentPack is not null && overlay.Variants is { Count: > 0 } edits)
                {
                    await PreparePicturesAsync(currentPack, newPack, edits, pictures, paths, cancellationToken).ConfigureAwait(false);
                }

                var planned = Plan(currentPack, newPack, overlay, pictures);
                var hasSomethingToSay = planned.SkippedUpdates.Count > 0 || planned.AdoptionCandidates.Count > 0;

                return hasSomethingToSay || File.Exists(overlays.GetOverlayPath(gameId))
                    ? OverlayUpdate.Write(planned.Overlay, planned)
                    : OverlayUpdate.Keep(planned);
            },
            cancellationToken).ConfigureAwait(false);

        // Recorded for the review; an update that withholds nothing clears the old record.
        await skipped.SaveAsync(new SkippedUpdateRecord
        {
            GameId = gameId,
            PackVersion = newPack.PackVersion,
            RecordedAt = DateTimeOffset.UtcNow,
            Updates = plan.SkippedUpdates,
        }, cancellationToken).ConfigureAwait(false);
        return plan;
    }

    /// <summary>Keep local pictures outside the version folder. Reuse copies on an overlay save retry.</summary>
    private async Task PreparePicturesAsync(GamePack current, GamePack next, IReadOnlyDictionary<string, OverlayVariant> edits,
        Dictionary<string, string?> pictures, IAppPaths paths, CancellationToken cancellationToken)
    {
        var incoming = next.Variants.ToDictionary(v => v.InternalName, StringComparer.OrdinalIgnoreCase);
        foreach (var old in current.Variants)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = old.InternalName;
            if (!edits.TryGetValue(name, out var edit) || edit.IsSpecified(OverlayFields.Image, edit.Image)
                || pictures.ContainsKey(name) || string.IsNullOrWhiteSpace(old.Image)
                || UntrustedLocation.IsWebAddress(old.Image, out _))
            {
                continue;
            }

            var fields = GetProtectedFields(edit);
            if (!fields.Contains(AllFields) && !fields.Contains(OverlayFields.Image))
            {
                continue;
            }

            var replacement = incoming.GetValueOrDefault(name)?.Image;
            var source = LocalPicture(current, old.Image);
            var target = LocalPicture(next, replacement);
            if (source is null)
            {
                // Never promote an untrusted absolute or escaping pack path to a trusted overlay path.
                if (target is not null || !SameValue(old.Image, replacement))
                {
                    pictures[name] = null;
                }

                continue;
            }

            var image = PreviewImageSource.FromFile(source);
            if (target is not null && SameValue(old.Image, replacement))
            {
                var before = await image.ReadAsync(cancellationToken).ConfigureAwait(false);
                var after = await PreviewImageSource.FromFile(target).ReadAsync(cancellationToken).ConfigureAwait(false);
                if (before.AsSpan().SequenceEqual(after))
                {
                    continue;
                }

                image = PreviewImageSource.FromBytes(before, image.Extension);
            }

            var store = portraits ?? new CharacterPortraitStore(paths, TimeProvider.System, _logger);
            var saved = await store.StoreAsync(current.GameId, image, cancellationToken).ConfigureAwait(false);
            pictures[name] = new Uri(saved).LocalPath;
        }
    }

    private static string? LocalPicture(GamePack pack, string? image) =>
        UntrustedLocation.TryResolveInside(pack.Directory, image, out var path)
        && PathComparer.TryResolveExisting(path, out var resolved)
        && UntrustedLocation.IsSameOrUnderExactly(pack.Directory, resolved)
        && UntrustedLocation.IsRegularFile(resolved) ? resolved : null;
}
