namespace Xxsm.Desktop.ViewModels;

public sealed partial class CharacterEditorViewModel
{

    /// <summary>Clears the portrait, so the initials tile is drawn instead.</summary>
    [RelayCommand]
    private void ClearImage()
    {
        ImagePath = null;
        PendingPortrait = null;
        PortraitError = null;
        ReleasePortrait();
        OnPropertyChanged(nameof(CanRemovePortrait));
    }

    /// <summary>Shows the character's current portrait, if it has one. Safe to call and forget.</summary>
    public async Task LoadPortraitAsync()
    {
        if (_existing is null || _data is null || _portraits is null)
        {
            return;
        }

        IBitmapLease? handle;

        try
        {
            handle = await _portraits.AcquireAsync(_data, _existing, _loadCts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Replaced or closed while decoding: give the lease straight back.
        if (_disposed || PendingPortrait is not null || !string.Equals(ImagePath, _existing.Image, StringComparison.Ordinal))
        {
            handle?.Dispose();
            return;
        }

        _portraitHandle = handle;
        Portrait = handle?.Bitmap;
    }

    /// <summary>Shows a picture the user gave and keeps it to store on save; a non-picture is refused here.</summary>
    /// <returns>A task that completes when the picture is showing, or has been refused.</returns>
    public Task UsePortraitAsync(PreviewImageSource image)
    {
        ArgumentNullException.ThrowIfNull(image);

        PictureReady = ShowPortraitAsync(image);
        return PictureReady;
    }

    /// <summary>Records where the picture given in the editor was stored, before the character is written.</summary>
    /// <param name="imageUrl">The stored copy, as a character's <c>image</c> holds it.</param>
    public void MarkPortraitStored(string imageUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(imageUrl);

        ImagePath = imageUrl;
        PendingPortrait = null;
        OnPropertyChanged(nameof(CanRemovePortrait));
    }

    private async Task ShowPortraitAsync(PreviewImageSource image)
    {
        if (image.FilePath is { } file && !IModPreviewEditor.IsSupportedImage(file))
        {
            PortraitError = _text.Format(nameof(Strings.ModImage_Unsupported), PathDisplay.Show(file));
            return;
        }

        byte[] bytes;
        Bitmap decoded;

        try
        {
            bytes = await image.ReadAsync().ConfigureAwait(true);

            // Refused before decoding, from the header alone.
            if (PictureSize.TryRead(bytes, out var size) && size.IsTooLarge)
            {
                PortraitError = _text.Format(nameof(Strings.ModImage_TooLarge), size.Width, size.Height);
                return;
            }

            decoded = await Task.Run(() =>
            {
                using var stream = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(stream, DecodeWidthPixels, BitmapInterpolationMode.HighQuality);
            }).ConfigureAwait(true);
        }
        catch (ModOperationException exception)
        {
            PortraitError = exception.Message;
            return;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // The decoder's own text says nothing to a user: logged in full, and the editor says what it means.
            _logger.Warning(exception, "Could not decode the portrait {Source}", image.FilePath ?? "(clipboard)");
            PortraitError = _text[nameof(Strings.CharacterEditor_Portrait_Unreadable)];
            return;
        }

        if (_disposed)
        {
            decoded.Dispose();
            return;
        }

        ReleasePortrait();
        _ownedBitmap = decoded;
        Portrait = decoded;
        PendingPortrait = PreviewImageSource.FromBytes(bytes, image.Extension);
        PortraitError = null;
        OnPropertyChanged(nameof(CanRemovePortrait));
    }

    /// <summary>Takes the picture off screen, then lets go of it: a lease back, or its own bitmap disposed.</summary>
    private void ReleasePortrait()
    {
        var owned = _ownedBitmap;
        var handle = _portraitHandle;

        _ownedBitmap = null;
        _portraitHandle = null;

        // Cleared before disposing, so the Image never draws a disposed bitmap.
        Portrait = null;

        owned?.Dispose();
        handle?.Dispose();
    }

    partial void OnImagePathChanged(string? value) => OnPropertyChanged(nameof(CanRemovePortrait));
}
