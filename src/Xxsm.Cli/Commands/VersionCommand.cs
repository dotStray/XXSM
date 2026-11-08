using Xxsm.Packs.Updates;

namespace Xxsm.Cli.Commands;

/// <summary><c>xxsm version</c>: the running version, and with <c>--check</c> whether a newer one is out.</summary>
internal static class VersionCommand
{
    /// <summary>Builds the command.</summary>
    public static Command Create()
    {
        var check = CliOptions.Option<bool>("--check",
            "Ask GitHub whether a newer XXSM is out. Nothing is downloaded; the release page is printed.");

        var command = new Command("version", "Show XXSM's version, and whether a newer one is out.") { check };

        command.SetAction(async (parse, cancellationToken) =>
        {
            AppUpdateResult? result = null;

            if (parse.GetValue(check))
            {
                await using var provider = CliHost.Build(parse);
                result = await provider.GetRequiredService<IAppUpdateChecker>()
                    .CheckAsync(cancellationToken)
                    .ConfigureAwait(false);
            }

            var report = new VersionReport(
                AppInfo.ShortVersion, result?.Latest, result?.IsNewer, result?.Page.AbsoluteUri);

            return CliOutput.WriteReport(parse, report, () =>
            {
                Console.Out.WriteLine($"XXSM {report.Version}");

                if (result is not null)
                {
                    Console.Out.WriteLine(result.IsNewer
                        ? $"XXSM {result.Latest} is out. Download it from {report.Page}"
                        : $"This is the newest: {result.Latest} is the latest release.");
                }

                return 0;
            });
        });

        return command;
    }
}
