using YATE.Core.Emulation.Basic;

namespace YATE.Basic;

/// <summary>
/// What the program keeps in memory: constants, strings, the DATA items, the work area of the runtime routines, and the
/// variables. The variables are symbol-table entries, as the interpreter's, so BASIC sees them after the program; with the
/// runtime's own state after them (array pointers, DIM and DEF flags, DEF parameters, the DATA pointer) they are copied from
/// a template at start-up and by RUN.
/// </summary>
internal sealed partial class CodeGenerator
{
    private const int DefaultStringLength = 18;

    private readonly Dictionary<string, Variable> _variables = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ArrayInfo> _arrays = new(StringComparer.Ordinal);
    private readonly List<DefFunction> _functions = new();

    /// <summary>The maximum length a string gets from <c>DIM A$*n</c>; -1 when n is not 0..254 (DIM then stops with Bad argument).</summary>
    private readonly Dictionary<string, int> _stringLengths = new(StringComparer.Ordinal);

    /// <summary>The flag of each string that DIM gives a length.</summary>
    private readonly Dictionary<string, string> _dimFlags = new(StringComparer.Ordinal);

    private readonly Dictionary<string, string> _constants = new(StringComparer.Ordinal);
    private readonly List<(string Label, byte[] Bytes)> _constantData = new();
    private readonly Dictionary<string, string> _stringLabels = new(StringComparer.Ordinal);
    private readonly List<(string Label, byte[] Bytes)> _strings = new();

    /// <summary>The DATA statements in program order: their line, label and items.</summary>
    private readonly List<(int Line, string Label, byte[] Items)> _data = new();

    public IReadOnlyCollection<Variable> Variables => _variables.Values;

    /// <summary>The arrays; each has a pointer, <see cref="ArrayInfo.SlotLabel"/>, that DIM sets.</summary>
    public IReadOnlyCollection<ArrayInfo> Arrays => _arrays.Values;

    // ----------------------------------------------------------------------------------------------------------------
    // Names
    // ----------------------------------------------------------------------------------------------------------------

    private void CollectNames(IReadOnlyList<BasicLine> lines)
    {
        IEnumerable<(BasicLine Line, Statement Statement)> statements = lines.SelectMany(line => line.Statements.Select(s => (line, s))).ToList();

        // DIM first: it fixes string lengths and the number of dimensions of arrays
        foreach ((BasicLine line, Statement statement) in statements)
        {
            CurrentLine = line;
            if (statement is DimStatement dim)
            {
                foreach (Declaration declaration in dim.Declarations)
                {
                    Declare(declaration);
                }
            }
            else if (statement is DefStatement def && !_functions.Contains(def.Function))
            {
                _functions.Add(def.Function);
            }
            else if (statement is DataStatement data)
            {
                _data.Add((line.Number, $"rt_data_{_data.Count}", DataItems(data.Text)));
            }
        }

        foreach ((BasicLine line, Statement statement) in statements)
        {
            CurrentLine = line;
            Collect(statement);
        }

        foreach (DefFunction function in _functions)
        {
            Visit(function.Body);
        }

        CurrentLine = null;
    }

    private void Declare(Declaration declaration)
    {
        if (declaration.Bounds.Count > 0)
        {
            if (!_arrays.TryGetValue(declaration.Name, out ArrayInfo? array))
            {
                array = new ArrayInfo(declaration.Name, $"rt_array_{_arrays.Count}", declaration.Bounds.Count);
                _arrays.Add(declaration.Name, array);
            }
            else if (array.Dimensions != declaration.Bounds.Count)
            {
                array.Dimensions = 0; // the ROM checks it when the program runs
            }

            return;
        }

        int length = declaration.Length is NumberLiteral { } literal
            ? Math.Truncate(literal.Value.ToDouble()) is >= 0 and <= 254 and var n ? (int)n : -1
            : throw new BasicCompileException($"The length of {declaration.Name} must be a number written in the program.", declaration.Offset);
        if (_stringLengths.TryGetValue(declaration.Name, out int earlier) && earlier != length)
        {
            throw new BasicCompileException($"{declaration.Name} gets two different lengths from DIM.", declaration.Offset);
        }

        _stringLengths[declaration.Name] = length;
        _dimFlags.TryAdd(declaration.Name, $"rt_dim_flag_{_dimFlags.Count}");
    }

    private void Collect(Statement statement)
    {
        switch (statement)
        {
            case LetStatement let:
                Visit(let.Target);
                Visit(let.Value);
                break;
            case PrintStatement print:
                foreach (PrintItem item in print.Items)
                {
                    Visit(item.Value);
                    Visit(item.Column);
                }

                break;
            case GraphicsStatement graphics:
                Visit(graphics.Mode);
                break;
            case PlotStatement plot:
                foreach (PlotStep step in plot.Steps)
                {
                    Visit(step.X);
                    Visit(step.Y);
                }

                break;
            case SetStatement set:
                set.Items.SelectMany(i => i.Values).ToList().ForEach(Visit);
                break;
            case SoundStatement sound:
                sound.Steps.ToList().ForEach(step => Visit(step.Value));
                break;
            case IfStatement test:
                Visit(test.Condition);
                break;
            case OnStatement on:
                Visit(on.Selector);
                break;
            case ForStatement loop:
                Visit(loop.Variable);
                Visit(loop.Start);
                Visit(loop.Limit);
                Visit(loop.Step);
                break;
            case NextStatement next:
                Visit(next.Variable);
                break;
            case DimStatement dim:
                foreach (Declaration declaration in dim.Declarations)
                {
                    declaration.Bounds.ToList().ForEach(Visit);
                    Visit(declaration.Length);
                }

                break;
            case ReadStatement read:
                read.Targets.ToList().ForEach(Visit);
                break;
            case InputStatement input:
                Visit(input.Channel);
                Visit(input.Prompt);
                input.Targets.ToList().ForEach(Visit);
                break;
            case GetStatement get:
                Visit(get.Channel);
                Visit(get.Target);
                break;
            case OpenStatement open:
                Visit(open.Channel);
                Visit(open.Name);
                break;
            case CloseStatement close:
                Visit(close.Channel);
                break;
            case PokeStatement poke:
                Visit(poke.Address);
                Visit(poke.Value);
                break;
            case OutStatement output:
                Visit(output.Port);
                Visit(output.Value);
                break;
            case ExtStatement ext:
                Visit(ext.Function);
                ext.Arguments.ToList().ForEach(Visit);
                break;
        }
    }

    private void Visit(Expression? expression)
    {
        switch (expression)
        {
            case VariableReference variable:
                Variable(variable);
                break;
            case ArrayElement element:
                element.Subscripts.ToList().ForEach(Visit);
                break;
            case Slice slice:
                Visit(slice.Text);
                Visit(slice.From);
                Visit(slice.To);
                break;
            case UnaryExpression unary:
                Visit(unary.Operand);
                break;
            case BinaryExpression binary:
                Visit(binary.Left);
                Visit(binary.Right);
                break;
            case FunctionCall call:
                call.Arguments.ToList().ForEach(Visit);
                break;
            case VarPtr pointer:
                Variable(pointer.Variable);
                break;
            case FnCall call:
                Visit(call.Argument);
                break;
        }
    }

    private Variable Variable(VariableReference reference)
    {
        if (!_variables.TryGetValue(reference.Name, out Variable? variable))
        {
            int length = reference.Type == ValueType.Number ? 0
                : _stringLengths.TryGetValue(reference.Name, out int dimmed) && dimmed >= 0 ? dimmed : DefaultStringLength;
            variable = new Variable(reference.Name, reference.Bytes, reference.Type, length, _variables.Count);
            _variables.Add(reference.Name, variable);
        }

        return variable;
    }

    private static string ParameterLabel(DefFunction function) => $"rt_parameter_{function.Index}";

    /// <summary>The items of a DATA statement, up to an unquoted <c>!</c>, as READ reads them.</summary>
    private static byte[] DataItems(byte[] text)
    {
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == (byte)'"')
            {
                quoted = !quoted;
            }
            else if (text[i] == (byte)'!' && !quoted)
            {
                return text[..i];
            }
        }

        return text;
    }

    /// <summary>Where RESTORE n starts: the first DATA statement at line n or after it.</summary>
    private string DataLabelFrom(int? line)
    {
        _usesData = true;
        foreach ((int number, string label, _) in _data)
        {
            if (line is null || number >= line)
            {
                return label;
            }
        }

        return "rt_data_end";
    }

    private bool _usesData;

    private string Constant(TvcBasicNumber value)
    {
        byte[] bytes = value.ToConstant();
        string key = Convert.ToHexString(bytes);
        if (!_constants.TryGetValue(key, out string? label))
        {
            label = $"rt_constant_{_constants.Count}";
            _constants.Add(key, label);
            _constantData.Add((label, bytes));
        }

        return label;
    }

    /// <summary>A string, kept as its length and characters.</summary>
    private string String(byte[] bytes)
    {
        string key = Convert.ToHexString(bytes);
        if (!_stringLabels.TryGetValue(key, out string? label))
        {
            label = $"rt_string_{_strings.Count}";
            _stringLabels.Add(key, label);
            _strings.Add((label, bytes));
        }

        return label;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Data
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The work area of the runtime routines: words, then bytes.</summary>
    private static readonly string[] WorkWords =
    [
        "rt_w_base", "rt_w_return", "rt_w_variable", "rt_w_pointer", "rt_w_frame", "rt_w_array", "rt_w_offset", "rt_w_multiplier",
        "rt_w_size", "rt_w_total_size", "rt_w_elements", "rt_w_input", "rt_w_source", "rt_w_temp", "rt_w_island_sp", "rt_w_island_usr", "rt_w_isp",
    ];

    private static readonly string[] WorkBytes =
    [
        "rt_w_lb", "rt_w_la", "rt_w_total", "rt_w_count", "rt_w_m", "rt_w_n", "rt_w_t", "rt_w_tail", "rt_w_max", "rt_w_dimensions",
    ];

    private void Data(IReadOnlyList<BasicLine> lines)
    {
        _code.Label("rt_rom_signature");
        _code.Db(Rom12.VersionCheckBytes);
        _code.Label("rt_wrong_rom_text");
        _code.Db(WrongRomText);

        if (_options.TrackLines)
        {
            _code.Comment("the BASIC lines as in memory, for errors and STOP");
            foreach (BasicLine line in lines)
            {
                _code.Label($"rt_text_{line.Number}");
                _code.Db(line.Text);
            }
        }

        foreach ((string label, byte[] bytes) in _constantData)
        {
            _code.Label(label);
            _code.Db(bytes, TvcBasicNumber.FromConstant(bytes).ToString());
        }

        foreach ((string label, byte[] bytes) in _strings)
        {
            _code.Label(label);
            _code.Db([(byte)bytes.Length, .. bytes]);
        }

        if (_usesData || _routines.Contains("rt_read_item"))
        {
            _usesData = true;
            _code.Comment("the DATA items: each statement ends with FFh, the last with 00h");
            _code.Label("rt_data");
            foreach ((int _, string label, byte[] items) in _data)
            {
                _code.Label(label);
                _code.Db([.. items, 0xff]);
            }

            _code.Label("rt_data_end");
            _code.Db([0]);
        }

        _code.Comment("the work area of the runtime routines");
        foreach (string word in WorkWords)
        {
            _code.Label(word);
            _code.Dw(0);
        }

        foreach (string name in WorkBytes)
        {
            _code.Label(name);
            _code.Db([0]);
        }

        int dimensions = Math.Max(1, _arrays.Values.Select(a => Math.Max(a.Dimensions, 1)).DefaultIfEmpty(1).Max());
        int mostDimensions = Math.Max(dimensions, lines.SelectMany(l => l.Statements).OfType<DimStatement>()
            .SelectMany(d => d.Declarations).Select(d => d.Bounds.Count).DefaultIfEmpty(1).Max());
        LoopSlots();
        _code.Label("rt_w_sizes");
        _code.Db(new byte[2 * mostDimensions]);

        Template();
    }

    /// <summary>The variables and the runtime state as at start-up; RUN copies it to where they live, just after it.</summary>
    private void Template()
    {
        var fields = new List<(string Label, byte[] Bytes, string? Word)>();
        foreach (ArrayInfo array in _arrays.Values)
        {
            fields.Add((array.SlotLabel, [0, 0], null));
        }

        foreach (string flag in _dimFlags.Values)
        {
            fields.Add((flag, [0], null));
        }

        foreach (DefFunction function in _functions)
        {
            fields.Add(($"rt_def_flag_{function.Index}", [0], null));
            if (function.Parameter is { } parameter)
            {
                fields.Add((ParameterLabel(function), parameter.Type == ValueType.String
                    ? [DefaultStringLength, 0, .. new byte[DefaultStringLength]]
                    : new byte[6], null));
            }
        }

        if (_usesData)
        {
            fields.Add(("rt_data_pointer", [0, 0], "rt_data"));
        }

        int variablesSize = _variables.Values.Sum(v => v.EntrySize);
        int size = variablesSize + fields.Sum(f => f.Bytes.Length);
        int template = _code.Address;
        int live = template + size;
        _code.Comment("the variables and the runtime's state as they are at start-up");
        _code.Label("rt_template");
        int link = Rom12.FirstVariableLink;
        int address = live;
        foreach (Variable variable in _variables.Values)
        {
            byte[] data = variable.Type == ValueType.String
                ? [(byte)variable.MaxLength, 0, .. new byte[variable.MaxLength]]
                : new byte[6];
            byte[] entry = [(byte)link, (byte)(link >> 8), (byte)variable.Bytes.Length, .. variable.Bytes,
                variable.Type == ValueType.String ? (byte)0x80 : (byte)0x82, .. data];
            _code.Db(entry, variable.Name);
            variable.EntryAddress = address;
            link = address;
            address += entry.Length;
        }

        foreach ((string label, byte[] bytes, string? word) in fields)
        {
            _code.Label(label, address);
            if (word is not null)
            {
                _code.Dw(word);
            }
            else
            {
                _code.Db(bytes, label);
            }

            address += bytes.Length;
        }

        _code.Label("rt_template_size", size);
        _code.Label("rt_chain", _variables.Count > 0 ? _variables.Values.Last().EntryAddress : Rom12.FirstVariableLink);
        _code.Label(EndOfImageLabel, live + size);
        _code.Label("rt_variables", live);
        foreach (Variable variable in _variables.Values)
        {
            _code.Label(variable.EntryLabel, variable.EntryAddress);
            _code.Label(variable.DataLabel, variable.DataAddress);
        }

        MemoryEnd = live + size;
    }
}

/// <summary>A variable of the compiled program, laid out as a symbol-table entry.</summary>
internal sealed class Variable(string name, byte[] bytes, ValueType type, int maxLength, int index)
{
    public string Name { get; } = name;

    /// <summary>The name as the symbol table keeps it.</summary>
    public byte[] Bytes { get; } = bytes;

    public ValueType Type { get; } = type;

    /// <summary>A string's maximum length.</summary>
    public int MaxLength { get; } = maxLength;

    public string EntryLabel { get; } = $"rt_variable_{index}";

    public string DataLabel { get; } = $"rt_variable_{index}_data";

    /// <summary>The data: 6 bytes for a number; maximum length, length and characters for a string.</summary>
    public int DataSize => Type == ValueType.String ? MaxLength + 2 : 6;

    /// <summary>Link, name length, name, type, data.</summary>
    public int EntrySize => 2 + 1 + Bytes.Length + 1 + DataSize;

    public int EntryAddress { get; set; }

    public int DataAddress => EntryAddress + EntrySize - DataSize;
}

/// <summary>An array: DIM makes it at TOP when the program runs; its pointer is 0 until then.</summary>
internal sealed class ArrayInfo(string name, string slotLabel, int dimensions)
{
    public string Name { get; } = name;

    public string SlotLabel { get; } = slotLabel;

    /// <summary>The number of dimensions from DIM, or 0 when two DIMs differ.</summary>
    public int Dimensions { get; set; } = dimensions;

    public bool IsString => Name.EndsWith('$');
}
