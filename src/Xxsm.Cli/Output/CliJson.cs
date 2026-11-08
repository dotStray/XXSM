using System.Text.Json;

namespace Xxsm.Cli.Output;

/// <summary>Serialisation for <c>--json</c> output, source-generated so it is trimming-safe.</summary>
internal static class CliJson
{
    /// <summary>Serialises a value using the CLI's source-generated context.</summary>
    /// <typeparam name="T">The payload type. Must be declared on <see cref="CliJsonContext"/>.</typeparam>
    public static string Serialize<T>(T value) where T : notnull =>
        JsonSerializer.Serialize(value, typeof(T), CliJsonContext.Default);

    /// <summary>Writes a value to standard output as JSON and returns the exit code given.</summary>
    /// <typeparam name="T">The payload type. Must be declared on <see cref="CliJsonContext"/>.</typeparam>
    public static int Write<T>(T value, int exitCode = 0) where T : notnull
    {
        Console.Out.WriteLine(Serialize(value));
        return exitCode;
    }
}
