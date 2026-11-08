namespace Xxsm.Desktop.ViewModels.Pages;

/// <summary>A draft on the Studio page's list.</summary>
/// <param name="Summary">What the store knows about it.</param>
/// <param name="SummaryText">"12 characters · version 2026.09.15".</param>
public sealed record StudioDraftChoiceViewModel(StudioDraftSummary Summary, string SummaryText)
{
    /// <summary>The game.</summary>
    public string GameId => Summary.GameId;

    /// <summary>The game's name.</summary>
    public string DisplayName => Summary.DisplayName;

    /// <summary>Why it cannot be read, or null.</summary>
    public string? Error => Summary.Error;

    /// <summary>Whether it can be opened. A broken draft is listed, so its owner can see it, but not opened.</summary>
    public bool CanOpen => Summary.Error is null;

    /// <summary>The draft's own icon, shown before its name.</summary>
    public GameIconViewModel? Icon { get; init; }
}

/// <summary>An installed pack with no draft yet, offered as a starting point.</summary>
public sealed record StudioPackChoiceViewModel(string GameId, string DisplayName, string PackVersion)
{
    /// <summary>The installed pack's icon, shown before its name.</summary>
    public GameIconViewModel? Icon { get; init; }

    /// <summary>The version as the Packs page shows it, <c>26.9.27</c>.</summary>
    public string DisplayVersion => PackVersionText.Display(PackVersion);
}

