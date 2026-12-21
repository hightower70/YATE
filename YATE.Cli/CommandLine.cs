namespace YATE.Cli;

/// <summary>Wrong use of the program; the message is for the user.</summary>
internal sealed class UsageException(string message) : Exception(message);

/// <summary>Arguments of the form <c>file --name value --flag</c>.</summary>
internal sealed class CommandLine
{
    private readonly List<(string Name, string? Value)> _options = new();

    /// <param name="valueOptions">Names of the options that take a value.</param>
    /// <param name="flags">Names of the options that do not.</param>
    public CommandLine(IReadOnlyList<string> arguments, string[] valueOptions, string[] flags)
    {
        for (int i = 0; i < arguments.Count; i++)
        {
            string argument = arguments[i];
            if (!argument.StartsWith("--", StringComparison.Ordinal))
            {
                if (File is not null)
                {
                    throw new UsageException($"Unexpected argument '{argument}'.");
                }

                File = argument;
            }
            else if (flags.Contains(argument))
            {
                _options.Add((argument, null));
            }
            else if (valueOptions.Contains(argument))
            {
                if (++i == arguments.Count)
                {
                    throw new UsageException($"{argument} needs a value.");
                }

                _options.Add((argument, arguments[i]));
            }
            else
            {
                throw new UsageException($"Unknown option '{argument}'.");
            }
        }
    }

    public string? File { get; }

    public string RequiredFile => File ?? throw new UsageException("The file is missing.");

    public bool Has(string name) => _options.Exists(option => option.Name == name);

    /// <summary>The last value, so a later option replaces an earlier one.</summary>
    public string? Get(string name) => _options.LastOrDefault(option => option.Name == name).Value;

    public IReadOnlyList<string> GetAll(string name) =>
        _options.Where(option => option.Name == name).Select(option => option.Value!).ToArray();

    public int GetNumber(string name, int defaultValue) =>
        Get(name) is not { } text ? defaultValue
        : int.TryParse(text, out int value) && value >= 0 ? value
        : throw new UsageException($"{name} needs a whole number.");
}
