using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

public sealed class DebuggerTests
{
    private const ushort Program = 0x4000;
    private const ulong Second = PortableTvcCore.CpuClock;

    [Fact]
    public void Execute_breakpoint_stops_before_the_instruction_and_can_be_left()
    {
        EmulatorSession session = Load(0x3c, 0x3c, 0x18, 0xfc); // INC A / INC A / JR 4000h
        Breakpoint breakpoint = session.Debugger.AddExecute(new TvcAddress(0x4001));
        for (int round = 1; round <= 3; round++)
        {
            DebugStop stop = session.Run(Second);

            Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
            Assert.Same(breakpoint, stop.Breakpoint);
            Assert.Equal(0x4001, stop.ProgramCounter);
            Assert.Equal(0x4001, session.Core.Cpu.Registers.PC);
            Assert.Equal(2 * round - 1, session.Core.Cpu.Registers.A);
            Assert.Equal(round, breakpoint.HitCount);
        }
    }

    [Theory]
    [InlineData(BreakpointKind.MemoryRead, 0x5000, 0x4005)]
    [InlineData(BreakpointKind.MemoryWrite, 0x5001, 0x4008)]
    [InlineData(BreakpointKind.MemoryAccess, 0x5000, 0x4005)]
    [InlineData(BreakpointKind.MemoryAccess, 0x5001, 0x4008)]
    public void Memory_breakpoints_report_the_instruction_and_the_value(BreakpointKind kind, int address, int instruction)
    {
        // XOR A / LD B,2 / NOP / NOP / LD A,(5000h) / LD (5001h),A / JR $
        EmulatorSession session = Load(0xaf, 0x06, 0x02, 0x00, 0x00, 0x3a, 0x00, 0x50, 0x32, 0x01, 0x50, 0x18, 0xfe);
        session.Core.Memory.Load([0x77], 0x5000);
        session.Debugger.Add(new Breakpoint { Kind = kind, Address = new TvcAddress((ushort)address) });

        DebugStop stop = session.Run(Second);

        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(instruction, stop.InstructionAddress);
        Assert.Equal(instruction + 3, stop.ProgramCounter);
        Assert.Equal(address, stop.Access!.Value.Address);
        Assert.Equal(0x77, stop.Access.Value.Value);
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 10).Reason);
    }

    [Fact]
    public void Fetching_an_instruction_is_not_a_read_but_reading_it_is()
    {
        // LD IX,4000h / RLC (IX+0) / LD A,(400Ah) / JR $
        EmulatorSession session = Load(
            0xdd, 0x21, 0x00, 0x40, 0xdd, 0xcb, 0x00, 0x46, 0x00, 0x00, 0x3a, 0x0a, 0x40, 0x18, 0xfe);
        session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.MemoryRead, Address = new TvcAddress(0x4001), Length = 0x100 });

        DebugStop stop = session.Run(Second);

        Assert.Equal(0x400a, stop.InstructionAddress);
        Assert.Equal(0x400a, stop.Access!.Value.Address);
        Assert.Equal(0x3a, stop.Access.Value.Value);
    }

    [Theory]
    [InlineData(BreakpointKind.PortWrite, 0x00, 0x4002, 0x15)]
    [InlineData(BreakpointKind.PortRead, 0x59, 0x4004, -1)]
    public void Port_breakpoints_use_the_low_address_byte(BreakpointKind kind, int port, int instruction, int value)
    {
        EmulatorSession session = Load(0x3e, 0x15, 0xd3, 0x00, 0xdb, 0x59, 0x18, 0xfe); // LD A,15h / OUT (0),A / IN A,(59h) / JR $
        session.Debugger.Add(new Breakpoint { Kind = kind, Number = port });

        DebugStop stop = session.Run(Second);

        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(instruction, stop.InstructionAddress);
        Assert.Equal(value < 0 ? session.Core.Cpu.Registers.A : value, stop.Access!.Value.Value);
    }

    [Fact]
    public void Interrupt_breakpoint_stops_at_the_handler()
    {
        using EmulatorSession session = BootedSession();
        session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.Interrupt });
        for (int i = 0; i < 3; i++)
        {
            ulong before = session.Core.TotalTStates;
            DebugStop stop = session.Run(Second);

            Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
            Assert.Equal(0x0038, stop.ProgramCounter);
            Assert.InRange(session.Core.TotalTStates - before, 1ul, Second / 40);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(239)]
    [InlineData(300)]
    public void Raster_breakpoint_stops_once_a_frame_on_its_line(int line)
    {
        using EmulatorSession session = BootedSession();
        session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.RasterLine, Number = line });
        session.Run(Second);
        for (int i = 0; i < 3; i++)
        {
            ulong before = session.Core.TotalTStates;
            Assert.Equal(DebugStopReason.Breakpoint, session.Run(Second).Reason);
            Assert.Equal(line, session.Core.Video.RasterLine);
            Assert.InRange((long)(session.Core.TotalTStates - before), 312 * 200 - 60, 315 * 200 + 60);
        }
    }

    [Fact]
    public void Raster_lines_are_the_lines_of_the_picture()
    {
        // A border colour changed at line 120 shows in the rest of that line.
        using EmulatorSession session = BootedSession();
        PortableTvcCore core = session.Core;
        core.Video.InterruptMarkerMode = TvcInterruptMarkerMode.Off;
        core.Memory.Load([0xf3, 0x18, 0xfe], Program); // DI / JR $, so that the ROM does not set the border
        core.Cpu.Registers.PC = Program;
        core.Cpu.m_ports.Write(0x00, 0xaa);
        core.RunFrame();
        core.RunFrame();
        int width = PortableTvcVideo.Width;
        int[] before = core.Video.GetCompletedFrame().Int32Pixels.ToArray();
        int pictureTop = Enumerable.Range(0, PortableTvcVideo.Height).First(row => before[row * width + width / 2] != before[row * width]);

        session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.RasterLine, Number = 120 });
        session.Run(Second);
        core.Cpu.m_ports.Write(0x00, 0x00);
        core.RunFrame();
        int[] after = core.Video.GetCompletedFrame().Int32Pixels.ToArray();

        int firstChange = Enumerable.Range(0, after.Length).First(i => after[i] != before[i]) / width;
        Assert.Equal(pictureTop + 120, firstChange);
    }

    [Fact]
    public void Banked_breakpoint_ignores_other_banks_at_the_same_address()
    {
        EmulatorSession session = Load(0x3c, 0x18, 0xfd); // INC A / JR 4000h, in U1
        session.Debugger.AddExecute(new TvcAddress(0x0000, TvcBank.U2));
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 10).Reason);

        session.Debugger.AddExecute(new TvcAddress(0x0000, TvcBank.U1));
        DebugStop stop = session.Run(Second / 10);
        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(new TvcAddress(0, TvcBank.U1), stop.Location);
    }

    [Fact]
    public void Banked_watchpoint_follows_the_paging()
    {
        // LD A,B0h (U2) / OUT (2),A / LD (8000h),A / LD A,90h (video) / OUT (2),A / LD (8000h),A / JR $
        EmulatorSession session = Load(
            0x3e, 0xb0, 0xd3, 0x02, 0x32, 0x00, 0x80, 0x3e, 0x90, 0xd3, 0x02, 0x32, 0x00, 0x80, 0x18, 0xfe);
        session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.MemoryWrite, Address = new TvcAddress(0, TvcBank.Vid0) });

        DebugStop stop = session.Run(Second);

        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(0x400b, stop.InstructionAddress);
        Assert.Equal(0x90, session.Core.Memory.Peek(new TvcAddress(0, TvcBank.Vid0)));
        Assert.Equal(0xb0, session.Core.Memory.Peek(new TvcAddress(0, TvcBank.U2)));
    }

    [Fact]
    public void Condition_hits_and_ignore_count_decide_when_to_stop()
    {
        EmulatorSession session = Load(0x3c, 0x18, 0xfd); // INC A / JR 4000h
        Breakpoint breakpoint = session.Debugger.Add(new Breakpoint
        {
            Kind = BreakpointKind.Execute,
            Address = new TvcAddress(0x4001),
            Condition = "A % 10 == 0 && A != 0",
            IgnoreCount = 2
        });

        session.Run(Second);

        Assert.Equal(30, session.Core.Cpu.Registers.A);
        Assert.Equal(3, breakpoint.HitCount);
        Assert.True(session.Debugger.SetEnabled(breakpoint.Id, false));
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 100).Reason);
        Assert.True(session.Debugger.Remove(breakpoint.Id));
        Assert.False(session.Debugger.Remove(breakpoint.Id));
    }

    [Fact]
    public void Log_breakpoint_writes_and_does_not_stop()
    {
        EmulatorSession session = Load(0x3c, 0x18, 0xfd);
        session.Debugger.Add(new Breakpoint
        {
            Kind = BreakpointKind.Execute,
            Address = new TvcAddress(0x4001),
            Condition = "hits < 3",
            LogMessage = "A={A} next={[PC+1]} hit {hits:d}!"
        });

        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 100).Reason);
        Assert.Equal(["A=01 next=FD hit 1!", "A=02 next=FD hit 2!", "A=03 next=FD hit 3!"], session.Debugger.Log);
    }

    [Fact]
    public void A_trace_breakpoint_writes_each_hit_and_runs_on()
    {
        EmulatorSession session = Load(0x3c, 0x18, 0xfd); // INC A / JR 4000h
        Breakpoint trace = session.Debugger.Add(new Breakpoint
        {
            Kind = BreakpointKind.Execute,
            Address = new TvcAddress(0x4001),
            Condition = "hits < 2",
            Trace = true
        });

        Assert.False(trace.Stops);
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 100).Reason);
        Assert.Equal(2, session.Debugger.Log.Count);
        Assert.All(session.Debugger.Log, line => Assert.StartsWith($"#{trace.Id} exec 4001, clock ", line));
        Assert.Equal(2, session.Debugger.LogLinesWritten);
    }

    /// <summary>As VICE's and FreeTVC's monitors: ignore passes over the next hits, counted from now.</summary>
    [Fact]
    public void A_breakpoints_condition_and_ignores_can_change()
    {
        EmulatorSession session = Load(0x3c, 0x18, 0xfd);
        TvcDebugger debugger = session.Debugger;
        Breakpoint breakpoint = debugger.AddExecute(new TvcAddress(0x4001));

        Assert.True(debugger.SetIgnores(breakpoint.Id, 2));
        Assert.Equal(2, breakpoint.IgnoresLeft);
        session.Run(Second);
        Assert.Equal(3, session.Core.Cpu.Registers.A);

        Assert.True(debugger.SetIgnores(breakpoint.Id, 1));
        session.Run(Second);
        Assert.Equal(5, session.Core.Cpu.Registers.A);
        Assert.Equal(0, breakpoint.IgnoresLeft);

        Assert.True(debugger.SetCondition(breakpoint.Id, " A == 0x10 "));
        Assert.Equal("A == 0x10", breakpoint.Condition);
        session.Run(Second);
        Assert.Equal(0x10, session.Core.Cpu.Registers.A);

        Assert.Throws<FormatException>(() => debugger.SetCondition(breakpoint.Id, "A =="));
        Assert.Equal("A == 0x10", breakpoint.Condition);
        Assert.True(debugger.SetCondition(breakpoint.Id, null));
        Assert.Null(breakpoint.Condition);
        session.Run(Second);
        Assert.Equal(0x11, session.Core.Cpu.Registers.A);

        Assert.False(debugger.SetIgnores(99, 1));
        Assert.False(debugger.SetCondition(99, null));
    }

    [Fact]
    public void Bad_breakpoints_are_refused()
    {
        var debugger = new TvcDebugger(new PortableTvcCore());

        Assert.Throws<FormatException>(() => debugger.AddExecute(new TvcAddress(0), "A =="));
        Assert.Throws<FormatException>(() => debugger.Add(new Breakpoint { Kind = BreakpointKind.Interrupt, LogMessage = "{nothing}" }));
        Assert.Throws<ArgumentException>(() => debugger.Add(new Breakpoint { Kind = BreakpointKind.PortRead, Number = 256 }));
        Assert.Throws<ArgumentException>(() => debugger.Add(new Breakpoint { Kind = BreakpointKind.RasterLine, Number = 320 }));
        Assert.Throws<ArgumentException>(() => debugger.Add(
            new Breakpoint { Kind = BreakpointKind.Execute, Address = new TvcAddress(0x3fff, TvcBank.U1), Length = 2 }));
        Assert.Empty(debugger.Breakpoints);
        Assert.False(debugger.IsActive);
    }

    [Fact]
    public void Steps_into_over_and_out_of_a_call()
    {
        // CALL 4006h / JR $ / NOP / 4006: CALL 400Bh / INC A / RET / NOP... 400B: INC B / RET
        byte[] program = [0xcd, 0x06, 0x40, 0x18, 0xfe, 0x00, 0xcd, 0x0b, 0x40, 0x3c, 0xc9, 0x04, 0xc9];

        EmulatorSession session = Load(program);
        Assert.Equal(0x4006, session.StepInto().ProgramCounter);
        Assert.Equal(0x4009, session.StepOver(Second).ProgramCounter);
        Assert.Equal(1, session.Core.Cpu.Registers.B);
        DebugStop stop = session.StepOut(Second);
        Assert.Equal(DebugStopReason.StepCompleted, stop.Reason);
        Assert.Equal(0x4003, stop.ProgramCounter);

        session = Load(program);
        session.StepInto();
        session.StepInto();
        Assert.Equal(0x400b, session.Core.Cpu.Registers.PC);
        Assert.Equal(0x4009, session.StepOut(Second).ProgramCounter);

        session = Load(program);
        Assert.Equal(0x4003, session.StepOver(Second).ProgramCounter);

        session = Load(program);
        session.Debugger.AddExecute(new TvcAddress(0x400b));
        stop = session.StepOver(Second);
        Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 100).Reason); // the step is forgotten
    }

    [Fact]
    public void Steps_over_recursion_and_calls_not_taken()
    {
        // LD B,3 / CALL 4007h / JR $ / 4007: DEC B / CALL NZ,4007h / RET
        EmulatorSession session = Load(0x06, 0x03, 0xcd, 0x07, 0x40, 0x18, 0xfe, 0x05, 0xc4, 0x07, 0x40, 0xc9);
        session.StepInto();
        session.StepInto();
        session.StepInto();
        ushort stack = session.Core.Cpu.Registers.SP;
        Assert.Equal(0x400b, session.StepOver(Second).ProgramCounter);
        Assert.Equal(stack, session.Core.Cpu.Registers.SP);
        Assert.Equal(0, session.Core.Cpu.Registers.B);

        session.Core.Cpu.Registers.PC = 0x4008; // Z is set, so the call is not taken
        Assert.Equal(0x400b, session.StepOver(Second).ProgramCounter);
    }

    /// <summary>The routine takes its return address and an argument off the stack, then makes calls of its own.</summary>
    [Fact]
    public void Steps_over_and_out_of_a_routine_that_keeps_its_return_address_elsewhere()
    {
        // PUSH HL / CALL 4006h / JR $ / 4006: POP BC / POP HL / LD D,3 / 400A: PUSH DE / CALL 4015h / POP DE / DEC D / JR NZ,400Ah /
        // PUSH BC / RET / NOP / 4015: INC E / RET
        EmulatorSession session = Load(
            0xe5, 0xcd, 0x06, 0x40, 0x18, 0xfe, 0xc1, 0xe1, 0x16, 0x03, 0xd5, 0xcd, 0x15, 0x40, 0xd1, 0x15, 0x20, 0xf8,
            0xc5, 0xc9, 0x00, 0x1c, 0xc9);
        session.StepInto();
        ushort stack = session.Core.Cpu.Registers.SP;
        Assert.Equal(0x4004, session.StepOver(Second).ProgramCounter);
        Assert.Equal(stack + 2, session.Core.Cpu.Registers.SP);
        Assert.Equal(0, session.Core.Cpu.Registers.D);

        session.Core.Cpu.Registers.PC = 0x4000;
        session.StepInto();
        Assert.Equal(0x4006, session.StepInto().ProgramCounter);
        Assert.Equal(0x4004, session.StepOut(Second).ProgramCounter);
    }

    [Fact]
    public void Steps_over_a_block_copy_as_one_instruction()
    {
        // LD HL,4000h / LD DE,5000h / LD BC,1000 / LDIR / JR $
        EmulatorSession session = Load(0x21, 0x00, 0x40, 0x11, 0x00, 0x50, 0x01, 0xe8, 0x03, 0xed, 0xb0, 0x18, 0xfe);
        session.StepInto();
        session.StepInto();
        session.StepInto();

        Assert.Equal(0x4009, session.StepInto().ProgramCounter);
        Assert.Equal(999, session.Core.Cpu.Registers.BC);
        Assert.Equal(0x400b, session.StepOver(Second).ProgramCounter);
        Assert.Equal(0, session.Core.Cpu.Registers.BC);
    }

    [Fact]
    public void An_instruction_that_reads_its_own_last_byte_is_a_read()
    {
        EmulatorSession session = Load(0x3a, 0x02, 0x40, 0x18, 0xfe); // LD A,(4002h) / JR $
        session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.MemoryRead, Address = new TvcAddress(0x4002) });

        Assert.Equal(DebugStopReason.Breakpoint, session.Run(Second / 100).Reason);
        Assert.Equal(0x40, session.Core.Cpu.Registers.A);
    }

    [Fact]
    public void A_repeating_instruction_hits_its_breakpoint_once()
    {
        // LD HL,4000h / LD DE,5000h / LD BC,1000 / LDIR / JR $
        EmulatorSession session = Load(0x21, 0x00, 0x40, 0x11, 0x00, 0x50, 0x01, 0xe8, 0x03, 0xed, 0xb0, 0x18, 0xfe);
        Breakpoint breakpoint = session.Debugger.AddExecute(new TvcAddress(0x4009));

        Assert.Equal(DebugStopReason.Breakpoint, session.Run(Second).Reason);
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 10).Reason);
        Assert.Equal(1, breakpoint.HitCount);
    }

    /// <summary>An interrupt that waits behind DI comes right after the instruction that follows EI.</summary>
    [Fact]
    public void Steps_over_an_interrupt_that_follows_the_instruction()
    {
        using EmulatorSession session = BootedSession();
        DebugStop Step(Func<DebugStop> step)
        {
            // CALL 4006h / JR $ / NOP / 4006: DI / LD BC,0 / DEC BC / LD A,B / OR C / JR NZ,400Ah / EI / RET
            byte[] program = [0xcd, 0x06, 0x40, 0x18, 0xfe, 0x00, 0xf3, 0x01, 0x00, 0x00, 0x0b, 0x78, 0xb1, 0x20, 0xfb, 0xfb, 0xc9];
            session.Core.Memory.Load(program, Program);
            session.Core.Cpu.Registers.PC = Program;
            session.Core.Cpu.Registers.SP = 0x7f00;

            return step();
        }

        DebugStop AtReturn() => session.RunTo(new TvcAddress(0x4010), Second);

        // The return is one instruction with an interrupt behind it.
        Assert.Equal(DebugStopReason.AddressReached, Step(AtReturn).Reason);
        Assert.Equal(0x0038, session.StepInto().ProgramCounter);
        Step(AtReturn);
        Assert.Equal(0x4003, session.StepOver(Second).ProgramCounter);

        // The interrupt comes when the called routine returns.
        Assert.Equal(0x4003, Step(() => session.StepOver(Second)).ProgramCounter);
        Assert.Equal(0x7f00, session.Core.Cpu.Registers.SP);
        Step(AtReturn);
        Assert.Equal(0x4003, session.StepOut(Second).ProgramCounter);
    }

    [Fact]
    public void A_run_has_a_limit_and_can_be_cancelled()
    {
        EmulatorSession session = Load(0x18, 0xfe);
        ulong before = session.Core.TotalTStates;
        Assert.Equal(DebugStopReason.LimitReached, session.Run(1000).Reason);
        Assert.InRange(session.Core.TotalTStates - before, 1000ul, 1030ul);

        // Without interrupts HALT never ends; the limit does.
        session = Load(0xf3, 0x76);
        session.StepInto();
        Assert.Equal(DebugStopReason.LimitReached, session.StepOver(Second / 10).Reason);

        using var cancellation = new CancellationTokenSource(100);
        Assert.Equal(DebugStopReason.Cancelled, session.Run(ulong.MaxValue, cancellation.Token).Reason);
    }

    [Fact]
    public void Runs_to_an_address()
    {
        EmulatorSession session = Load(0x3c, 0x3c, 0x3c, 0x18, 0xfb);
        DebugStop stop = session.RunTo(new TvcAddress(2, TvcBank.U1), Second);
        Assert.Equal(DebugStopReason.AddressReached, stop.Reason);
        Assert.Equal(0x4002, stop.ProgramCounter);
        Assert.Equal(DebugStopReason.LimitReached, session.Run(Second / 100).Reason);
    }

    /// <summary>
    /// The prompt loop of the ROM uses RST 30h with data, HALT, block copies and interrupts. Stepping over must always
    /// come back to the same stack level, after the data if there is any.
    /// </summary>
    [Fact]
    public void Steps_over_everything_the_rom_does_at_the_prompt()
    {
        using EmulatorSession session = BootedSession();
        session.TypeKeys(HostKey.P, HostKey.R, HostKey.I, HostKey.N, HostKey.T, HostKey.D7, HostKey.Return);
        var random = new Random(1);
        int systemCalls = 0;
        for (int i = 0; i < 20_000; i++)
        {
            if (random.Next(3) == 0)
            {
                session.StepInto(); // goes down into the ROM's calls and into interrupts
                continue;
            }

            Z80At(session, out ushort pc, out ushort stack);
            byte opcode = session.Core.Memory.Peek(pc);
            DebugStop stop = session.StepOver(5 * Second);
            if (stop.Reason == DebugStopReason.LimitReached && ScreenHas(session, " 7 "))
            {
                break; // everything is typed and printed; this call waits for the next line
            }

            Assert.True(stop.Reason == DebugStopReason.StepCompleted, $"step {i} at {pc:X4}: {stop}");
            Assert.False(stop.ProgramCounter == 0x38, $"step {i} at {pc:X4} ended in the interrupt handler");
            if (opcode == 0xf7)
            {
                systemCalls++;
                Assert.Equal(pc + 2, stop.ProgramCounter);
                Assert.Equal(stack, session.Core.Cpu.Registers.SP);
            }
            else if (opcode == 0xcd && stop.ProgramCounter != pc + 3)
            {
                Assert.True(session.Core.Cpu.Registers.SP >= stack, $"CALL at {pc:X4}");
            }
        }

        Assert.True(systemCalls > 0);
        session.Run(2 * Second);
        Assert.True(ScreenHas(session, " 7 "));
    }

    [Fact]
    public void Debugging_does_not_change_what_the_machine_does()
    {
        string plain = Play(_ => { });
        string watched = Play(session =>
        {
            session.Debugger.TraceCapacity = 1000;
            foreach (BreakpointKind kind in Enum.GetValues<BreakpointKind>())
            {
                session.Debugger.Add(new Breakpoint
                {
                    Kind = kind,
                    Length = kind == BreakpointKind.Execute ? 0x100 : 0x10000,
                    Number = kind == BreakpointKind.PortWrite ? 0x02 : 0x58,
                    LogMessage = "{PC} {[HL]}"
                });
            }
        });

        Assert.Equal(plain, watched);

        static string Play(Action<EmulatorSession> prepare)
        {
            using EmulatorSession session = BootedSession();
            prepare(session);
            session.TypeKeys(HostKey.P, HostKey.R, HostKey.I, HostKey.N, HostKey.T, HostKey.D7, HostKey.Return);
            session.Run(PortableTvcCore.CpuClock);
            Assert.Equal(session.Debugger.IsActive, session.Debugger.Breakpoints.Count > 0);
            Assert.DoesNotContain(session.Debugger.Breakpoints, b => b.HitCount == 0);
            PortableTvcCore core = session.Core;

            return string.Join(' ', core.TotalTStates, core.Cpu.Registers.PC, core.Diagnostics.TotalInstructions,
                TvcTestMachine.Hash(core.Memory.Snapshot().Span), TvcTestMachine.Hash(core.RenderFrame().Int32Pixels));
        }
    }

    [Fact]
    public void Trace_keeps_the_newest_instructions()
    {
        EmulatorSession session = Load(0x3c, 0x3c, 0x3c, 0x18, 0xfb); // 3 x INC A / JR 4000h
        session.Debugger.TraceCapacity = 5;
        for (int i = 0; i < 7; i++)
        {
            session.StepInto();
        }

        IReadOnlyList<TraceEntry> trace = session.Debugger.GetTrace();

        Assert.Equal([0x4002, 0x4003, 0x4000, 0x4001, 0x4002], trace.Select(t => (int)t.PC));
        Assert.Equal([2, 3, 3, 4, 5], trace.Select(t => t.AF >> 8));
        Assert.Equal(new TvcAddress(2, TvcBank.U1), trace[0].Location);
        Assert.Equal(0xfb183cu, trace[0].Bytes & 0xffffff);
        Assert.Equal([0x4001, 0x4002], session.Debugger.GetTrace(2).Select(t => (int)t.PC));
    }

    [Fact]
    public void The_trace_tells_the_registers_each_instruction_changed()
    {
        // LD BC,1234h / EX AF,AF' / PUSH BC / IM 2 / EI / NOP / LD A,0
        EmulatorSession session = Load(0x01, 0x34, 0x12, 0x08, 0xc5, 0xed, 0x5e, 0xfb, 0x00, 0x3e, 0x00);
        session.Core.Cpu.Registers._AF_ = 0x3344;
        session.Debugger.TraceCapacity = 10;
        for (int i = 0; i < 7; i++)
        {
            session.StepInto();
        }

        IReadOnlyList<TraceEntry> trace = [.. session.Debugger.GetTrace(), session.Debugger.GetNextTraceEntry()];
        string[] changes = [.. trace.Zip(trace.Skip(1), (before, after) => string.Join(' ', TraceEntry.GetChanges(before, after)))];

        Assert.Equal(["BC", "A F AF'", "SP", "IM", "IFF", "", "A"], changes);
    }

    [Fact]
    public void Heat_tells_what_the_program_did_with_each_byte()
    {
        EmulatorSession session = Load(0x3a, 0x00, 0x50, 0x32, 0x01, 0x50); // LD A,(5000h) / LD (5001h),A
        var heat = new MemoryHeat();
        session.Debugger.Heat = heat;
        session.StepInto();
        session.StepInto();
        uint frame = session.Core.Video.FrameCounter;
        MemoryAccessKind Kind(ushort address) => heat.Get(new TvcAddress((ushort)(address & 0x3fff), TvcBank.U1), frame).Kind;

        Assert.All(Enumerable.Range(0x4000, 6), address => Assert.Equal(MemoryAccessKind.Execute, Kind((ushort)address)));
        Assert.Equal(MemoryAccessKind.Read, Kind(0x5000));
        Assert.Equal(MemoryAccessKind.Write, Kind(0x5001));
        Assert.Equal(MemoryAccessKind.None, Kind(0x5002));
        Assert.Equal(0u, heat.Get(new TvcAddress(0x1001, TvcBank.U1), frame).Age);

        session.Debugger.Heat = null;
        Assert.False(session.Debugger.IsActive);
    }

    [Fact]
    public void An_interrupt_after_an_instruction_is_not_counted_as_its_change()
    {
        using EmulatorSession session = BootedSession();
        session.Debugger.TraceCapacity = 100_000;
        session.RunFrames(3);
        IReadOnlyList<TraceEntry> trace = session.Debugger.GetTrace();
        int[] interrupted = [.. Enumerable.Range(0, trace.Count - 1).Where(i => trace[i + 1].Interrupts != trace[i].Interrupts)];

        Assert.NotEmpty(interrupted);
        Assert.All(interrupted, i =>
        {
            Assert.Equal(0, trace[i + 1].Iff & 1); // the interrupt switched them off
            Assert.DoesNotContain("IFF", TraceEntry.GetChanges(trace[i], trace[i + 1]));
            Assert.DoesNotContain("SP", TraceEntry.GetChanges(trace[i], trace[i + 1]));
        });
    }

    [Fact]
    public void A_running_session_stops_at_a_breakpoint_and_can_go_on()
    {
        using EmulatorSession session = BootedSession();
        using var stopped = new SemaphoreSlim(0);
        DebugStop? last = null;
        bool wasRunning = true;
        session.DebugStopped += stop =>
        {
            last = stop;
            wasRunning = session.IsRunning;
            stopped.Release();
        };
        Breakpoint breakpoint = session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.Interrupt });
        for (int i = 0; i < 2; i++)
        {
            session.Start();
            Assert.True(stopped.Wait(TimeSpan.FromSeconds(30)));
            Assert.Same(breakpoint, last!.Breakpoint);
            Assert.False(wasRunning);
            Assert.Equal(last.TotalTStates, session.Core.TotalTStates);
        }

        session.Debugger.RemoveAll();
        session.Start();
        Assert.Throws<InvalidOperationException>(() => session.StepInto());
        Assert.False(stopped.Wait(300));
        session.Stop();
        Assert.False(stopped.Wait(100)); // stopping by hand is not a debugger stop
    }

    private static void Z80At(EmulatorSession session, out ushort pc, out ushort sp)
    {
        pc = session.Core.Cpu.Registers.PC;
        sp = session.Core.Cpu.Registers.SP;
    }

    private static bool ScreenHas(EmulatorSession session, string text) =>
        System.Text.Encoding.Latin1.GetString(session.Core.Memory.Snapshot().Span.Slice(0x0100, 64 * 24)).Contains(text);

    private static EmulatorSession BootedSession()
    {
        var session = new EmulatorSession { FastBootEnabled = true };
        session.ColdReset();
        session.CompleteFastBoot();

        return session;
    }

    /// <summary>A program at 4000h, with interrupts off and the stack at 7F00h.</summary>
    private static EmulatorSession Load(params byte[] program)
    {
        var session = new EmulatorSession();
        session.Core.Memory.Load(program, Program);
        session.Core.Cpu.Registers.PC = Program;
        session.Core.Cpu.Registers.SP = 0x7f00;
        session.Core.Cpu.Registers.AF = 0;
        session.Core.Cpu.Registers.BC = 0;

        return session;
    }
}
