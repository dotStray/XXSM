namespace Xxsm.Cli;

/// <summary>Runs service-backed commands with a provider that is disposed before the command finishes.</summary>
internal static class CliActions
{
    /// <summary>Sets an asynchronous action whose services are created and disposed for each invocation.</summary>
    /// <returns>The same command, with its action set.</returns>
    public static Command SetServiceAction(
        this Command command,
        Func<ParseResult, ServiceProvider, CancellationToken, Task<int>> action)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(action);

        command.SetAction(async (parse, cancellationToken) =>
        {
            await using var provider = CliHost.Build(parse);
            return await action(parse, provider, cancellationToken).ConfigureAwait(false);
        });

        return command;
    }
}
