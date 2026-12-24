namespace Xxsm.Cli.Output;

/// <summary>A refusal before a command could produce its usual report.</summary>
internal sealed record ErrorReport(string Error);

/// <summary>Help or version text supplied by the command-line parser.</summary>
internal sealed record CommandLineReport(string Output);

internal sealed record ConfigSavedReport(string SettingsPath);

/// <summary>The effective registry list, including the built-in fallback when none are configured.</summary>
internal sealed record RegistryReport(IReadOnlyList<string> Registries, bool Changed)
{
    public static RegistryReport From(IReadOnlyList<string> configured, bool changed) =>
        new(configured.Count == 0 ? [AppInfo.DefaultRegistryUrl] : configured, changed);
}

internal sealed record ProfileRestoreReport(string RestoredPath);

internal sealed record SkippedUpdatesForgetReport(string GameId, bool Forgotten);

/// <summary>Current replacements and the corresponding shipped wording, when a reference is available.</summary>
internal sealed record TextShowReport(
    string Path, bool Exists, string ReferencePath, int? NamesKnown,
    IReadOnlyDictionary<string, string> Values, IReadOnlyDictionary<string, string>? Shipped, string? Problem);

internal sealed record TextInitReport(string Path, bool Written);

/// <summary>Unknown is absent if names could not be checked, empty if all were recognised.</summary>
internal sealed record TextCheckReport(
    string Path, bool Exists, int Reworded, int? NamesKnown, IReadOnlyList<string>? Unknown, string? Problem);
