using YATE.Ide.Contracts;

namespace YATE.Basic;

/// <summary>
/// Source lines and symbols of a compiled BASIC program: each BASIC line maps to its first instruction, so breakpoints on
/// lines of the <c>.bas</c> file and stepping by line work through the debugger (BASIC_COMPILER_PLAN.md, section 8).
/// </summary>
public sealed class BasicDebugInfo : IDebugInfo
{
    private readonly int[] _starts;
    private readonly int[] _sourceLines;
    private readonly int _statementsEnd;
    private readonly Dictionary<int, int> _addressOfSourceLine = new();
    private readonly Dictionary<string, int> _symbols = new(StringComparer.Ordinal);
    private readonly HashSet<string> _variables = new(StringComparer.Ordinal);

    internal BasicDebugInfo(string? file, CodeGenerator generator)
    {
        File = file;
        _starts = generator.LineAddresses.Select(pair => pair.Address).ToArray();
        _sourceLines = generator.LineAddresses.Select(pair => pair.Line.SourceLine > 0 ? pair.Line.SourceLine : pair.Line.Number).ToArray();
        _statementsEnd = generator.StatementsEnd;
        LineNumbers = generator.LineAddresses.Select(pair => pair.Line.Number).ToArray();
        for (int i = 0; i < _starts.Length; i++)
        {
            _addressOfSourceLine.TryAdd(_sourceLines[i], _starts[i]);
        }

        foreach ((string label, int address) in generator.Code.Labels)
        {
            if (label.StartsWith("rt_", StringComparison.Ordinal) && !label.StartsWith("rt_variable_", StringComparison.Ordinal) ||
                label.StartsWith('L'))
            {
                _symbols[label] = address;
            }
        }

        foreach (Variable variable in generator.Variables)
        {
            _symbols[variable.Name] = variable.DataAddress;
            _variables.Add(variable.Name);
        }
    }

    /// <summary>The <c>.bas</c> file, or null for text without a file; then the lines are BASIC line numbers.</summary>
    public string? File { get; }

    /// <summary>The BASIC line numbers, in program order.</summary>
    public IReadOnlyList<int> LineNumbers { get; }

    public IReadOnlyDictionary<string, int> Symbols => _symbols;

    /// <summary>The compiled variables by BASIC name, with the address of their 6 data bytes.</summary>
    public IEnumerable<KeyValuePair<string, int>> Variables => _symbols.Where(pair => _variables.Contains(pair.Key));

    public bool IsLabel(string symbol) => !_variables.Contains(symbol);

    public bool TryGetLocation(int address, out string file, out int line)
    {
        file = File ?? string.Empty;
        line = 0;
        if (File is null || _starts.Length == 0 || address < _starts[0] || address >= _statementsEnd)
        {
            return false;
        }

        int index = Array.BinarySearch(_starts, address);
        if (index < 0)
        {
            index = ~index - 1;
        }

        line = _sourceLines[index];
        return true;
    }

    public bool TryGetAddress(string file, int line, out int address)
    {
        address = 0;
        return File is not null && SamePath(file, File) && _addressOfSourceLine.TryGetValue(line, out address);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
