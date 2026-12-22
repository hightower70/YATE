using Xunit;
using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Basic;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Basic;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;

namespace YATE.Tests;

/// <summary>Debugging a compiled BASIC program by its lines, and what is left of it when an interpreted one follows.</summary>
public sealed class BasicCompiledDebuggingTests
{
    private const ulong Second = PortableTvcCore.CpuClock;

    private const string Source = """
        10 DIM T(5)
        20 N$="TVC"
        30 FOR I=1 TO 5
        40 T(I)=I*I/2
        50 PRINT I;T(I);N$
        60 NEXT I
        70 PRINT "SUM";T(1)+T(2)+T(3)
        80 END

        """;

    [Fact]
    public void AStepOverALineRunsThroughTheRuntimeRoutines()
    {
        using TvcMachine machine = Start(Source, "main.bas", out BasicDebugInfo compiled);
        var lines = new List<int?>();
        for (int i = 0; i < 9; i++)
        {
            Assert.Equal(DebugStopReason.StepCompleted, machine.Session.Step(StepKind.Over, machine.Program.FindSource, Second).Reason);
            lines.Add(compiled.FindLine(machine.Core.Cpu.Registers.PC)?.Number);
        }

        // NEXT goes back to the end of the FOR line
        Assert.Equal([20, 30, 40, 50, 60, 30, 40, 50, 60], lines);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StepsBackGoFromLineToLineThroughTheRuntimeRoutines(bool over)
    {
        using TvcMachine machine = Start(Source, "main.bas", out BasicDebugInfo compiled);
        machine.Session.History.IsEnabled = true;
        var stops = new Stack<(ushort, ulong)>();
        for (int i = 0; i < 9; i++)
        {
            stops.Push((machine.Core.Cpu.Registers.PC, machine.Core.TotalTStates));
            machine.Session.Step(StepKind.Over, machine.Program.FindSource, Second);
        }

        var lines = new List<int?>();
        while (stops.TryPop(out (ushort, ulong) stop))
        {
            Assert.Equal(DebugStopReason.StepCompleted, machine.Program.StepBackLine(over).Reason);
            Assert.Equal(stop, (machine.Core.Cpu.Registers.PC, machine.Core.TotalTStates)); // where the step forward began
            lines.Add(compiled.FindLine(machine.Core.Cpu.Registers.PC)?.Number);
        }

        Assert.Equal([50, 40, 30, 60, 50, 40, 30, 20, 10], lines);
        Assert.Equal(DebugStopReason.HistoryStart, machine.Program.StepBackLine(over).Reason);
        Assert.Equal(compiled.Lines[0].Address, machine.Core.Cpu.Registers.PC);
    }

    [Fact]
    public void AnInterpretedProgramShowsItsOwnVariablesAfterACompiledOne()
    {
        using TvcMachine machine = Start(Source, null, out BasicDebugInfo compiled);
        machine.Session.RunFrames(100); // to its end
        machine.Core.Memory.LoadProgram(PortableTvcBasicProgram.Tokenize(Source));
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 50);
        Assert.Equal(DebugStopReason.Breakpoint, machine.Type(KeyboardText.Parse("RUN\n")) is { Reason: DebugStopReason.Breakpoint } stop
            ? stop.Reason : machine.Session.RunFrames(50).Reason);

        Func<ushort, byte> peek = TvcBasicVariables.RamReader(machine.Core.Memory);
        IReadOnlyList<TvcBasicVariable> variables = compiled.ReadVariables(peek);
        Assert.Equal(["T", "N$", "I"], variables.Select(v => v.Name));
        Assert.Equal("0.5", TvcBasicVariables.Evaluate(peek, variables, "T(1)"));
        Assert.Equal("1", TvcBasicVariables.Evaluate(peek, variables, "I"));
    }

    [Fact]
    public void BreakpointsOnBasicLinesStopTheProgramCompiledFromTheEditorsText()
    {
        using TvcMachine machine = Start(Source, null, out BasicDebugInfo compiled);
        TvcDebugger debugger = machine.Debugger;
        CompiledBasicBreakpoints basic = machine.Program.BasicBreakpoints;
        Breakpoint line = TvcBasicLines.AddLineBreakpoint(debugger, 60);
        TvcBasicLines.AddLineBreakpoint(debugger, 65); // no such line
        basic.Synchronize();
        Assert.Equal(3, debugger.Breakpoints.Count);

        DebugStop stop = machine.Session.RunFrames(20);
        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(60, basic.GetLine(stop.Breakpoint!));
        Assert.Equal(60, compiled.FindLine(stop.ProgramCounter)?.Number);

        // One of the two breakpoints of the line stands for both
        debugger.SetEnabled(stop.Breakpoint!.Id, false);
        basic.Synchronize();
        Assert.False(line.Enabled);
        debugger.SetEnabled(line.Id, true);
        basic.Synchronize();
        Assert.True(stop.Breakpoint.Enabled);

        // Without the program only the interpreter's breakpoints are left, and they come back with it
        machine.Program.Unload();
        Assert.Equal([60, 65], debugger.Breakpoints.Select(b => TvcBasicLines.GetLine(b)!.Value));
        machine.Program.Attach(compiled);
        Assert.Equal(3, debugger.Breakpoints.Count);

        debugger.Remove(Assert.Single(debugger.Breakpoints, b => basic.GetLine(b) == 60).Id);
        basic.Synchronize();
        Assert.Equal([65], debugger.Breakpoints.Select(b => TvcBasicLines.GetLine(b)!.Value));
        TvcBasicLines.ToggleLineBreakpoint(debugger, 50);
        basic.Synchronize();
        TvcBasicLines.ToggleLineBreakpoint(debugger, 50);
        basic.Synchronize();
        Assert.Single(debugger.Breakpoints);
    }

    [Fact]
    public void BreakpointsSetBeforeCompilingAreThereWhenTheProgramStarts()
    {
        BasicCompilation compilation = BasicCompiler.Compile(Source);
        using var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        TvcBasicLines.AddLineBreakpoint(machine.Debugger, 10);
        machine.Program.Restart(compilation.Segments, compilation.DebugInfo);
        DebugStop stop = machine.Session.RunFrames(20);
        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(10, compilation.DebugInfo!.FindLine(stop.ProgramCounter)?.Number);
    }

    /// <summary>Compiles the program and stops at its first line.</summary>
    private static TvcMachine Start(string source, string? file, out BasicDebugInfo compiled)
    {
        BasicCompilation compilation = BasicCompiler.Compile(source, file);
        Assert.True(compilation.Success);
        compiled = compilation.DebugInfo!;
        var machine = new TvcMachine(PortableTvcRomVersion.Basic12);
        machine.PowerOn();
        Assert.Equal(DebugStopReason.AddressReached, machine.Program.Restart(compilation.Segments, compiled).Reason);
        machine.Session.RunTo(new TvcAddress((ushort)compiled.Lines[0].Address), Second);

        return machine;
    }
}
