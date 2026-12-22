using System.Text.Json;
using System.Text.Json.Serialization;
using YATE.Core.Emulation.Basic;
using YATE.Ide.Contracts;

namespace YATE.Basic;

/// <summary>A variable of a compiled BASIC program.</summary>
/// <param name="Name">As in BASIC: <c>A</c>, <c>N$</c>; an array without parentheses.</param>
/// <param name="Address">
/// For a number, its 6 bytes; for a string, its maximum length byte, then the length and the characters; for an array,
/// the pointer that <c>DIM</c> sets (0 before it), see <see cref="TvcBasicVariables.ReadCompiledArray"/>.
/// </param>
public sealed record BasicVariableInfo(string Name, TvcBasicVariableKind Kind, int Address, int MaxLength = 0)
{
    [JsonIgnore]
    public bool IsArray => Kind is TvcBasicVariableKind.NumberArray or TvcBasicVariableKind.StringArray;

    /// <summary>The name in the symbol table: <c>T()</c> for an array.</summary>
    [JsonIgnore]
    public string SymbolName => IsArray ? Name + "()" : Name;
}

/// <summary>Where the code of a BASIC line starts.</summary>
/// <param name="SourceLine">The line of the <c>.bas</c> file, or the BASIC line number for text without a file.</param>
public sealed record BasicLineInfo(int Number, int SourceLine, int Address);

/// <summary>
/// Source lines and symbols of a compiled BASIC program: each BASIC line maps to its first instruction, so breakpoints on
/// lines of the <c>.bas</c> file and stepping by line work through the debugger (BASIC_COMPILER_PLAN.md, section 8).
/// It is saved next to the output as <c>name.debug.json</c> (<see cref="Save"/>), so a program loaded from its
/// <c>.cas</c> can be debugged without the project.
/// </summary>
public sealed class BasicDebugInfo : IDebugInfo
{
    /// <summary>The ending of the saved file, after the program's name.</summary>
    public const string FileEnding = ".debug.json";

    private const string FormatName = "yate-basic-debug";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly BasicLineInfo[] _lines;
    private readonly int[] _starts;
    private readonly Dictionary<int, int> _addressOfSourceLine = new();
    private readonly Dictionary<string, int> _symbols = new(StringComparer.Ordinal);
    private readonly Dictionary<string, BasicVariableInfo> _variablesBySymbol = new(StringComparer.Ordinal);

    internal BasicDebugInfo(string? file, CodeGenerator generator)
        : this(
            file,
            generator.LineAddresses.Select(pair => new BasicLineInfo(
                pair.Line.Number, pair.Line.SourceLine > 0 ? pair.Line.SourceLine : pair.Line.Number, pair.Address)),
            generator.StatementsEnd,
            generator.Code.Labels.Where(pair => IsRoutineOrLine(pair.Key)),
            generator.Variables.Select(variable => new BasicVariableInfo(
                    variable.Name,
                    variable.Type == ValueType.String ? TvcBasicVariableKind.String : TvcBasicVariableKind.Number,
                    variable.DataAddress,
                    variable.Type == ValueType.String ? variable.MaxLength : 0))
                .Concat(generator.Arrays.Select(array => new BasicVariableInfo(
                    array.Name,
                    array.IsString ? TvcBasicVariableKind.StringArray : TvcBasicVariableKind.NumberArray,
                    generator.Code.Labels[array.SlotLabel]))))
    {
    }

    private BasicDebugInfo(
        string? file,
        IEnumerable<BasicLineInfo> lines,
        int statementsEnd,
        IEnumerable<KeyValuePair<string, int>> labels,
        IEnumerable<BasicVariableInfo> variables)
    {
        File = file;
        _lines = lines.OrderBy(line => line.Address).ToArray();
        _starts = _lines.Select(line => line.Address).ToArray();
        StatementsEnd = statementsEnd;
        foreach (BasicLineInfo line in _lines)
        {
            _addressOfSourceLine.TryAdd(line.SourceLine, line.Address);
        }

        foreach ((string label, int address) in labels)
        {
            _symbols[label] = address;
        }

        Variables = variables.ToArray();
        foreach (BasicVariableInfo variable in Variables)
        {
            _symbols[variable.SymbolName] = variable.Address;
            _variablesBySymbol[variable.SymbolName] = variable;
        }
    }

    /// <summary>The <c>.bas</c> file, or null for text without a file; then the lines are BASIC line numbers.</summary>
    public string? File { get; }

    /// <summary>The BASIC lines, in program order.</summary>
    public IReadOnlyList<BasicLineInfo> Lines => _lines;

    /// <summary>The BASIC line numbers, in program order.</summary>
    public IReadOnlyList<int> LineNumbers => _lines.Select(line => line.Number).ToArray();

    /// <summary>The first address after the code of the statements.</summary>
    public int StatementsEnd { get; }

    /// <summary>
    /// Variables by BASIC name (<c>A</c>, <c>NAME$</c>, arrays as <c>T()</c>), BASIC lines as <c>L100</c> and the runtime
    /// routines as <c>rt_…</c>.
    /// </summary>
    public IReadOnlyDictionary<string, int> Symbols => _symbols;

    /// <summary>The variables and arrays of the program.</summary>
    public IReadOnlyList<BasicVariableInfo> Variables { get; }

    public bool IsLabel(string symbol) => !_variablesBySymbol.ContainsKey(symbol);

    public string DescribeSymbol(string symbol) => _variablesBySymbol.TryGetValue(symbol, out BasicVariableInfo? variable)
        ? variable.Kind switch
        {
            TvcBasicVariableKind.Number => "BASIC number variable (6 bytes)",
            TvcBasicVariableKind.String => $"BASIC string variable: maximum length ({variable.MaxLength}), length, characters",
            TvcBasicVariableKind.NumberArray => "BASIC number array: pointer set by DIM",
            _ => "BASIC string array: pointer set by DIM",
        }
        : symbol.StartsWith('L') && int.TryParse(symbol.AsSpan(1), out int number) ? $"BASIC line {number}"
        : symbol.StartsWith("rt_", StringComparison.Ordinal) ? "BASIC runtime"
        : string.Empty;

    /// <summary>The BASIC line whose code holds <paramref name="address"/>.</summary>
    public BasicLineInfo? FindLine(int address)
    {
        if (_starts.Length == 0 || address < _starts[0] || address >= StatementsEnd)
        {
            return null;
        }

        int index = Array.BinarySearch(_starts, address);
        return _lines[index < 0 ? ~index - 1 : index];
    }

    public bool TryGetLocation(int address, out string file, out int line)
    {
        file = File ?? string.Empty;
        line = 0;
        if (File is null || FindLine(address) is not { } found)
        {
            return false;
        }

        line = found.SourceLine;
        return true;
    }

    public bool TryGetAddress(string file, int line, out int address)
    {
        address = 0;
        return File is not null && SamePath(file, File) && _addressOfSourceLine.TryGetValue(line, out address);
    }

    /// <summary>
    /// The variables in memory are those of this program: it has started and has not ended, and no other program, such as
    /// an interpreted one, has taken its place since.
    /// </summary>
    public bool OwnsVariables(Func<ushort, byte> peek) => OwnsVariables(peek, TvcBasicVariables.Read(peek));

    private bool OwnsVariables(Func<ushort, byte> peek, IReadOnlyList<TvcBasicVariable> chain)
    {
        // The compiled program puts its numbers and strings into the chain where it was compiled to have them
        BasicVariableInfo[] own = Variables.Where(v => !v.IsArray).ToArray();
        int top = peek(TvcBasicVariables.TopAddress) | peek(TvcBasicVariables.TopAddress + 1) << 8;

        return top >= StatementsEnd && chain.Count == own.Length &&
            own.All(v => TvcBasicVariables.Find(chain, v.Name)?.DataAddress == v.Address);
    }

    /// <summary>
    /// The variables as they are now: the program's chain (numbers and strings, as the interpreter keeps them) and its
    /// arrays that <c>DIM</c> has made. If they are not this program's (<see cref="OwnsVariables(Func{ushort, byte})"/>),
    /// those of the interpreter.
    /// </summary>
    public IReadOnlyList<TvcBasicVariable> ReadVariables(Func<ushort, byte> peek)
    {
        var variables = new List<TvcBasicVariable>(TvcBasicVariables.Read(peek));
        if (!OwnsVariables(peek, variables))
        {
            return variables;
        }

        foreach (BasicVariableInfo array in Variables.Where(v => v.IsArray))
        {
            if (TvcBasicVariables.ReadCompiledArray(peek, array.Name, (ushort)array.Address) is { } read)
            {
                variables.Add(read);
            }
        }

        return variables;
    }

    /// <summary>Writes the debug information as JSON; the <c>.bas</c> file is kept relative to the folder of <paramref name="path"/>.</summary>
    public void Save(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        var saved = new SavedDebugInfo
        {
            Format = FormatName,
            File = File is null ? null : Path.GetRelativePath(folder, File).Replace('\\', '/'),
            StatementsEnd = StatementsEnd,
            Lines = _lines,
            Variables = Variables,
            Labels = _symbols.Where(pair => !_variablesBySymbol.ContainsKey(pair.Key))
                .OrderBy(pair => pair.Value).ThenBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value),
        };
        System.IO.File.WriteAllText(path, JsonSerializer.Serialize(saved, JsonOptions));
    }

    /// <summary>True if <paramref name="text"/> is a file written by <see cref="Save"/>.</summary>
    public static bool IsSavedFile(string text) => text.TrimStart().StartsWith('{') && text.Contains($"\"{FormatName}\"", StringComparison.Ordinal);

    /// <summary>Reads a file written by <see cref="Save"/>.</summary>
    /// <exception cref="FormatException">It is not one.</exception>
    public static BasicDebugInfo Load(string path)
    {
        SavedDebugInfo? saved;
        try
        {
            saved = JsonSerializer.Deserialize<SavedDebugInfo>(System.IO.File.ReadAllText(path), JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new FormatException($"{Path.GetFileName(path)} is not a debug file of the BASIC compiler: {ex.Message}");
        }

        if (saved?.Format != FormatName)
        {
            throw new FormatException($"{Path.GetFileName(path)} is not a debug file of the BASIC compiler.");
        }

        string folder = Path.GetDirectoryName(Path.GetFullPath(path)) ?? string.Empty;
        return new BasicDebugInfo(
            saved.File is null ? null : Path.GetFullPath(Path.Combine(folder, saved.File)),
            saved.Lines ?? [],
            saved.StatementsEnd,
            saved.Labels ?? new Dictionary<string, int>(),
            saved.Variables ?? []);
    }

    private static bool IsRoutineOrLine(string label) =>
        label.StartsWith("rt_", StringComparison.Ordinal) && !label.StartsWith("rt_variable_", StringComparison.Ordinal) ||
        label.StartsWith('L');

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private sealed class SavedDebugInfo
    {
        public string? Format { get; init; }

        public string? File { get; init; }

        public int StatementsEnd { get; init; }

        public IReadOnlyList<BasicLineInfo>? Lines { get; init; }

        public IReadOnlyList<BasicVariableInfo>? Variables { get; init; }

        public Dictionary<string, int>? Labels { get; init; }
    }
}
