namespace Xxsm.Desktop.ViewModels.Pages;

public sealed partial class CharacterDetailPageViewModel
{

    /// <summary>Decodes a thumbnail for each skin tab, holding the leases until the page moves on.</summary>
    private async Task LoadSkinPortraitsAsync(GameData data, CharacterTileViewModel character)
    {
        var tabs = SkinFilters
            .Where(filter => !filter.IsAll)
            .ToDictionary(filter => filter.InternalName!, StringComparer.OrdinalIgnoreCase);

        foreach (var member in character.Family)
        {
            if (!tabs.TryGetValue(member.InternalName, out var tab))
            {
                continue;
            }

            IBitmapLease? handle;

            try
            {
                handle = await _portraits.AcquireAsync(data, member, ActivationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Show() may have moved on to a different character while this was decoding.
            if (!ReferenceEquals(_character, character))
            {
                handle?.Dispose();
                return;
            }

            if (handle is null)
            {
                continue;
            }

            _skinPortraits.Add(handle);
            tab.Portrait = handle.Bitmap;

            if (ReferenceEquals(tab, SelectedSkinFilter))
            {
                RaiseHeaderPortraitChanged();
            }
        }
    }

    private void RaiseHeaderPortraitChanged() => OnPropertiesChanged(nameof(HeaderPortrait), nameof(HasHeaderPortrait));

    private void ReleaseSkinPortraits()
    {
        foreach (var handle in _skinPortraits)
        {
            handle.Dispose();
        }

        _skinPortraits = [];
    }

    // A mod's picture

    /// <summary>Chooses a picture for the selected mod from the file picker. The pen over the thumbnail.</summary>
    [RelayCommand]
    private Task ChooseModImageAsync() => SelectedRow is not { } row
        ? Task.CompletedTask
        : _runner.RunAsync(
            Heading,
            async ct =>
            {
                var picked = await _picker
                    .PickFileAsync(
                        Text[nameof(Strings.ModImage_PickerTitle)],
                        [new FileTypeFilter(Text[nameof(Strings.ModImage_FileType)], [.. IModPreviewEditor.SupportedExtensions])],
                        cancellationToken: ct)
                    .ConfigureAwait(true);

                if (picked is { Length: > 0 })
                {
                    await SetModImageAsync(row, PreviewImageSource.FromFile(picked), ct).ConfigureAwait(true);
                }
            },
            ActivationToken);

    /// <summary>Uses the picture on the clipboard for the selected mod: Ctrl+V, or the right-click menu.</summary>
    [RelayCommand]
    private Task PasteModImageAsync() => SelectedRow is not { } row
        ? Task.CompletedTask
        : _runner.RunAsync(
            Heading,
            async ct =>
            {
                if (await _clipboard.ReadAsync(ct).ConfigureAwait(true) is not { } image)
                {
                    _notifications.Add(NotificationSeverity.Warning, Heading, Text[nameof(Strings.ModImage_NothingToPaste)]);
                    return;
                }

                await SetModImageAsync(row, image, ct).ConfigureAwait(true);
            },
            ActivationToken);

    /// <summary>Uses an image file dropped onto the selected mod's picture.</summary>
    public Task DropModImageAsync(string path) =>
        string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : DropModImageAsync(PictureDrop.FromFile(path));

    /// <summary>Uses a picture dropped onto the selected mod's picture, fetching a web one first.</summary>
    /// <param name="drop">What the drop carried.</param>
    /// <returns>A task that completes when the picture is set and shown.</returns>
    public Task DropModImageAsync(PictureDrop drop) =>
        SelectedRow is not { } row ? Task.CompletedTask : DropModImageAsync(row, drop);

    /// <summary>Uses a picture dropped onto a mod's row as its picture, then selects the row.</summary>
    /// <param name="row">The mod it was dropped on.</param>
    /// <param name="drop">What the drop carried.</param>
    /// <returns>A task that completes when the picture is set and shown.</returns>
    public Task DropModImageAsync(ModRowViewModel row, PictureDrop drop)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(drop);

        return _runner.RunAsync(
            Heading,
            async ct => await SetModImageAsync(row, await drop.ToSourceAsync(_downloader, Text, ct).ConfigureAwait(true), ct)
                .ConfigureAwait(true),
            ActivationToken);
    }

    /// <summary>Removes the selected mod's picture; only XXSM's own stored copy goes to the trash.</summary>
    [RelayCommand(CanExecute = nameof(HasPreviewImage))]
    private Task ClearModImageAsync() => SelectedRow is not { } row
        ? Task.CompletedTask
        : _runner.RunAsync(
            Heading,
            async ct =>
            {
                if (!await _pictures.ClearAsync(row.Path, ct).ConfigureAwait(true))
                {
                    return;
                }

                // Forget what is on screen, or the pane keeps showing the old bitmap for the same mod.
                _reselectPath = row.Path;
                _previewFor = null;

                await _rescan(ct).ConfigureAwait(true);
            },
            ActivationToken);

    private async Task SetModImageAsync(ModRowViewModel row, PreviewImageSource image, CancellationToken cancellationToken)
    {
        if (image.FilePath is { } file && !IModPreviewEditor.IsSupportedImage(file))
        {
            _notifications.Add(NotificationSeverity.Warning, Heading, Text.Format(nameof(Strings.ModImage_Unsupported), PathDisplay.Show(file)));
            return;
        }

        await _pictures.SetAsync(row.Path, image, cancellationToken).ConfigureAwait(true);

        // Forget what is on screen, or the pane never looks again for the same mod.
        _reselectPath = row.Path;
        _previewFor = null;

        await _rescan(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>Brings <see cref="PreviewImage"/> in line with the selection, keyed on path, not row.</summary>
    private void UpdatePreviewImage()
    {
        var wanted = SelectedRow?.Path;

        if (PathComparer.AreEqual(wanted, _previewFor))
        {
            return;
        }

        _previewLoad?.Cancel();
        _previewLoad?.Dispose();
        _previewLoad = null;

        // Not disposed here on purpose: the cache owns the bitmap; releasing only allows eviction.
        PreviewImage = null;
        _previewLease?.Dispose();
        _previewLease = null;
        _previewFor = wanted;

        if (SelectedRow is not { } row)
        {
            return;
        }

        var load = CancellationTokenSource.CreateLinkedTokenSource(ActivationToken);
        _previewLoad = load;

        Track(LoadPreviewImageAsync(row, load.Token));
    }

    private async Task LoadPreviewImageAsync(ModRowViewModel row, CancellationToken cancellationToken)
    {
        IBitmapLease? lease;

        try
        {
            lease = await _previews.AcquireAsync(row.Mod, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // The selection may have moved on while this was decoding.
        if (cancellationToken.IsCancellationRequested || !PathComparer.AreEqual(_previewFor, row.Path))
        {
            lease?.Dispose();
            return;
        }

        _previewLease = lease;
        PreviewImage = lease?.Bitmap;
    }

    private async Task LoadPortraitAsync(GameData data, MergedVariant variant)
    {
        IBitmapLease? handle;

        try
        {
            handle = await _portraits.AcquireAsync(data, variant, ActivationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        // Show() may have moved on to a different character while this was decoding.
        if (!ReferenceEquals(_character?.Variant, variant))
        {
            handle?.Dispose();
            return;
        }

        _portraitHandle = handle;
        Portrait = handle?.Bitmap;
    }
}
