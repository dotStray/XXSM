using Xxsm.Cli.Commands;

namespace Xxsm.Cli;

/// <summary>The <c>xxsm</c> command-line entry point.</summary>
internal static class Program
{
    /// <summary>The exit code for an operation XXSM refused or could not complete.</summary>
    private const int FailureExitCode = 1;

    /// <summary>The conventional exit code for a run stopped with Ctrl-C.</summary>
    private const int CancelledExitCode = 130;

    /// <summary>Parses the command line and runs the selected command.</summary>
    /// <remarks>An <see cref="XxsmException"/> or file error prints its message alone; the stack trace only under
    /// <c>--verbose</c>.</remarks>
    /// <param name="args">Raw process arguments.</param>
    /// <returns>The process exit code. 0 on success.</returns>
    private static async Task<int> Main(string[] args)
    {
        var parse = RootCommandFactory.Create().Parse(args);
        var json = parse.GetValue(GlobalOptions.Json);
        if (json && parse.Errors.Count > 0)
        {
            return CliOutput.Fail(parse, string.Join(Environment.NewLine, parse.Errors.Select(error => error.Message)));
        }

        // Off on purpose: the default handler prints a stack trace over the one line the user needs.
        var invocation = new InvocationConfiguration { EnableDefaultExceptionHandler = false };
        // Only the parser's own actions (help and version) use the invocation writer.
        using var parserOutput = json ? new StringWriter(CultureInfo.InvariantCulture) : null;
        if (parserOutput is not null)
        {
            invocation.Output = parserOutput;
        }

        try
        {
            var exitCode = await parse.InvokeAsync(invocation).ConfigureAwait(false);
            return parserOutput is not null && parserOutput.GetStringBuilder().Length > 0
                ? CliJson.Write(new CommandLineReport(parserOutput.ToString().TrimEnd()), exitCode)
                : exitCode;
        }
        catch (Exception ex) when (ex is XxsmException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            // Standard error, so --json output on standard out stays clean.
            var exitCode = CliOutput.Fail(parse, ex.Message, FailureExitCode);

            if (ex is Xxsm.Core.GameBanana.GameBananaFileChoiceException)
            {
                Console.Error.WriteLine("Choose one with --file <id>.");
            }

            if (parse.GetValue(GlobalOptions.Verbose))
            {
                Console.Error.WriteLine();
                Console.Error.WriteLine(ex);
            }

            return exitCode;
        }
        catch (OperationCanceledException)
        {
            return CliOutput.Fail(parse, "Cancelled. Nothing further has been changed.", CancelledExitCode);
        }
    }
}
