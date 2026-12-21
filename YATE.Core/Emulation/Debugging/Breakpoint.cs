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
    private string? _conditionText;
    private int _ignoreCount;

    public int Id { get; internal set; }
    public required BreakpointKind Kind { get; init; }

    /// <summary>First memory address. Unused for ports, interrupts and lines.</summary>
    public TvcAddress Address { get; init; }

    /// <summary>Number of memory addresses.</summary>
    public int Length { get; init; } = 1;

    /// <summary>The port, 0 to 255, or the raster line.</summary>
    public int Number { get; init; }

    /// <summary>Counts only when this <see cref="DebugExpression"/> is not 0.</summary>
    public string? Condition { get => _conditionText; init => _conditionText = value; }

    /// <summary>Do not stop until <see cref="HitCount"/> is more than this; see <see cref="IgnoresLeft"/>.</summary>
    public int IgnoreCount { get => _ignoreCount; init => _ignoreCount = value; }

    /// <summary>The hits still to pass over.</summary>
    public int IgnoresLeft => Math.Max(0, IgnoreCount - HitCount);

    /// <summary>
    /// Only reports: each hit writes a line to the debugger's log (<see cref="LogMessage"/> if there is one), and the
    /// machine runs on.
    /// </summary>
    public bool Trace { get; init; }

    /// <summary>A hit stops the machine; a trace or a log message only writes to the log.</summary>
    public bool Stops => !Trace && LogMessage is null;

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

    /// <exception cref="FormatException">The condition has a mistake; the old one stays.</exception>
    internal void SetCondition(string? condition, SymbolTable symbols)
    {
        _condition = string.IsNullOrWhiteSpace(condition) ? null : DebugExpression.Parse(condition, symbols);
        _conditionText = _condition is null ? null : condition!.Trim();
    }

    /// <summary>Passes over the next hits, from now on.</summary>
    internal void SetIgnores(int count) => _ignoreCount = HitCount + count;

    internal string FormatLog(DebugContext context, BreakpointKind access)
    {
        if (_logParts is null)
        {
            return FormatTrace(context, access);
        }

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

    // As the monitor's commands name the kinds
    private string FormatTrace(DebugContext context, BreakpointKind access)
    {
        string from = $", from {context.Instruction:X4}";
        string what = access switch
        {
            BreakpointKind.Execute => $"exec {context.Address:X4}",
            BreakpointKind.MemoryRead => $"load {context.Address:X4} = {context.Value:X2}{from}",
            BreakpointKind.MemoryWrite => $"store {context.Address:X4} = {context.Value:X2}{from}",
            BreakpointKind.PortRead => $"in {context.Address & 0xff:X2} = {context.Value:X2}{from}",
            BreakpointKind.PortWrite => $"out {context.Address & 0xff:X2} = {context.Value:X2}{from}",
            BreakpointKind.Interrupt => $"irq to {context.Address:X4}{from}",
            BreakpointKind.RasterLine => $"line {Number}, at {context.Address:X4}",
            _ => access.ToString()
        };

        return $"#{Id} {what}, clock {context.Core.TotalTStates}";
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
