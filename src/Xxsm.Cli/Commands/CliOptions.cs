namespace Xxsm.Cli.Commands;

/// <summary>Creates named CLI inputs with their help text and parsing settings.</summary>
internal static class CliOptions
{
    /// <summary>Creates an option, optionally required or accepting several values per occurrence.</summary>
    public static Option<T> Option<T>(string name, string description, bool required = false, bool multiple = false) =>
        new(name)
        {
            Description = description,
            Required = required,
            AllowMultipleArgumentsPerToken = multiple,
        };

    /// <summary>Creates a positional argument, retaining its inferred arity unless one is given.</summary>
    public static Argument<T> Argument<T>(string name, string description, ArgumentArity? arity = null)
    {
        var argument = new Argument<T>(name) { Description = description };
        if (arity is { } value)
        {
            argument.Arity = value;
        }

        return argument;
    }
}
