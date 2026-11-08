namespace Xxsm.Desktop.ViewModels;

public sealed partial class CharacterManagerViewModel
{

    /// <summary>Chooses a portrait for the character being edited.</summary>
    [RelayCommand]
    private Task ChoosePortraitAsync()
    {
        if (Editor is not { } editor)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                var chosen = await picker.PickFileAsync(
                        Text[nameof(Strings.CharacterEditor_Portrait_PickerTitle)],
                        [
                            new FileTypeFilter(
                                Text[nameof(Strings.CharacterEditor_Portrait_FileType)],
                                IModPreviewEditor.SupportedExtensions),
                        ],
                        cancellationToken: ct)
                    .ConfigureAwait(true);

                if (chosen is { Length: > 0 })
                {
                    await editor.UsePortraitAsync(PreviewImageSource.FromFile(chosen)).ConfigureAwait(true);
                }
            },
            CancellationToken.None);
    }

    /// <summary>Uses the clipboard's picture as the portrait: Ctrl+V on the picture, or its menu.</summary>
    [RelayCommand]
    private Task PastePortraitAsync()
    {
        if (Editor is not { } editor)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                if (await clipboard.ReadAsync(ct).ConfigureAwait(true) is not { } image)
                {
                    editor.PortraitError = Text[nameof(Strings.ModImage_NothingToPaste)];
                    return;
                }

                await editor.UsePortraitAsync(image).ConfigureAwait(true);
            },
            CancellationToken.None);
    }

    /// <summary>Uses an image file dropped on the open editor as the portrait.</summary>
    /// <returns>A task that completes when the picture is showing, or has been refused.</returns>
    public Task DropPortraitAsync(string path) =>
        string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : DropPortraitAsync(PictureDrop.FromFile(path));

    /// <summary>What a drop carried as a picture: the file, or one dragged from a web page, fetched.</summary>
    /// <exception cref="ModOperationException">The drop is not a picture, or it could not be fetched.</exception>
    public Task<PreviewImageSource> ReadDropAsync(PictureDrop drop, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(drop);

        return drop.ToSourceAsync(downloader, Text, cancellationToken);
    }

    /// <summary>Uses a picture dropped on the open editor as the portrait, fetching a web one first.</summary>
    /// <returns>A task that completes when the picture is showing, or has been refused.</returns>
    public Task DropPortraitAsync(PictureDrop drop)
    {
        ArgumentNullException.ThrowIfNull(drop);

        if (Editor is not { } editor)
        {
            return Task.CompletedTask;
        }

        return runner.RunAsync(
            Heading,
            async ct =>
            {
                PreviewImageSource picture;

                try
                {
                    picture = await drop.ToSourceAsync(downloader, Text, ct).ConfigureAwait(true);
                }
                catch (ModOperationException exception)
                {
                    editor.PortraitError = exception.Message;
                    return;
                }

                await editor.UsePortraitAsync(picture).ConfigureAwait(true);
            },
            CancellationToken.None);
    }
}
