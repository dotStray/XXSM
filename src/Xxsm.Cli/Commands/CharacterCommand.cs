namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm character</c>: the Character Manager, headless.</summary>
internal static partial class CharacterCommand
{
    /// <summary>Builds the command.</summary>
    public static Command Create() =>
        new("character", "Create, edit and delete characters, and teach them their hashes.")
        {
            CreateList(),
            CreateShow(),
            CreateCreate(),
            CreateEdit(),
            CreateDelete(),
            CreateRestore(),
            CreateHashes(),
            CreateLearn(),
        };

    private static Option<string> GameOption() => new("--game")
    {
        Description = "Which game's characters to work with.",
        Required = true,
    };

    private static Option<string?> PackOption() => new("--pack")
    {
        Description = "Use a pack directory directly instead of the installed one.",
    };

    /// <summary>Loads the merged data; a game with only an overlay and no pack is fine here.</summary>
    private static async Task<GameData> LoadAsync(
        ServiceProvider provider, string gameId, string? explicitPack, CancellationToken cancellationToken)
    {
        var directory = explicitPack ?? await provider
            .GetRequiredService<IPackInstaller>()
            .FindActivePackDirectoryAsync(gameId, cancellationToken)
            .ConfigureAwait(false);

        return await provider.GetRequiredService<IGameDataService>()
            .LoadAsync(gameId, directory, cancellationToken)
            .ConfigureAwait(false);
    }
}
