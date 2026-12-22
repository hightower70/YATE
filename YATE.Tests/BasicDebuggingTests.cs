using Xunit;
using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;

namespace YATE.Tests;

/// <summary>
/// Breakpoints on the lines of an interpreted BASIC 1.2 program, and its variables read from memory
/// (<see cref="TvcBasicLines"/>, <see cref="TvcBasicVariables"/>).
/// </summary>
public sealed class BasicDebuggingTests
{
    // GOSUB, RETURN, FOR and NEXT on one line and on two, IF THEN line, IF THEN statement, ON GOTO, ON GOSUB, GOTO
    private const string Flow = """
        10 GOSUB 100
        20 FOR I=1 TO 2:PRINT I:NEXT I
        30 IF I=3 THEN 50
        40 PRINT "X"
        50 ON 2 GOTO 60,70
        60 PRINT "Y"
        70 IF 1 THEN PRINT "T"
        75 FOR J=1 TO 2
        76 NEXT J
        80 ON 1 GOSUB 100
        85 GOTO 90
        90 END
        100 A=A+1:RETURN

        """;

    private const string Variables = """
        10 A=1.5:Bb$="HI":DIM C(2,3):C(1,2)=7:C(2,3)=-2
        20 DIM D$(2)*4:D$(1)="XY":DIM E$*30:E$="LONG"
        30 F$="Z":lower=-0.000125:big=12345678901234
        40 PRINT "END"

        """;

    [Fact]
    public void TheAddressesAreThoseOfTheRom12()
    {
        using TvcMachine machine = Start("10 PRINT 1\n");
        Assert.True(TvcBasicLines.IsSupported(machine.Core.Memory));
        machine.PowerOn(PortableTvcRomVersion.Basic22);
        Assert.False(TvcBasicLines.IsSupported(machine.Core.Memory));
    }

    [Fact]
    public void ALineBreakpointStopsWhenTheLineStartsAndTheVariablesCanBeRead()
    {
        using TvcMachine machine = Start(Variables);
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 40);
        DebugStop stop = RunToStop(machine, "RUN\n");

        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(TvcBasicLines.StatementStart, machine.Core.Memory.Locate(stop.ProgramCounter));
        Assert.Equal(40, TvcBasicLines.GetCurrentLine(machine.Core.Memory));
        Assert.True(TvcBasicLines.IsAtStatementStart(machine.Core));

        Func<ushort, byte> peek = TvcBasicVariables.RamReader(machine.Core.Memory);
        IReadOnlyList<TvcBasicVariable> variables = TvcBasicVariables.Read(peek);
        Assert.Equal(["A", "BB$", "C", "D$", "E$", "F$", "LOWER", "BIG"], variables.Select(v => v.Name));
        Assert.Equal(
            [TvcBasicVariableKind.Number, TvcBasicVariableKind.String, TvcBasicVariableKind.NumberArray, TvcBasicVariableKind.StringArray,
             TvcBasicVariableKind.String, TvcBasicVariableKind.String, TvcBasicVariableKind.Number, TvcBasicVariableKind.Number],
            variables.Select(v => v.Kind));
        Assert.Equal([3, 4], variables[2].Sizes);
        Assert.Equal([3], variables[3].Sizes);
        Assert.Equal(0x00, variables[4].TypeByte); // DIM E$*30

        string Watch(string text) => TvcBasicVariables.Evaluate(peek, variables, text);
        Assert.Equal("1.5", Watch("A"));
        Assert.Equal("\"HI\"", Watch("bb$"));
        Assert.Equal("7", Watch("C(1,2)"));
        Assert.Equal("-2", Watch("C(2, 3)"));
        Assert.Equal("0", Watch("C(0,0)"));
        Assert.Equal("(2,3) 12 numbers", Watch("C"));
        Assert.Equal("\"XY\"", Watch("D$(1)"));
        Assert.Equal("\"\"", Watch("D$(2)"));
        Assert.Equal("(2) 3 strings of 4", Watch("D$"));
        Assert.Equal("\"LONG\"", Watch("E$"));
        Assert.Equal("-0.000125", Watch("LOWER"));
        Assert.Equal("1.23456789E+13", Watch("BIG"));
        Assert.Equal("index 3 is more than 2", Watch("C(3,0)"));
        Assert.Equal("C has 2 dimensions", Watch("C(1)"));
        Assert.Equal("Q does not exist yet", Watch("Q"));
        Assert.Equal("A is not an array", Watch("A(1)"));

        // The interpreter goes on from the breakpoint and ends the program
        Assert.Equal(DebugStopReason.LimitReached, machine.Session.RunFrames(30).Reason);
        Assert.Contains("END", machine.ReadTextScreen().Select(r => r.TrimEnd()));
        Assert.Null(TvcBasicLines.GetCurrentLine(machine.Core.Memory));
    }

    [Fact]
    public void LineBreakpointsStopAtEveryLineStartWhateverJumpedThere()
    {
        using TvcMachine machine = Start(Flow);
        int[] lines = [10, 20, 30, 40, 50, 60, 70, 75, 76, 80, 85, 90, 100];
        foreach (int line in lines)
        {
            Assert.True(TvcBasicLines.ToggleLineBreakpoint(machine.Debugger, line));
        }

        Assert.Equal(lines, TvcBasicLines.GetLineBreakpoints(machine.Debugger).Keys.Order());
        var stops = new List<int>();
        DebugStop stop = RunToStop(machine, "RUN\n");
        while (stop.Reason == DebugStopReason.Breakpoint && stops.Count < 50)
        {
            int line = TvcBasicLines.GetCurrentLine(machine.Core.Memory)!.Value;
            Assert.Equal(line, TvcBasicLines.GetLine(stop.Breakpoint!));
            stops.Add(line);
            stop = machine.Session.RunFrames(20);
        }

        // RETURN and NEXT come back into the middle of a line, which does not start it again
        Assert.Equal([10, 100, 20, 30, 50, 70, 75, 76, 76, 80, 100, 85, 90], stops);
    }

    [Fact]
    public void ABreakpointOnLineZeroDoesNotStopTypedCommands()
    {
        using TvcMachine machine = Start("10 PRINT 1\n");
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 0);
        Assert.Equal(DebugStopReason.LimitReached, RunToStop(machine, "PRINT 2\n").Reason);
    }

    [Fact]
    public void TogglingTwiceRemovesTheBreakpoint()
    {
        using TvcMachine machine = Start("10 PRINT 1\n");
        Assert.True(TvcBasicLines.ToggleLineBreakpoint(machine.Debugger, 10));
        Assert.False(TvcBasicLines.ToggleLineBreakpoint(machine.Debugger, 10));
        Assert.Empty(machine.Debugger.Breakpoints);
        Assert.Equal(DebugStopReason.LimitReached, RunToStop(machine, "RUN\n").Reason);
    }

    [Fact]
    public void AStepByStatementStopsAtTheNextStatementAndAStepByLineAtTheNextLine()
    {
        using TvcMachine machine = Start(Flow);
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 20);
        Assert.Equal(DebugStopReason.Breakpoint, RunToStop(machine, "RUN\n").Reason);

        // PRINT, NEXT, PRINT (the second time round), NEXT, then line 30
        var statements = new List<int>();
        for (int i = 0; i < 5; i++)
        {
            Assert.Equal(DebugStopReason.Breakpoint, Step(machine, byLine: false).Reason);
            statements.Add(TvcBasicLines.GetCurrentLine(machine.Core.Memory)!.Value);
        }

        Assert.Equal([20, 20, 20, 20, 30], statements);

        // Line 30 jumps to 50, 50 to 70, and 70 has a statement after THEN that a step by line passes over
        int[] lines = Enumerable.Range(0, 4).Select(_ =>
        {
            Assert.Equal(DebugStopReason.Breakpoint, Step(machine, byLine: true).Reason);
            return TvcBasicLines.GetCurrentLine(machine.Core.Memory)!.Value;
        }).ToArray();
        Assert.Equal([50, 70, 75, 76], lines);

        // The step breakpoints are gone: only the one of line 20 is left, which does not come again
        Assert.Single(machine.Debugger.Breakpoints);
        Assert.Equal(DebugStopReason.LimitReached, machine.Session.RunFrames(50).Reason);
    }

    [Fact]
    public void TheVariableOfALoopHasAValueInTheLoopAndAfterIt()
    {
        using TvcMachine machine = Start("10 FOR I=1 TO 3\n20 PRINT I\n30 NEXT I\n40 PRINT I\n");
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 20);
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 40);
        Func<ushort, byte> peek = TvcBasicVariables.RamReader(machine.Core.Memory);
        var values = new List<string>();
        DebugStop stop = RunToStop(machine, "RUN\n");
        while (stop.Reason == DebugStopReason.Breakpoint)
        {
            TvcBasicVariable variable = Assert.Single(TvcBasicVariables.Read(peek));
            values.Add($"{variable.TypeByte:X2} {TvcBasicVariables.Format(peek, variable)}");
            stop = machine.Session.RunFrames(20);
        }

        // NEXT clears bit 7 of the type
        Assert.Equal(["82 1", "02 2", "02 3", "02 4"], values);
    }

    private static TvcMachine Start(string source)
    {
        var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        machine.Core.Memory.LoadProgram(PortableTvcBasicProgram.Tokenize(source));
        return machine;
    }

    private static DebugStop RunToStop(TvcMachine machine, string typed)
    {
        DebugStop stop = machine.Type(KeyboardText.Parse(typed));
        return stop.Reason == DebugStopReason.LimitReached ? machine.Session.RunFrames(50) : stop;
    }

    private static DebugStop Step(TvcMachine machine, bool byLine)
    {
        Breakpoint step = TvcBasicLines.AddStepBreakpoint(machine.Debugger, machine.Core.Memory, byLine);
        try
        {
            return machine.Session.RunFrames(50);
        }
        finally
        {
            machine.Debugger.Remove(step.Id);
        }
    }
}
