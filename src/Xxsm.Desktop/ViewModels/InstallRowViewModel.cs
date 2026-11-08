namespace Xxsm.Desktop.ViewModels;
/// <summary>One mod an install source contains, as the confirm step shows it.</summary>
public sealed partial class InstallRowViewModel : ObservableState, IDisposable
{
    /// <summary>Decode width for a pasted picture: twice the card's picture column, for HiDPI.</summary>
    private const int DecodeWidthPixels = 520;

    private readonly ITextCatalogue _text;
    private readonly IClipboardImageReader _clipboard;
    private readonly IStoragePicker _picker;
    private readonly IPictureDownloader _downloader;
    private readonly IGameBananaClient _gameBanana;
    private readonly IAppSettingsStore _settings;
    private readonly ILogger _logger;
    private PreviewImageSource? _chosenPicture;
    private bool _disposed;

    /// <summary>Creates the row.</summary>
    /// <param name="candidate">The candidate it stands for.</param>
    /// <param name="targets">Every character the mod could be filed under.</param>
    /// <param name="text">The interface's wording.</param>
    /// <param name="clipboard">Reads a pasted picture.</param>
    /// <param name="picker">Chooses a picture file.</param>
    /// <param name="downloader">Fetches a picture dragged in from a web page.</param>
    /// <param name="gameBanana">Reads a mod's page when the address box is filled in and Fetch is pressed.</param>
    /// <param name="settings">Read for whether looking mods up is allowed at all.</param>
    /// <param name="logger">Where a picture that will not decode is recorded.</param>
    /// <param name="filesExpanded">Whether the file list starts open: when the source held one mod.</param>
    public InstallRowViewModel(
        InstallCandidate candidate,
        IReadOnlyList<CharacterChoiceViewModel> targets,
        ITextCatalogue text,
        IClipboardImageReader clipboard,
        IStoragePicker picker,
        IPictureDownloader downloader,
        IGameBananaClient gameBanana,
        IAppSettingsStore settings,
        ILogger logger,
        bool filesExpanded = false)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(clipboard);
        ArgumentNullException.ThrowIfNull(picker);
        ArgumentNullException.ThrowIfNull(downloader);
        ArgumentNullException.ThrowIfNull(gameBanana);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(logger);

        Candidate = candidate;
        Targets = targets;
        _text = text;
        _clipboard = clipboard;
        _picker = picker;
        _downloader = downloader;
        _gameBanana = gameBanana;
        _settings = settings;
        _logger = logger.ForContext<InstallRowViewModel>();
        _name = candidate.Name;
        _displayName = candidate.Name;
        _areFilesExpanded = filesExpanded;

        _target = candidate.SuggestedVariantId is { Length: > 0 } suggested
            ? targets.FirstOrDefault(choice =>
                string.Equals(choice.InternalName, suggested, StringComparison.OrdinalIgnoreCase))
            : null;

        if (candidate.PreviewPath is { Length: > 0 } own)
        {
            PictureReady = ShowAsync(PreviewImageSource.FromFile(own));
        }
    }

    /// <summary>The candidate. Installing hands these back, not the view models.</summary>
    public InstallCandidate Candidate { get; }

    /// <summary>Every character the mod could be filed under.</summary>
    public IReadOnlyList<CharacterChoiceViewModel> Targets { get; }

    /// <summary>Whether this mod will be installed. Every row starts ticked.</summary>
    [ObservableProperty]
    private bool _isSelected = true;

    /// <summary>The folder name to install it as. Editable.</summary>
    [ObservableProperty]
    private string _name;

    /// <summary>What to call it; starts as the folder name and is written only when changed.</summary>
    [ObservableProperty]
    private string _displayName;

    /// <summary>Who made it. Written to <c>.xxsm/mod.json</c> when filled in.</summary>
    [ObservableProperty]
    private string _author = string.Empty;

    /// <summary>The mod's page address, written to <c>.xxsm/mod.json</c>; a GameBanana one can be fetched.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFetch))]
    private string _modUrl = string.Empty;

    /// <summary>The author's own version string, from the mod's page. Written to <c>mod.json</c>.</summary>
    [ObservableProperty]
    private string _version = string.Empty;

    /// <summary>What the mod is, as plain text from its page. Written to <c>mod.json</c>.</summary>
    [ObservableProperty]
    private string _description = string.Empty;

    /// <summary>Where on GameBanana this came from, which update checks compare against; not shown.</summary>
    public ModGameBananaInfo? GameBanana { get; set; }

    /// <summary>Whether the page is being read right now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanFetch))]
    private bool _isFetching;

    /// <summary>What the last Fetch did or could not do, or null.</summary>
    [ObservableProperty]
    private string? _fetchNote;

    /// <summary>Whether there is an address worth reading and nothing already reading it.</summary>
    public bool CanFetch => !IsFetching && GameBananaUrl.TryParseModId(ModUrl.Trim(), out _);

    /// <summary>Reads the mod's GameBanana page and fills in only what this card still has blank.</summary>
    /// <returns>A task that completes when the card has been filled in, or the reason has been shown.</returns>
    [RelayCommand]
    public async Task FetchAsync()
    {
        if (!GameBananaUrl.TryParseModId(ModUrl.Trim(), out var modId))
        {
            FetchNote = _text[nameof(Strings.ModInstall_Url_NotGameBanana)];

            return;
        }

        IsFetching = true;
        FetchNote = _text[nameof(Strings.ModInstall_Url_Fetching)];

        try
        {
            var settings = await _settings.ReadAsync(CancellationToken.None).ConfigureAwait(true);

            if (!settings.GameBanana.Enabled)
            {
                FetchNote = _text[nameof(Strings.ModInstall_Url_Off)];

                return;
            }

            var page = await _gameBanana.GetModAsync(modId, cancellationToken: CancellationToken.None)
                .ConfigureAwait(true);

            Fill(page);

            // Only when the card has no picture of its own.
            if (settings.GameBanana.DownloadPicturesOrDefault
                && page.PreviewImageUrl is { } picture
                && !HasPreview)
            {
                await UsePictureAsync(
                    await _downloader.DownloadAsync(picture, CancellationToken.None).ConfigureAwait(true))
                    .ConfigureAwait(true);
            }

            FetchNote = _text[nameof(Strings.ModInstall_Url_Fetched)];
        }
        catch (XxsmException ex)
        {
            FetchNote = ex.Message;
        }
        finally
        {
            IsFetching = false;
        }
    }

    /// <summary>Puts a page's words into whichever boxes are still empty; the folder name is left alone.</summary>
    /// <param name="page">What GameBanana said.</param>
    internal void Fill(GameBananaMod page)
    {
        ArgumentNullException.ThrowIfNull(page);

        if (DisplayName.Trim().Length == 0 || string.Equals(DisplayName, Candidate.Name, StringComparison.Ordinal))
        {
            DisplayName = page.Name ?? DisplayName;
        }

        if (Author.Trim().Length == 0 && page.Author is { Length: > 0 } author)
        {
            Author = author;
        }

        if (Version.Trim().Length == 0 && page.Version is { Length: > 0 } version)
        {
            Version = version;
        }

        if (Description.Trim().Length == 0
            && GameBananaText.ForStorage(page.Description) is { Length: > 0 } description)
        {
            Description = description;
        }

        ModUrl = page.PageUrl.AbsoluteUri;
    }

    /// <summary>Anything the user wants to keep with it. Written to <c>.xxsm/mod.json</c>.</summary>
    [ObservableProperty]
    private string _notes = string.Empty;

    /// <summary>Whether the list of files this mod holds is showing.</summary>
    [ObservableProperty]
    private bool _areFilesExpanded;

    /// <summary>The character it will be filed under, overriding the sorter when changed.</summary>
    [ObservableProperty]
    private CharacterChoiceViewModel? _target;

    /// <summary>Where it sits inside the archive, or empty for the source itself.</summary>
    public string RelativePath => Candidate.RelativePath;

    /// <summary>Whether it came from somewhere inside the source worth naming.</summary>
    public bool HasRelativePath => Candidate.RelativePath.Length > 0;

    /// <summary>The sorter's own account of the decision.</summary>
    public string Reason => Candidate.Reason;

    /// <summary>The folder it will land in, following any override.</summary>
    public string FolderText => Target is null
        ? Candidate.SuggestedFolderName
        : Target.DisplayName;

    /// <summary>How many hashes, files and bytes it carries.</summary>
    public string DetailText => _text.Format(
        nameof(Strings.ModInstall_Detail),
        _text.Hashes(Candidate.Learned.Hashes.Count),
        _text.Files(Candidate.FileCount),
        ByteSize.Describe(Candidate.Bytes));

    /// <summary>Whether the outfit within the family is a guess rather than a hash match.</summary>
    public bool IsUncertain => Candidate.VariantIsUncertain;

    /// <summary>What kind of guess it is, for the badge.</summary>
    public string CertaintyText => Candidate.Learned.Decision.MemberDecidedByName
        ? _text[nameof(Strings.SortReview_Guess_Name)]
        : _text[nameof(Strings.SortReview_Guess_Default)];

    /// <summary>The picture on the card: one the user dropped, pasted or chose, else the mod's own.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPreview))]
    private Bitmap? _previewImage;

    /// <summary>Why the last picture offered could not be used, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPictureError))]
    private string? _pictureError;

    /// <summary>Whether there is a picture to show.</summary>
    public bool HasPreview => PreviewImage is not null;

    /// <summary>Completes once the most recent picture has decoded, or been refused.</summary>
    public Task PictureReady { get; private set; } = Task.CompletedTask;

    /// <summary>Whether <see cref="PictureError"/> has something to say.</summary>
    public bool HasPictureError => PictureError is { Length: > 0 };

    /// <summary>Chooses a picture file for this mod.</summary>
    [RelayCommand]
    private async Task ChoosePictureAsync()
    {
        var picked = await _picker
            .PickFileAsync(
                _text[nameof(Strings.ModImage_PickerTitle)],
                [new FileTypeFilter(_text[nameof(Strings.ModImage_FileType)], [.. IModPreviewEditor.SupportedExtensions])])
            .ConfigureAwait(true);

        if (picked is { Length: > 0 })
        {
            await UsePictureAsync(PreviewImageSource.FromFile(picked)).ConfigureAwait(true);
        }
    }

    /// <summary>Uses the picture on the clipboard: Ctrl+V on the picture, or the right-click menu.</summary>
    [RelayCommand]
    private async Task PastePictureAsync()
    {
        if (await _clipboard.ReadAsync().ConfigureAwait(true) is not { } image)
        {
            PictureError = _text[nameof(Strings.ModImage_NothingToPaste)];
            return;
        }

        await UsePictureAsync(image).ConfigureAwait(true);
    }

    /// <summary>Uses an image file dropped onto the card's picture.</summary>
    /// <returns>A task that completes when the picture is showing, or has been refused.</returns>
    public Task DropPictureAsync(string path) => UsePictureAsync(PreviewImageSource.FromFile(path));

    /// <summary>Shows a picture the panel already fetched from the mod's GameBanana page.</summary>
    /// <returns>A task that completes when it is showing, or has been refused.</returns>
    internal Task UseFetchedPictureAsync(PreviewImageSource picture) => UsePictureAsync(picture);

    /// <summary>Uses a picture dropped onto the card: a file, or one from a web page, fetched first.</summary>
    /// <returns>A task that completes when the picture is showing, or has been refused.</returns>
    public async Task DropPictureAsync(PictureDrop drop)
    {
        ArgumentNullException.ThrowIfNull(drop);

        PreviewImageSource picture;

        try
        {
            picture = await drop.ToSourceAsync(_downloader, _text, CancellationToken.None).ConfigureAwait(true);
        }
        catch (ModOperationException exception)
        {
            PictureError = exception.Message;
            return;
        }

        await UsePictureAsync(picture).ConfigureAwait(true);
    }

    /// <summary>Shows a picture and keeps it for the install once decoded; a non-picture is refused here.</summary>
    private async Task UsePictureAsync(PreviewImageSource image)
    {
        if (image.FilePath is { } file && !IModPreviewEditor.IsSupportedImage(file))
        {
            PictureError = _text.Format(nameof(Strings.ModImage_Unsupported), PathDisplay.Show(file));
            return;
        }

        var showing = ShowAsync(image);
        PictureReady = showing;

        if (await showing.ConfigureAwait(true))
        {
            _chosenPicture = image;
        }
    }

    private async Task<bool> ShowAsync(PreviewImageSource image)
    {
        Bitmap decoded;
        byte[] bytes;

        try
        {
            bytes = await image.ReadAsync().ConfigureAwait(true);
        }
        catch (ModOperationException exception)
        {
            PictureError = exception.Message;
            return false;
        }

        // The size is read from the header before anything is decoded.
        if (PictureSize.TryRead(bytes, out var size) && size.IsTooLarge)
        {
            _logger.Warning(
                "Not showing the picture {Source} for {Mod}: {Width} x {Height} pixels",
                image.FilePath ?? "(clipboard)", Candidate.Name, size.Width, size.Height);
            PictureError = _text.Format(nameof(Strings.ModImage_TooLarge), size.Width, size.Height);
            return false;
        }

        try
        {
            // Always scaled down as it is decoded, never at full size.
            decoded = await Task.Run(() =>
                {
                    using var stream = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(stream, DecodeWidthPixels, BitmapInterpolationMode.HighQuality);
                })
                .ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _logger.Warning(
                exception, "Could not decode the picture {Source} for {Mod}", image.FilePath ?? "(clipboard)", Candidate.Name);
            PictureError = _text.Format(nameof(Strings.ModImage_Unreadable), exception.Message);
            return false;
        }

        if (_disposed)
        {
            decoded.Dispose();
            return false;
        }

        var previous = PreviewImage;
        PreviewImage = decoded;
        PictureError = null;
        previous?.Dispose();

        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        var image = PreviewImage;
        PreviewImage = null;
        image?.Dispose();
    }

    /// <summary>The files the mod holds, relative to its own root.</summary>
    public IReadOnlyList<string> Files => Candidate.Files;

    /// <summary>Whether there is a file list to show at all.</summary>
    public bool HasFiles => Candidate.Files.Count > 0;

    /// <summary>The file list's label: how many there are.</summary>
    public string FilesHeaderText => _text.Files(Candidate.FileCount);

    /// <summary>Whether the list stops short of every file the mod holds.</summary>
    public bool IsFileListTruncated => Candidate.FileListIsTruncated;

    /// <summary>The line that says so, when it does.</summary>
    public string FileListTruncatedText => _text.Format(
        nameof(Strings.ModInstall_Files_Truncated),
        _text.Files(Candidate.FileCount - Candidate.Files.Count));

    /// <summary>Where it will land, as a path under the Mods folder.</summary>
    public string DestinationText => _text.Format(
        nameof(Strings.ModInstall_Destination),
        Target?.ModFilesName ?? Candidate.SuggestedFolderName,
        Name.Trim().Length > 0 ? Name.Trim() : Candidate.Name);

    /// <summary>What this row asks the installer to do; the installer decides what is worth writing.</summary>
    public InstallChoice ToChoice() => new(
        Candidate,
        Target?.InternalName,
        Name.Trim(),
        DisplayName: NullIfEmpty(DisplayName.Trim()),
        Author: NullIfEmpty(Author.Trim()),
        ModUrl: NullIfEmpty(ModUrl.Trim()),
        Notes: NullIfEmpty(Notes.Trim()),
        PreviewImage: _chosenPicture,
        Version: NullIfEmpty(Version.Trim()),
        Description: NullIfEmpty(Description.Trim()),
        GameBanana: GameBanana);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    partial void OnTargetChanged(CharacterChoiceViewModel? value)
    => OnPropertiesChanged(nameof(FolderText), nameof(DestinationText));

    partial void OnNameChanged(string value) => OnPropertyChanged(nameof(DestinationText));
}

