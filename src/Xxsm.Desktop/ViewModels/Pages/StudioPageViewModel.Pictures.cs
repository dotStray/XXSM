namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class StudioPageViewModel
{

    // Pictures in the table

    /// <summary>Chooses a picture file for one character, stored under a name of its own.</summary>
    /// <returns>A task that completes when the picture is in the draft, or the picker was closed.</returns>
    [RelayCommand]
    public Task ChoosePictureAsync(StudioCharacterRowViewModel? row)
    {
        if (row is null || Session is not { } session)
        {
            return Task.CompletedTask;
        }

        return _runner.RunAsync(
            Heading,
            async ct =>
            {
                var file = await PickPictureFileAsync(row, ct).ConfigureAwait(true);

                // Closed, or the draft changed underneath the picker: nowhere to write it.
                if (file is null || !ReferenceEquals(Session, session))
                {
                    return;
                }

                await StorePictureAsync(row, PreviewImageSource.FromFile(file), ct).ConfigureAwait(true);
            },
            ActivationToken);
    }

    /// <summary>Asks for a picture file for a character.</summary>
    private Task<string?> PickPictureFileAsync(StudioCharacterRowViewModel row, CancellationToken ct) =>
        _picker.PickFileAsync(
            Text.Format(nameof(Strings.Studio_Picture_Pick), row.DisplayName),
            [new FileTypeFilter(Text[nameof(Strings.Studio_Wizard_Images)], StudioDraftStore.ImageExtensions)],
            null,
            ct);

    /// <summary>The picture for one row: the loaded one if the same file, else a new one; null for none.</summary>
    private StudioPictureViewModel? PictureFor(string gameId, PackVariant variant, HashSet<string> kept)
    {
        if (variant.Image is not { Length: > 0 } image || _store.GetImageVersion(gameId, image) is not { } version)
        {
            return null;
        }

        var key = image + "\n" + version;
        kept.Add(variant.InternalName);

        if (_pictures.TryGetValue(variant.InternalName, out var existing))
        {
            if (string.Equals(existing.Key, key, StringComparison.Ordinal))
            {
                return existing;
            }

            existing.Dispose();
        }

        var picture = new StudioPictureViewModel(key);
        _pictures[variant.InternalName] = picture;
        Track(picture.LoadAsync(ct => _thumbnails.AcquireAsync(gameId, image, version, ct)));
        return picture;
    }

    /// <summary>Lets go of the pictures no row uses any more; all of them when none are kept.</summary>
    private void ReleasePictures(HashSet<string> kept)
    {
        foreach (var name in _pictures.Keys.Where(name => !kept.Contains(name)).ToList())
        {
            _pictures[name].Dispose();
            _pictures.Remove(name);
        }
    }


    // A picture for a character

    /// <summary>Copies a picture into the draft under a name of its own and makes it the character's.</summary>
    /// <returns>True when the draft has it.</returns>
    private async Task<bool> StorePictureAsync(StudioCharacterRowViewModel row, PreviewImageSource image, CancellationToken ct)
    {
        if (Session is not { } session)
        {
            return false;
        }

        var path = await _store.StoreImageAsync(session.Current.GameId, row.InternalName, image, ct).ConfigureAwait(true);

        // The draft changed underneath the copy: nowhere to write it.
        return ReferenceEquals(Session, session)
               && Edit(draft => DraftEdits.EditCharacter(
                   draft, row.InternalName, new CharacterEdit { Image = EditField<string>.To(path) }).Draft);
    }

    /// <summary>Copies a portrait that is a file on this computer into the draft, so the pack carries it.</summary>
    private Task<bool> CopyPictureInAsync(StudioCharacterRowViewModel row) =>
        _runner.RunAsync(
            Heading,
            async ct =>
            {
                var image = Session?.Current.Variants
                    .FirstOrDefault(v => string.Equals(v.InternalName, row.InternalName, StringComparison.Ordinal))?.Image;

                if (image is not { Length: > 0 })
                {
                    return;
                }

                var file = Uri.TryCreate(image, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : image;

                await StorePictureAsync(row, PreviewImageSource.FromFile(file), ct).ConfigureAwait(true);
            },
            ActivationToken);
}
