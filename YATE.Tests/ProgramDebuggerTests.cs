using YATE.Automation;
using YATE.Automation.Building;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;
using Xunit;

namespace YATE.Tests;

public sealed class ProgramDebuggerTests
{
    private const string File = @"C:\src\main.asm";
    private const ulong Second = PortableTvcCore.CpuClock;

    /// <summary>One line for each address that starts one.</summary>
    private sealed class Lines(params (ushort Address, int Length, int Line)[] code) : IDebugInfo
    {
        public IReadOnlyDictionary<string, int> Symbols { get; } = new Dictionary<string, int>();

        public bool TryGetLocation(int address, out string file, out int line)
        {
            file = File;
            line = code.FirstOrDefault(c => address >= c.Address && address < c.Address + c.Length).Line;
            return line > 0;
        }

        public bool TryGetAddress(string file, int line, out int address)
        {
            (ushort Address, int, int Line) found = code.FirstOrDefault(c => c.Line == line);
            address = found.Address;
            return found.Line == line && string.Equals(file, File, StringComparison.OrdinalIgnoreCase);
        }
    }

    // line 10: LD B,3 / line 11: loop: INC A : DJNZ loop / line 13: CALL sub / line 14: RET / line 20: sub: INC C / 21: RET
    private static readonly byte[] Code = [0x06, 3, 0x3c, 0x10, 0xfd, 0xcd, 0x09, 0x40, 0xc9, 0x0c, 0xc9];
    private static readonly Lines Source = new((0x4000, 2, 10), (0x4002, 3, 11), (0x4005, 3, 13), (0x4008, 1, 14), (0x4009, 1, 20), (0x400a, 1, 21));

    private static ProgramDebugger Load(out EmulatorSession session)
    {
        session = new EmulatorSession();
        session.Core.ColdReset();
        var program = new ProgramDebugger(session);
        program.Load([new LoadSegment(0x4000, Code)], Source);
        session.Core.Cpu.Registers.PC = 0x4000;
        session.Core.Cpu.Registers.SP = 0x5000;
        session.Core.Cpu.Registers.BC = 0;

        return program;
    }

    [Fact]
    public void Steps_go_from_line_to_line()
    {
        ProgramDebugger program = Load(out EmulatorSession session);
        using (session)
        {
            Assert.Equal(11, StepTo(StepKind.Over));
            Assert.Equal(13, StepTo(StepKind.Over)); // the whole loop
            Assert.Equal(20, StepTo(StepKind.Into));
            Assert.Equal(14, StepTo(StepKind.Out));
            Assert.Equal(1, session.Core.Cpu.Registers.C); // the call ran

            int StepTo(StepKind kind)
            {
                Assert.Equal(DebugStopReason.StepCompleted, session.Step(kind, program.FindSource, Second).Reason);
                return program.FindSource(session.Core.Cpu.Registers.PC)!.Line;
            }
        }
    }

    [Fact]
    public void Steps_back_go_from_line_to_line()
    {
        ProgramDebugger program = Load(out EmulatorSession session);
        using (session)
        {
            session.History.IsEnabled = true;
            session.RunTo(new TvcAddress(0x4008), Second);

            Assert.Equal(21, StepBack(over: false));
            Assert.Equal(20, StepBack(over: false));
            Assert.Equal(0, session.Core.Cpu.Registers.C);
            session.RunTo(new TvcAddress(0x4008), Second);
            Assert.Equal(13, StepBack(over: true));
            Assert.Equal(11, StepBack(over: true)); // the whole loop
            Assert.Equal(0x4002, session.Core.Cpu.Registers.PC);
            Assert.Equal(3, session.Core.Cpu.Registers.B);
            Assert.Equal(10, StepBack(over: true));
            Assert.Equal(0x4000, session.Core.Cpu.Registers.PC);
            Assert.Equal(DebugStopReason.HistoryStart, program.StepBackLine(over: false).Reason);

            int StepBack(bool over)
            {
                Assert.Equal(DebugStopReason.StepCompleted, program.StepBackLine(over).Reason);
                return program.FindSource(session.Core.Cpu.Registers.PC)!.Line;
            }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_step_back_goes_to_the_start_of_a_line_that_took_longer_than_a_snapshot(bool over)
    {
        // line 10: NOP / line 11: LD DE,0 / loop: DEC DE : LD A,D : OR E : JR NZ,loop : DJNZ loop / line 12: JR $
        byte[] code = [0x00, 0x11, 0, 0, 0x1b, 0x7a, 0xb3, 0x20, 0xfb, 0x10, 0xf9, 0x18, 0xfe];
        using var session = new EmulatorSession();
        session.Core.ColdReset();
        var program = new ProgramDebugger(session);
        program.Load([new LoadSegment(0x4000, code)], new Lines((0x4000, 1, 10), (0x4001, 10, 11), (0x400b, 2, 12)));
        session.Core.Cpu.Registers.PC = 0x4000;
        session.Core.Cpu.Registers.SP = 0x5000;
        session.Core.Cpu.Registers.BC = 0x0600;
        session.History.IsEnabled = true;
        session.RunTo(new TvcAddress(0x400b), 10 * Second);
        Assert.Equal(0x400b, session.Core.Cpu.Registers.PC);
        Assert.True(session.Core.TotalTStates > 2 * Second);

        Assert.Equal(DebugStopReason.StepCompleted, program.StepBackLine(over).Reason);
        Assert.Equal(0x4001, session.Core.Cpu.Registers.PC);
        Assert.Equal(6, session.Core.Cpu.Registers.B);
        program.StepBackLine(over);
        Assert.Equal(0x4000, session.Core.Cpu.Registers.PC);
    }

    [Fact]
    public void Step_over_a_line_stops_at_a_breakpoint_in_the_call()
    {
        ProgramDebugger program = Load(out EmulatorSession session);
        using (session)
        {
            session.Core.Cpu.Registers.PC = 0x4005;
            program.SourceBreakpoints.Toggle(File, 20);

            Assert.Equal(DebugStopReason.Breakpoint, session.Step(StepKind.Over, program.FindSource, Second).Reason);
            Assert.Equal(0x4009, session.Core.Cpu.Registers.PC);

            session.Step(StepKind.Over, program.FindSource, Second); // the old step must not go on
            Assert.Equal(0x400a, session.Core.Cpu.Registers.PC);
        }
    }

    [Fact]
    public void A_long_step_goes_on_in_real_time_and_reports_when_it_is_done()
    {
        ProgramDebugger program = Load(out EmulatorSession session);
        using (session)
        {
            Assert.Equal(0x4002, (int)session.StartStep(StepKind.Over, program.FindSource)!.ProgramCounter);

            // 13: CALL sub, which now waits for about 6 frames: LD DE,0 / DEC DE / LD A,D / OR E / JR NZ / RET
            session.Core.Memory.Load([0x11, 0, 0, 0x1b, 0x7a, 0xb3, 0x20, 0xfb, 0xc9], 0x4100);
            session.Core.Memory.Load([0xcd, 0x00, 0x41], 0x4005);
            session.Core.Cpu.Registers.PC = 0x4005;
            using var stopped = new ManualResetEventSlim();
            session.DebugStopped += _ => stopped.Set();

            Assert.Null(session.StartStep(StepKind.Over, program.FindSource));
            Assert.True(stopped.Wait(TimeSpan.FromSeconds(10)));
            session.Stop();
            Assert.Equal(0x4008, session.Core.Cpu.Registers.PC);
        }
    }

    [Fact]
    public void Breakpoints_wait_for_the_program_and_move_to_code()
    {
        using var session = new EmulatorSession();
        session.Core.ColdReset();
        var program = new ProgramDebugger(session);
        program.SourceBreakpoints.Toggle(File, 12);
        Assert.Equal([new SourceBreakpoint(File, 12, true, false)], program.SourceBreakpoints.GetAll());
        Assert.Empty(session.Debugger.Breakpoints);

        program.Load([new LoadSegment(0x4000, Code)], Source);
        Assert.Equal([new SourceBreakpoint(File, 13, true, true)], program.SourceBreakpoints.GetAll());
        Assert.Equal(new TvcAddress(0x4005), Assert.Single(session.Debugger.Breakpoints).Address);

        session.Debugger.SetEnabled(session.Debugger.Breakpoints[0].Id, false);
        program.Load([new LoadSegment(0x4000, Code)], Source); // built again
        Assert.False(Assert.Single(session.Debugger.Breakpoints).Enabled);

        program.Unload();
        Assert.Empty(session.Debugger.Breakpoints);
        Assert.Single(program.SourceBreakpoints.GetAll());
    }

    [Fact]
    public void A_line_shows_and_toggles_a_breakpoint_set_by_address()
    {
        ProgramDebugger program = Load(out EmulatorSession session);
        using (session)
        {
            session.Debugger.AddExecute(new TvcAddress(0x4005));
            session.Debugger.AddExecute(new TvcAddress(0x4003)); // inside line 11, so it does not belong to the line

            Assert.Equal([new SourceBreakpoint(File, 13, true, true)], program.SourceBreakpoints.GetAll());
            program.SourceBreakpoints.Toggle(File, 13);
            Assert.Empty(program.SourceBreakpoints.GetAll());
            Assert.Single(session.Debugger.Breakpoints);
        }
    }

    [Fact]
    public void Restart_boots_loads_and_stops_at_the_first_instruction()
    {
        using var session = new EmulatorSession();
        session.Core.Memory.LoadRom(PortableRomSet.Load(PortableTvcRomVersion.Basic22));
        var program = new ProgramDebugger(session);

        DebugStop stop = program.Restart([new LoadSegment(0x4000, Code)], Source);

        Assert.Equal((DebugStopReason.AddressReached, 0x4000), (stop.Reason, (int)stop.ProgramCounter));
        Assert.Equal(10, program.FindSource(stop.ProgramCounter)!.Line);
        Assert.False(session.FastBootEnabled);
        Assert.Throws<InvalidOperationException>(() => program.Restart([], null));
    }

    [Fact]
    public void Different_spellings_of_a_path_are_one_file()
    {
        using var session = new EmulatorSession();
        SourceBreakpoints breakpoints = new ProgramDebugger(session).SourceBreakpoints;
        breakpoints.Toggle("C:/src/sub/../main.asm", 12);
        Assert.Equal([new SourceBreakpoint(File, 12, true, false)], breakpoints.GetAll());

        breakpoints.Toggle(File, 12);
        Assert.Empty(breakpoints.GetAll());
    }

    [Fact]
    public void Breakpoints_follow_edits()
    {
        using var session = new EmulatorSession();
        SourceBreakpoints breakpoints = new ProgramDebugger(session).SourceBreakpoints;
        breakpoints.Toggle(File, 5);
        breakpoints.Toggle(File, 10);
        breakpoints.Toggle(File, 12);

        breakpoints.MoveLines(File, 6, 2);
        Assert.Equal([5, 12, 14], breakpoints.GetAll().Select(b => b.Line));

        breakpoints.MoveLines(File, 11, -5); // removes 11 to 15
        Assert.Equal([5, 11], breakpoints.GetAll().Select(b => b.Line));
    }
}
