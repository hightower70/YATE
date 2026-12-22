using YATE.Core.Emulation.Basic;

namespace YATE.Basic;

internal enum ValueType
{
    Number,
    String,
}

internal abstract record Expression(int Offset)
{
    public abstract ValueType Type { get; }
}

internal sealed record NumberLiteral(TvcBasicNumber Value, int Offset) : Expression(Offset)
{
    public override ValueType Type => ValueType.Number;
}

internal sealed record StringLiteral(byte[] Bytes, int Offset) : Expression(Offset)
{
    public override ValueType Type => ValueType.String;
}

/// <summary>Something that has an address: a variable, an array element or a DEF FN parameter.</summary>
internal abstract record Target(string Name, byte[] Bytes, int Offset) : Expression(Offset)
{
    public override ValueType Type => Name.EndsWith('$') ? ValueType.String : ValueType.Number;
}

/// <param name="Name">The name in capitals, with keywords spelt out, such as <c>LONGNAME</c>.</param>
/// <param name="Bytes">The name as the ROM keeps it in the symbol table (with keyword tokens).</param>
internal sealed record VariableReference(string Name, byte[] Bytes, int Offset) : Target(Name, Bytes, Offset);

internal sealed record ArrayElement(string Name, byte[] Bytes, IReadOnlyList<Expression> Subscripts, int Offset)
    : Target(Name, Bytes, Offset);

/// <summary>The parameter of a DEF FN function, inside its body.</summary>
internal sealed record ParameterReference(DefFunction Function, int Offset) : Target(Function.Parameter!.Name, Function.Parameter.Bytes, Offset);

/// <summary><c>s(m:n)</c>, <c>s(m:)</c>, <c>s(:n)</c> or <c>s(m)</c> of a string.</summary>
/// <param name="From">Null when left out: from the first character.</param>
/// <param name="To">Null when left out: to the end; for <c>s(m)</c> the same as <paramref name="From"/>.</param>
internal sealed record Slice(Expression Text, Expression? From, Expression? To, bool Single, int Offset) : Expression(Offset)
{
    public override ValueType Type => ValueType.String;
}

internal sealed record UnaryExpression(byte Operator, Expression Operand, int Offset) : Expression(Offset)
{
    public override ValueType Type => ValueType.Number;
}

internal sealed record BinaryExpression(byte Operator, Expression Left, Expression Right, int Offset) : Expression(Offset)
{
    public override ValueType Type => Operator == Tok.Ampersand ? ValueType.String : ValueType.Number;

    public bool IsRelation => Operator is Tok.Equal or Tok.NotEqual or Tok.Less or Tok.Greater or Tok.LessEqual or Tok.GreaterEqual;
}

internal sealed record FunctionCall(BuiltInFunction Function, IReadOnlyList<Expression> Arguments, int Offset) : Expression(Offset)
{
    public override ValueType Type => Function.Result;
}

/// <summary><c>VARPTR(name)</c>: the address of a variable's data, known when compiling.</summary>
internal sealed record VarPtr(VariableReference Variable, int Offset) : Expression(Offset)
{
    public override ValueType Type => ValueType.Number;
}

internal sealed record FnCall(DefFunction Function, Expression? Argument, int Offset) : Expression(Offset)
{
    public override ValueType Type => Function.Name.EndsWith('$') ? ValueType.String : ValueType.Number;
}

/// <summary>A function made with DEF.</summary>
internal sealed class DefFunction(string name, byte[] bytes, VariableReference? parameter)
{
    public string Name { get; } = name;

    public byte[] Bytes { get; } = bytes;

    public VariableReference? Parameter { get; } = parameter;

    public Expression? Body { get; set; }

    /// <summary>The line of the DEF.</summary>
    public int Line { get; set; }

    public int Index { get; set; }
}

internal enum FunctionKind
{
    /// <summary>The ROM routine takes its arguments from the BASIC stack and leaves the result there.</summary>
    Rom,

    /// <summary>The code generator writes it.</summary>
    Special,
}

/// <summary>A built-in function (BASIC_COMPILER_PLAN.md, section 6, "Built-in functions").</summary>
/// <param name="Entry">For <see cref="FunctionKind.Rom"/>: where the compiled code calls it, just after the function's own argument parsing.</param>
internal sealed record BuiltInFunction(string Name, ValueType Result, ValueType[] Parameters, FunctionKind Kind, int Entry)
{
    private static readonly ValueType N = ValueType.Number;
    private static readonly ValueType S = ValueType.String;

    public static readonly IReadOnlyDictionary<string, BuiltInFunction> All = new BuiltInFunction[]
    {
        new("ABS", N, [N], FunctionKind.Rom, 0xeaec), new("ATN", N, [N], FunctionKind.Rom, 0xeaf7),
        new("COS", N, [N], FunctionKind.Rom, 0xeba7), new("EXP", N, [N], FunctionKind.Rom, 0xebb8),
        new("INT", N, [N], FunctionKind.Rom, 0xecaf), new("LOG", N, [N], FunctionKind.Rom, 0xed21),
        new("PEEK", N, [N], FunctionKind.Rom, 0xedc9), new("SGN", N, [N], FunctionKind.Rom, 0xee3e),
        new("SIN", N, [N], FunctionKind.Rom, 0xee5e), new("SQR", N, [N], FunctionKind.Rom, 0xeeca),
        new("TAN", N, [N], FunctionKind.Rom, 0xeffb), new("PI", N, [], FunctionKind.Rom, 0xede3),
        new("IN", N, [N], FunctionKind.Rom, 0xec74), new("IO", N, [N], FunctionKind.Rom, 0xecee),
        new("CHR$", S, [N], FunctionKind.Rom, 0xeb8b), new("STR$", S, [N], FunctionKind.Rom, 0xef97),
        new("LEN", N, [S], FunctionKind.Rom, 0xed0a), new("VAL", N, [S], FunctionKind.Rom, 0xf040),
        new("ORD", N, [S], FunctionKind.Rom, 0xedaf), new("INKEY$", S, [], FunctionKind.Rom, 0xec8c),
        new("VERNUM", N, [], FunctionKind.Rom, 0xf09e), new("FREE", N, [], FunctionKind.Rom, 0xec4c),
        new("RND", N, [], FunctionKind.Special, 0), new("USR", N, [N], FunctionKind.Special, 0),
        new("STRING$", S, [N, N], FunctionKind.Special, 0),
    }.ToDictionary(f => f.Name, StringComparer.Ordinal);
}

internal abstract record Statement(int Offset);

/// <param name="Target">A variable, an array element, or a <see cref="Slice"/> of one (slice assignment).</param>
internal sealed record LetStatement(Expression Target, Expression Value, int Offset) : Statement(Offset);

internal enum PrintSeparator
{
    None,
    Semicolon,
    Comma,
}

internal enum PrintPlace
{
    /// <summary>A value to print, or a separator alone.</summary>
    None,

    /// <summary><c>AT row,column</c>: <see cref="PrintItem.Value"/> is the row.</summary>
    At,

    /// <summary><c>TAB(column)</c>: <see cref="PrintItem.Value"/> is the column.</summary>
    Tab,

    /// <summary><c>#n</c> before the items: <see cref="PrintItem.Value"/> is n; the device class becomes 16·(n AND 7).</summary>
    Channel,

    /// <summary><c>USING format</c> before the items: <see cref="PrintItem.Value"/> is the format string.</summary>
    Using,
}

/// <param name="Value">Null for a separator alone.</param>
/// <param name="Column">The column of <c>AT</c>.</param>
internal sealed record PrintItem(Expression? Value, PrintSeparator Separator, PrintPlace Place = PrintPlace.None, Expression? Column = null);

/// <param name="Printer">LPRINT: to the printer, where AT and TAB do nothing.</param>
internal sealed record PrintStatement(IReadOnlyList<PrintItem> Items, int Offset, bool Printer = false) : Statement(Offset);

internal sealed record ClsStatement(int Offset) : Statement(Offset);

internal sealed record GraphicsStatement(Expression Mode, int Offset) : Statement(Offset);

internal enum PlotAction
{
    /// <summary>BABS to X, Y, with the pen as it is.</summary>
    Move,

    /// <summary>BON: the pen down.</summary>
    PenDown,

    /// <summary>BOFF: the pen up.</summary>
    PenUp,

    /// <summary>FILL from the pen's place.</summary>
    Paint,
}

internal sealed record PlotStep(PlotAction Action, Expression? X = null, Expression? Y = null);

/// <param name="Steps">The system calls in the order the ROM's PLOT makes them.</param>
internal sealed record PlotStatement(IReadOnlyList<PlotStep> Steps, int Offset) : Statement(Offset);

/// <param name="Token">The token after SET: MODE, STYLE, INK, PAPER, DELAY, RATE, BORDER, CHARACTER or PALETTE.</param>
/// <param name="Values">One value; for CHARACTER the code then the bytes, for PALETTE the bytes.</param>
internal sealed record SetItem(byte Token, IReadOnlyList<Expression> Values, int Offset);

internal sealed record SetStatement(IReadOnlyList<SetItem> Items, int Offset) : Statement(Offset);

internal enum SoundAction
{
    /// <summary>PITCH, DURATION or VOLUME: <see cref="SoundStep.Value"/> into its place.</summary>
    Set,

    /// <summary>TONE_SET with the values so far.</summary>
    Tone,

    /// <summary>The sound interrupt allowed again (a <c>;</c> without a tone).</summary>
    Allow,
}

internal sealed record SoundStep(SoundAction Action, byte Token = 0, Expression? Value = null);

internal sealed record SoundStatement(IReadOnlyList<SoundStep> Steps, int Offset) : Statement(Offset);

internal sealed record GotoStatement(int Line, int Offset) : Statement(Offset);

internal sealed record GosubStatement(int Line, int Offset) : Statement(Offset);

internal sealed record ReturnStatement(int Offset) : Statement(Offset);

internal sealed record OnStatement(Expression Selector, bool Gosub, IReadOnlyList<int> Lines, int Offset) : Statement(Offset);

/// <summary>
/// <c>IF … THEN</c>. The statements after THEN follow in the line's flat statement list; when the condition is false the
/// program goes on after the next ELSE of the line, or on the next line (the ROM looks for the first ELSE at the start of a
/// statement, whatever IF it belongs to).
/// </summary>
/// <param name="ThenLine">The line of <c>THEN n</c>, or null when statements follow THEN.</param>
internal sealed record IfStatement(Expression Condition, int? ThenLine, int Offset) : Statement(Offset);

/// <summary>ELSE reached by running the statements before it: the rest of the line is skipped.</summary>
internal sealed record ElseStatement(int Offset) : Statement(Offset);

/// <summary>Several statements that one statement stands for, such as <c>NEXT J,I</c>; the parser flattens them.</summary>
internal sealed record CompoundStatement(IReadOnlyList<Statement> Statements, int Offset) : Statement(Offset);

internal sealed record EndStatement(int Offset) : Statement(Offset);

internal sealed record StopStatement(int Offset) : Statement(Offset);

/// <param name="Step">Null for a step of 1.</param>
internal sealed record ForStatement(Target Variable, Expression Start, Expression Limit, Expression? Step, int Offset) : Statement(Offset);

/// <param name="Variable">Null for NEXT without a variable.</param>
internal sealed record NextStatement(Target? Variable, int Offset) : Statement(Offset);

/// <summary>One name of DIM: an array with its sizes, or a string with a maximum length.</summary>
/// <param name="Bounds">The largest index of each dimension, or empty for a string scalar.</param>
/// <param name="Length">The maximum length of a string (after <c>*</c>), or null.</param>
internal sealed record Declaration(string Name, byte[] Bytes, IReadOnlyList<Expression> Bounds, Expression? Length, int Offset);

internal sealed record DimStatement(IReadOnlyList<Declaration> Declarations, int Offset) : Statement(Offset);

/// <param name="Text">The items as written, up to the end of the statement.</param>
internal sealed record DataStatement(byte[] Text, int Offset) : Statement(Offset);

internal sealed record ReadStatement(IReadOnlyList<Target> Targets, int Offset) : Statement(Offset);

internal sealed record RestoreStatement(int? Line, int Offset) : Statement(Offset);

/// <param name="Prompt">The string after PROMPT, or null for "? ".</param>
/// <param name="Channel">The n of <c>INPUT #n:</c>: the line is read from device class 16·(n AND 7), without a prompt.</param>
internal sealed record InputStatement(Expression? Prompt, IReadOnlyList<Target> Targets, int Offset, Expression? Channel = null) : Statement(Offset);

/// <param name="Channel">The n of <c>GET #n:</c>; else the keyboard.</param>
internal sealed record GetStatement(Target Target, int Offset, Expression? Channel = null) : Statement(Offset);

/// <summary><c>OPEN [#n:] [INPUT|OUTPUT] [name]</c> [ROM E8C9h]: the cassette (class 5) unless n says otherwise.</summary>
internal sealed record OpenStatement(Expression? Channel, bool Output, Expression? Name, int Offset) : Statement(Offset);

/// <summary><c>CLOSE [#n:] [INPUT|OUTPUT]</c> [ROM E89Bh]; without OUTPUT it closes the file being read.</summary>
internal sealed record CloseStatement(Expression? Channel, bool Output, int Offset) : Statement(Offset);

internal sealed record DefStatement(DefFunction Function, int Offset) : Statement(Offset);

internal sealed record RunStatement(int? Line, int Offset) : Statement(Offset);

internal sealed record RandomizeStatement(int Offset) : Statement(Offset);

internal sealed record PokeStatement(Expression Address, Expression Value, int Offset) : Statement(Offset);

internal sealed record OutStatement(Expression Port, Expression Value, int Offset) : Statement(Offset);

internal sealed record ExtStatement(Expression Function, IReadOnlyList<Expression> Arguments, int Offset) : Statement(Offset);

/// <summary>A BASIC line as the compiler sees it.</summary>
/// <param name="Number">The BASIC line number.</param>
/// <param name="SourceLine">The line of the text file, from 1, or 0 for a tokenised program.</param>
/// <param name="Text">The tokenised line as in TVC memory: length, line number, text, FFh.</param>
/// <param name="Statements">The statements in order, with IF and ELSE in the same flat list.</param>
internal sealed record BasicLine(int Number, int SourceLine, byte[] Text, IReadOnlyList<Statement> Statements);
