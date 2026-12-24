namespace Xxsm.Cli.Commands;

internal static partial class ConfigCommand
{

    /// <summary><c>xxsm config registry</c>: the registry list in <c>packs.json</c>.</summary>
    private static Command CreateRegistry()
    {
        var command = new Command(
            "registry", "Show and change where Game Packs are downloaded from.")
        {
            CreateRegistryList(),
            CreateRegistryChange("add", adding: true),
            CreateRegistryChange("remove", adding: false),
        };

        return command;
    }

    private static Command CreateRegistryList()
    {
        return new Command("list", "List the registries XXSM will consult, in order.")
            .SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<IPackPreferencesStore>();
            var preferences = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(RegistryReport.From(preferences.Registries, changed: false));
            }

            if (preferences.Registries.Count == 0)
            {
                Console.Out.WriteLine(
                    $"No registries configured; using the built-in default:{Environment.NewLine}" +
                    $"  {AppInfo.DefaultRegistryUrl}");

                return 0;
            }

            foreach (var registry in preferences.Registries)
            {
                Console.Out.WriteLine(registry);
            }

            return 0;
        });
    }

    private static Command CreateRegistryChange(string name, bool adding)
    {
        var registry = CliOptions.Argument<string>("registry", "A URL, or a path to a folder or an index.json.");

        return new Command(
            name,
            adding
                ? "Add a registry. Later entries win on ties, so yours can shadow the default."
                : "Remove a registry.")
        {
            registry,
        }.SetServiceAction(async (parse, provider, cancellationToken) =>
        {
            var store = provider.GetRequiredService<IPackPreferencesStore>();
            var current = await store.ReadAsync(cancellationToken).ConfigureAwait(false);
            var value = parse.GetValue(registry)!;

            var registries = current.Registries.ToList();

            if (adding)
            {
                if (registries.Contains(value, StringComparer.OrdinalIgnoreCase))
                {
                    if (parse.GetValue(GlobalOptions.Json))
                    {
                        return CliJson.Write(RegistryReport.From(registries, changed: false));
                    }

                    Console.Out.WriteLine($"'{value}' is already configured.");
                    return 0;
                }

                registries.Add(value);
            }
            else if (registries.RemoveAll(
                         entry => string.Equals(entry, value, StringComparison.OrdinalIgnoreCase)) == 0)
            {
                throw new SettingsLoadException(
                    $"'{value}' is not one of the configured registries. " +
                    "Run 'xxsm config registry list' to see them.");
            }

            await store.WriteAsync(current with { Registries = registries }, cancellationToken)
                .ConfigureAwait(false);

            if (parse.GetValue(GlobalOptions.Json))
            {
                return CliJson.Write(RegistryReport.From(registries, changed: true));
            }

            Console.Out.WriteLine($"Saved to {PathDisplay.Show(store.PreferencesPath)}");
            return 0;
        });
    }
}
