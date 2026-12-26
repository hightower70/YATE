#nullable enable

using System.Globalization;
using System.Text.RegularExpressions;
using YATE.Core.Emulation.Debugging;

namespace YATE.Core.Emulation.Basic;

/// <summary>
/// Breakpoints and steps on the lines of an interpreted BASIC 1.2 program, as conditional CPU breakpoints on the
/// interpreter's statement start.
/// <para>
/// Every statement starts at DB80h in ROM 1.2 (SYS:1B80): <c>EXX : CALL FF9Dh : LD (171Ah),IY</c>, with HL the
/// pointer into the program text. A new line comes there from DB6Eh, which sets <c>BAS_START</c> (170Ch) to the line;
/// RETURN (E722h) and NEXT (E53Ah) set 170Ch themselves and jump to DB81h. DBB1h, the end of a statement, is not passed by
/// every statement (PRINT and NEXT skip it), so it is not used. At DB81h a line has just started when HL is 3 bytes after
/// the line (its length and its number). A line is its length, its number (16 bits), the text and FFh; a command typed
/// without a number runs as line 0 in a buffer below the program (1733h), and <c>BAS_TEXT</c> (1722h) is where the program
/// starts. Bit 2 of 1700h is set while a program runs. Pinned by YATE.Tests/BasicDebuggingTests.cs.
/// </para>
/// </summary>
public static partial class TvcBasicLines
{
    /// <summary><c>BAS_START</c>: the line being run.</summary>
    public const ushort LineAddress = 0x170c;

    /// <summary><c>BAS_TEXT</c>: where the program starts.</summary>
    public const ushort ProgramAddress = 0x1722;

    /// <summary>The interpreter's flags; bit 2 is set while a program runs.</summary>
    public const ushort FlagsAddress = 0x1700;

    /// <summary>The bit of <see cref="FlagsAddress"/> that is set while a program runs.</summary>
    public const byte RunningFlag = 0x04;

    /// <summary>The second instruction of the statement start, DB81h, where the line breakpoints are.</summary>
    public static readonly TvcAddress StatementStart = new(0x1b81, TvcBank.Sys);

    // EXX : CALL FF9Dh : LD (171Ah),IY at DB80h
    private static readonly byte[] StatementStartCode = [0xd9, 0xcd, 0x9d, 0xff, 0xfd, 0x22, 0x1a, 0x17];

    private const string InProgram = "w[0x170C] >= w[0x1722]";
    private const string LineNumber = "w[w[0x170C]+1]";
    private const string AtLineStart = "HL == w[0x170C]+3";

    /// <summary>The system ROM is that of BASIC 1.2, where the addresses of this class are right.</summary>
    public static bool IsSupported(PortableTvcMemory memory)
    {
        for (int i = 0; i < StatementStartCode.Length; i++)
        {
            if (memory.Peek(new TvcAddress((ushort)(StatementStart.Address - 1 + i), TvcBank.Sys)) != StatementStartCode[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A program runs (it may wait in INPUT, or stand at a breakpoint).</summary>
    public static bool IsProgramRunning(PortableTvcMemory memory) =>
        IsSupported(memory) && (TvcBasicVariables.RamReader(memory)(FlagsAddress) & RunningFlag) != 0 && Word(memory, LineAddress) >= Word(memory, ProgramAddress);

    /// <summary>The number of the line the program runs, or null when no program runs.</summary>
    public static int? GetCurrentLine(PortableTvcMemory memory) =>
        IsProgramRunning(memory) ? Word(memory, (ushort)(Word(memory, LineAddress) + 1)) : null;

    /// <summary>The CPU stands at the start of a statement.</summary>
    public static bool IsAtStatementStart(PortableTvcCore core) => core.Memory.Locate(core.Cpu.Registers.PC) == StatementStart;

    /// <summary>The condition of a breakpoint that stops when line <paramref name="line"/> starts.</summary>
    public static string LineCondition(int line) => $"{AtLineStart} && {LineNumber} == {line} && {InProgram}";

    /// <summary>The line of a breakpoint that <see cref="AddLineBreakpoint"/> made, or null.</summary>
    public static int? GetLine(Breakpoint breakpoint) =>
        breakpoint is { Kind: BreakpointKind.Execute, Condition: { } condition } && breakpoint.Address == StatementStart &&
        LinePattern().Match(condition) is { Success: true } match
            ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)
            : null;

    /// <summary>The line breakpoints, by line.</summary>
    public static IReadOnlyDictionary<int, Breakpoint> GetLineBreakpoints(TvcDebugger debugger)
    {
        var result = new Dictionary<int, Breakpoint>();
        foreach (Breakpoint breakpoint in debugger.Breakpoints)
        {
            if (GetLine(breakpoint) is { } line)
            {
                result.TryAdd(line, breakpoint);
            }
        }

        return result;
    }

    public static Breakpoint AddLineBreakpoint(TvcDebugger debugger, int line)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(line);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(line, 0xffff);
        return debugger.AddExecute(StatementStart, LineCondition(line));
    }

    /// <summary>Sets a breakpoint on a line, or removes the ones there.</summary>
    /// <returns>True if the line has a breakpoint now.</returns>
    public static bool ToggleLineBreakpoint(TvcDebugger debugger, int line)
    {
        Breakpoint[] existing = debugger.Breakpoints.Where(b => GetLine(b) == line).ToArray();
        foreach (Breakpoint breakpoint in existing)
        {
            debugger.Remove(breakpoint.Id);
        }

        if (existing.Length > 0)
        {
            return false;
        }

        AddLineBreakpoint(debugger, line);
        return true;
    }

    /// <summary>
    /// Adds the breakpoint of a step: it stops at the next statement, or, by line, when another line runs or a line starts
    /// again (a GOTO to itself). Remove it when the machine stops, whyever it stopped.
    /// </summary>
    public static Breakpoint AddStepBreakpoint(TvcDebugger debugger, PortableTvcMemory memory, bool byLine)
    {
        string condition = byLine && GetCurrentLine(memory) is { } line
            ? $"{InProgram} && ({AtLineStart} || {LineNumber} != {line})"
            : InProgram;

        return debugger.AddExecute(StatementStart, condition);
    }

    [GeneratedRegex(@"^HL == w\[0x170C\]\+3 && w\[w\[0x170C\]\+1\] == (\d+) && ")]
    private static partial Regex LinePattern();

    private static ushort Word(PortableTvcMemory memory, ushort address)
    {
        Func<ushort, byte> peek = TvcBasicVariables.RamReader(memory);
        return (ushort)(peek(address) | peek((ushort)(address + 1)) << 8);
    }
}
