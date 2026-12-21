#nullable enable

using System.Text;

namespace YATE.Core.Emulation.Debugging;

public enum BreakpointKind
{
    /// <summary>Before the instruction at the address is executed.</summary>
    Execute,

    /// <summary>After an instruction that reads data there. Fetching instructions does not count.</summary>
    MemoryRead,
    MemoryWrite,
    MemoryAccess,
    PortRead,
    PortWrite,

    /// <summary>When the CPU accepts an interrupt.</summary>
    Interrupt,

    /// <summary>When the raster reaches a line, see <see cref="PortableTvcVideo.RasterLine"/>.</summary>
    RasterLine
}

public sealed class Breakpoint
{
    private DebugExpression? _condition;
    private List<(string Text, DebugExpression? Value, bool IsDecimal)>? _logParts;

    public int Id { get; internal set; }
    public required BreakpointKind Kind { get; init; }

    /// <summary>First memory address. Unused for ports, interrupts and lines.</summary>
    public TvcAddress Address { get; init; }

    /// <summary>Number of memory addresses.</summary>
    public int Length { get; init; } = 1;

    /// <summary>The port, 0 to 255, or the raster line.</summary>
    public int Number { get; init; }

    /// <summary>Counts only when this <see cref="DebugExpression"/> is not 0.</summary>
    public string? Condition { get; init; }

    /// <summary>Do not stop for this many hits.</summary>
    public int IgnoreCount { get; init; }

    /// <summary>
    /// Write this to the debugger's log instead of stopping. <c>{expression}</c> is replaced by its value in hex,
    /// <c>{expression:d}</c> in decimal.
    /// </summary>
    public string? LogMessage { get; init; }

    public bool Enabled { get; internal set; } = true;
    public int HitCount { get; internal set; }

    public override string ToString()
    {
        string range = Length > 1 ? $"{Address}+{Length:X}" : Address.ToString();
        string where = Kind switch
        {
            BreakpointKind.Interrupt => string.Empty,
            BreakpointKind.RasterLine => $" {Number}",
            BreakpointKind.PortRead or BreakpointKind.PortWrite => $" {Number:X2}",
            _ => " " + range
        };

        return $"{Kind}{where}{(string.IsNullOrWhiteSpace(Condition) ? string.Empty : $" if {Condition}")}";
    }

    internal void Compile(SymbolTable symbols)
    {
        _condition = string.IsNullOrWhiteSpace(Condition) ? null : DebugExpression.Parse(Condition, symbols);
        _logParts = LogMessage is null ? null : ParseLog(LogMessage, symbols);
    }

    internal bool IsConditionTrue(DebugContext context) => _condition is null || _condition.Evaluate(context) != 0;

    internal string FormatLog(DebugContext context)
    {
        var text = new StringBuilder();
        foreach ((string literal, DebugExpression? value, bool isDecimal) in _logParts!)
        {
            text.Append(literal);
            if (value is not null)
            {
                text.Append(value.Evaluate(context).ToString(isDecimal ? "D" : "X2"));
            }
        }

        return text.ToString();
    }

    private static List<(string, DebugExpression?, bool)> ParseLog(string message, SymbolTable symbols)
    {
        var parts = new List<(string, DebugExpression?, bool)>();
        int position = 0;
        while (position < message.Length)
        {
            int open = message.IndexOf('{', position);
            int close = open < 0 ? -1 : message.IndexOf('}', open);
            if (close < 0)
            {
                break;
            }

            string expression = message[(open + 1)..close];
            bool isDecimal = expression.EndsWith(":d", StringComparison.Ordinal);
            parts.Add((message[position..open], DebugExpression.Parse(isDecimal ? expression[..^2] : expression, symbols), isDecimal));
            position = close + 1;
        }

        parts.Add((message[position..], null, false));

        return parts;
    }
}
