namespace Xxsm.Desktop.ViewModels;

/// <summary>"Apply Evening?": what a profile would switch on and off, whole, before anything is switched.</summary>
public sealed partial class ProfileApplyViewModel(
    ITextCatalogue text,
    Func<ProfileApplyPlan, Task> apply) : ObservableState
{
    private ProfileApplyPlan? _plan;

    /// <summary>Whether the panel is on screen.</summary>
    [ObservableProperty]
    private bool _isOpen;

    /// <summary>"Apply Evening?", or "Switch every mod off?"</summary>
    [ObservableProperty]
    private string _heading = string.Empty;

    /// <summary>What applying does, under the heading.</summary>
    [ObservableProperty]
    private string _body = string.Empty;

    /// <summary>The mods it would switch on, by name.</summary>
    public ObservableCollection<string> SwitchOn { get; } = [];

    /// <summary>The mods it would switch off, by name.</summary>
    public ObservableCollection<string> SwitchOff { get; } = [];

    /// <summary>The mods it names that are not in the Mods folder any more.</summary>
    public ObservableCollection<string> Missing { get; } = [];

    /// <summary>One sentence per mod that is there more than once, saying which copy will be on.</summary>
    public ObservableCollection<string> Copies { get; } = [];

    /// <summary>"Switch on: 3 mods".</summary>
    [ObservableProperty]
    private string _switchOnLabel = string.Empty;

    /// <summary>"Switch off: 17 mods".</summary>
    [ObservableProperty]
    private string _switchOffLabel = string.Empty;

    /// <summary>"Not in the Mods folder any more: 2 mods".</summary>
    [ObservableProperty]
    private string _missingLabel = string.Empty;

    /// <summary>What the button that applies it says.</summary>
    [ObservableProperty]
    private string _applyText = string.Empty;

    /// <summary>Whether applying would change anything.</summary>
    [ObservableProperty]
    private bool _canApply;

    /// <summary>Said instead of the lists when nothing would change.</summary>
    [ObservableProperty]
    private string? _nothingText;

    /// <summary>Whether there is anything to switch on.</summary>
    public bool HasSwitchOn => SwitchOn.Count > 0;

    /// <summary>Whether there is anything to switch off.</summary>
    public bool HasSwitchOff => SwitchOff.Count > 0;

    /// <summary>Whether any mod it names has gone.</summary>
    public bool HasMissing => Missing.Count > 0;

    /// <summary>Whether any mod it names is there twice.</summary>
    public bool HasCopies => Copies.Count > 0;

    /// <summary>Shows what applying a profile would do.</summary>
    public void Open(ProfileApplyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Show(
            plan,
            text.Format(nameof(Strings.ProfileApply_Heading), plan.Profile.Name),
            text[nameof(Strings.ProfileApply_Body)],
            text.Format(nameof(Strings.ProfileApply_Nothing), plan.Profile.Name));
    }

    /// <summary>Shows what switching every mod off would do: the same lists, its own words.</summary>
    /// <param name="plan">A plan from <see cref="IProfileService.PlanAllOffAsync"/>.</param>
    public void OpenAllOff(ProfileApplyPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        Show(
            plan,
            text[nameof(Strings.AllOff_Heading)],
            text[nameof(Strings.AllOff_Body)],
            text[nameof(Strings.AllOff_Nothing)]);
    }

    private void Show(ProfileApplyPlan plan, string heading, string body, string nothing)
    {
        _plan = plan;
        Heading = heading;
        Body = body;

        Fill(SwitchOn, plan.Switches.Where(change => change.Enable).Select(change => change.Mod.DisplayName));
        Fill(SwitchOff, plan.Switches.Where(change => !change.Enable).Select(change => change.Mod.DisplayName));
        Fill(Missing, plan.Missing.Select(entry => entry.Name is { Length: > 0 } name ? name : entry.Path));
        Fill(Copies, plan.Copies.Select(copy => text.Format(
            nameof(Strings.ProfileApply_Copy), copy.Chosen.DisplayName, copy.Chosen.VariantFolderName ?? copy.Chosen.Name)));

        SwitchOnLabel = text.Format(nameof(Strings.ProfileApply_On), text.Mods(SwitchOn.Count));
        SwitchOffLabel = text.Format(nameof(Strings.ProfileApply_Off), text.Mods(SwitchOff.Count));
        MissingLabel = text.Format(nameof(Strings.ProfileApply_Missing), text.Mods(Missing.Count));
        ApplyText = text.Format(nameof(Strings.ProfileApply_Apply), text.Mods(plan.Switches.Count));
        CanApply = !plan.IsEmpty;
        NothingText = plan.IsEmpty ? nothing : null;

        OnPropertiesChanged(nameof(HasSwitchOn), nameof(HasSwitchOff), nameof(HasMissing), nameof(HasCopies));

        IsOpen = true;
    }

    /// <summary>Closes the panel without switching anything.</summary>
    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        _plan = null;
    }

    /// <summary>Switches what the panel lists.</summary>
    [RelayCommand]
    private Task ApplyAsync()
    {
        if (_plan is not { } plan || !CanApply)
        {
            return Task.CompletedTask;
        }

        Close();
        return apply(plan);
    }

    private static void Fill(ObservableCollection<string> target, IEnumerable<string> items)
    => CollectionItems.Replace(target, () => items);
}
