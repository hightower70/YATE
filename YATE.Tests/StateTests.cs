using System.Diagnostics;
using System.Runtime.InteropServices;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;
using YATE.Expansion.KiloCart;
using YATE.Expansion.MegaCart;
using YATE.Expansion.MultiCart;
using Xunit;

namespace YATE.Tests;

/// <summary>Saved states and going back in time.</summary>
public sealed class StateTests
{
    private const ushort Program = 0x4000;
    private const ulong Second = PortableTvcCore.CpuClock;

    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12, 0)]
    [InlineData(PortableTvcRomVersion.Basic22, 0)]
    [InlineData(PortableTvcRomVersion.Basic22, 12345)] // in the middle of a frame
    public void Loading_a_state_repeats_the_run_exactly(PortableTvcRomVersion rom, int instructions)
    {
        var machine = new TvcTestMachine(rom);
        machine.BootToPrompt();
        machine.TypeLine("print 42");
        SoundTests.StartTone(machine, pitch: 3652);
        for (int i = 0; i < instructions; i++)
        {
            machine.Core.StepInstruction();
        }

        byte[] state = MachineStateFile.Save(machine.Core);
        string first = RunOn(machine);
        machine.TypeLine("cls");
        MachineStateFile.Load(machine.Core, state);
        string second = RunOn(machine);
        var other = new TvcTestMachine(rom);
        MachineStateFile.Load(other.Core, state);

        Assert.Equal(first, second);
        Assert.Equal(first, RunOn(other));

        static string RunOn(TvcTestMachine machine)
        {
            machine.ClearAudio();
            machine.RunFrames(2);
            machine.TypeLine("print 7");

            return $"{machine.MemoryHash} {machine.FrameHash} {machine.AudioHash} {Values(machine.Core)}";
        }
    }

    [Fact]
    public void A_state_keeps_the_stopped_picture()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        string picture = Picture(machine.Core.RenderFrame());

        byte[] state = MachineStateFile.Save(machine.Core);
        var other = new PortableTvcCore();
        MachineStateFile.Load(other, state);

        Assert.Equal(picture, Picture(other.RenderFrame()));
        Assert.Equal(picture, Picture(other.Video.GetCompletedFrame()));
    }

    [Theory]
    [InlineData("HBM")]
    [InlineData("KiloCart")]
    [InlineData("MegaCart")]
    [InlineData("MultiCart")]
    public void Memory_cards_are_part_of_the_state(string name)
    {
        PortableTvcCore core = CreateCore(name);
        Change(1);
        byte[] state = MachineStateFile.Save(core);
        byte[] expected = core.Memory.Snapshot().ToArray();
        Change(2);
        Assert.NotEqual(expected, core.Memory.Snapshot().ToArray());

        MachineStateFile.Load(core, state);
        Assert.Equal(expected, core.Memory.Snapshot().ToArray());

        PortableTvcCore other = CreateCore(name);
        MachineStateFile.Load(other, state);
        Assert.Equal(expected, other.Memory.Snapshot().ToArray());

        void Change(byte value)
        {
            if (name == "HBM")
            {
                core.Ports.Write(0x02, 0xb0); // U2 in page 2, U3 in page 3
                core.Memory.Write(0x8000, value);
                core.Memory.Write(0xc000, value);
                return;
            }

            core.Ports.Write(0x02, 0x00);
            core.Memory.Read((ushort)(0xfffc + value));
            core.Memory.Write(0xfc00, value);
            core.Memory.Write(0xc000, (byte)(0x40 | value)); // on the MultiCart: a page of its RAM
            core.Memory.Write(0xc100, value);
        }
    }

    [Fact]
    public void A_state_does_not_take_back_programmed_flash()
    {
        PortableTvcCore core = CreateCore("MultiCart");
        core.Ports.Write(0x02, 0x00);
        byte[] state = MachineStateFile.Save(core);
        core.Memory.Write(0xc000, 0x01); // the page with 5555h and, at 2AAAh, page 0
        Flash(0x5555, 0xaa);
        Flash(0x2aaa, 0x55);
        Flash(0x5555, 0xa0);
        Flash(0x0100, 0x12);
        byte[] before = core.Memory.Snapshot().ToArray();
        string values = Values(core);

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(core, state));

        Assert.Contains("flash", error.Message);
        Assert.Equal(before, core.Memory.Snapshot().ToArray());
        Assert.Equal(values, Values(core));

        void Flash(int address, byte value)
        {
            core.Memory.Write(0xc000, (byte)(0x80 | address >> 14)); // the register moves to 2000h, out of the way
            core.Memory.Write((ushort)(0xc000 + (address & 0x3fff)), value);
            core.Memory.Write(0xe000, 0x00);
        }
    }

    [Fact]
    public void Wrong_files_are_refused_and_change_nothing()
    {
        var core = new PortableTvcCore();
        core.RunFrame();
        byte[] state = MachineStateFile.Save(core);
        core.RunFrame();
        string values = Values(core);

        Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(core, []));
        Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(core, new byte[1000]));
        Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(core, state[..^10]));
        for (int i = 0; i < state.Length; i += 97)
        {
            byte[] damaged = (byte[])state.Clone();
            damaged[i] ^= 0x10;
            Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(core, damaged));
        }

        Assert.Equal(values, Values(core));

        var other = new PortableTvcCore();
        other.Memory.HardwareVersion = PortableTvcHardwareVersion.Tvc64kPlus;
        Assert.Contains("TVC 64K+", Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(other, state)).Message);
        other = new PortableTvcCore();
        other.Memory.LoadRom(PortableRomSet.Load(PortableTvcRomVersion.Basic12));
        Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(other, state));
        Assert.Throws<InvalidDataException>(() => MachineStateFile.Load(CreateCore("HBM"), state));
    }

    [Fact]
    public void A_card_without_a_state_is_named()
    {
        var session = new EmulatorSession();
        session.Core.Expansions.SetInstalledExpansions([new CardWithoutState()]);
        session.History.IsEnabled = true;
        session.RunFrames(3);

        Assert.Contains("Stateless Card", Assert.Throws<NotSupportedException>(() => session.SaveState()).Message);
        Assert.Contains("Stateless Card", session.History.Obstacle);
        Assert.Equal(DebugStopReason.HistoryStart, session.StepBack().Reason);
    }

    [Fact]
    public void Stepping_back_passes_through_the_same_states()
    {
        EmulatorSession session = BootedSession(PortableTvcRomVersion.Basic22);
        session.TypeKeys(HostKey.P, HostKey.R, HostKey.D1);
        session.RunFrames(40);
        var states = new List<string>();
        for (int i = 0; i < 300; i++)
        {
            states.Add(Values(session.Core));
            session.StepInto();
        }

        for (int i = states.Count - 1; i >= 0; i -= 7)
        {
            session.StepBack();
            Assert.Equal(states[i], Values(session.Core));
            for (int more = 0; more < 6 && i > 6; more++)
            {
                session.StepBack();
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Any_moment_of_a_session_with_keys_and_joystick_can_be_reached_again(bool stretching)
    {
        EmulatorSession session = BootedSession(PortableTvcRomVersion.Basic22);
        session.Core.ClockStretchingEnabled = stretching;
        var joystick = new FakeJoystick();
        session.Core.Joystick1.Configure(
            new PortableTvcJoystickSettings { DeviceIndex = 0, FireChannel = HostJoystickChannel.Button1 }, joystick);
        var moments = new List<(ulong Clock, string Values)>();
        for (int i = 0; i < 40; i++)
        {
            session.TypeKeys(HostKey.A + i % 26);
            joystick.Pressed = i % 3 == 0;
            session.RunFrames(7);
            if (i == 20)
            {
                session.Core.Memory.Poke(new TvcAddress(0x3000), 0x55); // a change from outside
            }

            session.StepInto();
            moments.Add((session.History.Position, Values(session.Core)));
        }

        foreach ((ulong clock, string values) in moments.OrderBy(moment => moment.Values)) // in any order
        {
            session.GoTo(clock);
            Assert.Equal(clock, session.History.Position);
            Assert.Equal(values, Values(session.Core));
        }

        // From a moment in the past the machine goes its own way, and the old future is gone.
        session.GoTo(moments[10].Clock);
        Assert.Equal(moments[^1].Clock, session.History.End);
        session.TypeKeys(HostKey.X);
        session.RunFrames(3);
        Assert.Equal(session.History.Position, session.History.End);
        string now = Values(session.Core);
        ulong present = session.History.Position;
        session.GoTo(moments[9].Clock);
        Assert.Equal(moments[9].Values, Values(session.Core));
        session.GoTo(present);
        Assert.Equal(now, Values(session.Core));
    }

    [Fact]
    public void History_goes_back_past_resets_loaded_states_and_edits()
    {
        EmulatorSession session = BootedSession(PortableTvcRomVersion.Basic22);
        session.RunFrames(10);
        byte[] state = session.SaveState();
        session.RunFrames(10);
        string beforeReset = Values(session.Core);
        ulong clock = session.History.Position;
        session.Reset();
        session.RunFrames(10);
        session.LoadState(state);
        session.RunFrames(2);
        session.Core.Cpu.Registers.HL ^= 0xffff;
        string beforeEdit = Values(session.Core);

        session.StepBack();
        session.RunFrames(1);
        Assert.NotEqual(beforeEdit, Values(session.Core));
        session.GoTo(clock);

        Assert.Equal(beforeReset, Values(session.Core));
    }

    [Fact]
    public void History_keeps_the_last_seconds_only()
    {
        var session = new EmulatorSession();
        session.History.IsEnabled = true;
        session.History.Seconds = 2;
        session.RunFrames(300);

        Assert.InRange(session.History.End - session.History.Start, 2 * Second, 3 * Second);
        session.GoTo(0);
        Assert.Equal(session.History.Start, session.History.Position);
        Assert.Equal(DebugStopReason.HistoryStart, session.StepBack().Reason);
    }

    [Fact]
    public void Running_back_finds_the_last_write()
    {
        // 4000 LD HL,5000h / 4003 INC (HL) / 4004 LD B,0 / 4006 DJNZ 4006h / 4008 JR 4003h
        EmulatorSession session = Load(0x21, 0x00, 0x50, 0x34, 0x06, 0x00, 0x10, 0xfe, 0x18, 0xf9);
        session.Run(3 * Second + 500);
        byte value = session.Core.Memory.Peek(0x5000);
        ulong now = session.Core.TotalTStates;
        Breakpoint breakpoint = session.Debugger.Add(new Breakpoint { Kind = BreakpointKind.MemoryWrite, Address = new TvcAddress(0x5000) });
        for (int i = 0; i < 3; i++)
        {
            DebugStop stop = session.RunBack();

            Assert.Equal(DebugStopReason.Breakpoint, stop.Reason);
            Assert.Same(breakpoint, stop.Breakpoint);
            Assert.Equal(0x4003, stop.InstructionAddress);
            Assert.Equal(value - i, stop.Access!.Value.Value);
            Assert.Equal((byte)(value - i), session.Core.Memory.Peek(0x5000));
            Assert.True(stop.TotalTStates < now);
            now = stop.TotalTStates;
        }

        Assert.Equal(0, breakpoint.HitCount);
        session.Debugger.RemoveAll();
        Assert.Equal(DebugStopReason.HistoryStart, session.RunBack().Reason);
        Assert.Equal(Program, session.Core.Cpu.Registers.PC);
    }

    [Fact]
    public void Running_back_over_a_minute_is_quick_and_can_be_given_up()
    {
        EmulatorSession session = BootedSession(PortableTvcRomVersion.Basic22);
        session.RunFrames(60 * 50);
        string now = Values(session.Core);
        // Given up after 0.1 s by a thread of its own: a timer of the thread pool can come too late, after the whole run
        // back, when the test suite keeps the pool busy.
        using var cancellation = new CancellationTokenSource();
        var giveUp = new Thread(() =>
        {
            Thread.Sleep(100);
            cancellation.Cancel();
        });
        giveUp.Start();
        Assert.Throws<OperationCanceledException>(() => session.RunBack(cancellation.Token));
        giveUp.Join();
        Assert.Equal(now, Values(session.Core));

        Stopwatch time = Stopwatch.StartNew();
        Assert.Equal(DebugStopReason.HistoryStart, session.RunBack().Reason);
        Assert.InRange(time.Elapsed.TotalSeconds, 0, 20);
    }

    [Fact]
    public void Stepping_back_over_a_call_goes_to_the_call()
    {
        // 4000 CALL 4010h / 4003 LD B,1 / 4005 PUSH BC / 4006 POP DE / 4007 JR $; 4010 LD A,3 / 4012 DEC A / 4013 JR NZ,4012h / 4015 RET
        EmulatorSession session = Load(
            0xcd, 0x10, 0x40, 0x06, 0x01, 0xc5, 0xd1, 0x18, 0xfe, 0, 0, 0, 0, 0, 0, 0, 0x3e, 0x03, 0x3d, 0x20, 0xfd, 0xc9);
        session.RunTo(new TvcAddress(0x4007), Second);
        Assert.Equal(0x4006, session.StepBack(over: true).ProgramCounter);
        Assert.Equal(0x4005, session.StepBack(over: true).ProgramCounter);
        Assert.Equal(0x4003, session.StepBack(over: true).ProgramCounter);

        Assert.Equal(0x4000, session.StepBack(over: true).ProgramCounter);
        session.RunTo(new TvcAddress(0x4003), Second);
        DebugStop stop = session.StepBack();
        Assert.Equal(0x4015, stop.ProgramCounter);
        Assert.Equal(0x4013, stop.InstructionAddress);
    }

    [Fact]
    public void Stepping_back_over_a_routine_that_keeps_its_return_address_elsewhere_goes_to_the_call()
    {
        // 4000 PUSH HL / CALL 4006h / JR $ / 4006: POP BC / POP HL / LD D,3 / 400A: PUSH DE / CALL 4015h / POP DE / DEC D / JR NZ,400Ah /
        // PUSH BC / RET / NOP / 4015: INC E / RET
        EmulatorSession session = Load(
            0xe5, 0xcd, 0x06, 0x40, 0x18, 0xfe, 0xc1, 0xe1, 0x16, 0x03, 0xd5, 0xcd, 0x15, 0x40, 0xd1, 0x15, 0x20, 0xf8,
            0xc5, 0xc9, 0x00, 0x1c, 0xc9);
        session.RunTo(new TvcAddress(0x4004), Second);
        Assert.Equal(0x4001, session.StepBack(over: true).ProgramCounter);
        Assert.Equal(0x4000, session.StepBack(over: true).ProgramCounter);
    }

    [Fact]
    public void Stepping_back_over_a_call_with_data_behind_it_goes_to_the_call()
    {
        // 4000 NOP / CALL 4008h / DB 1,2 / JR $ / 4008: EX (SP),HL / INC HL / INC HL / EX (SP),HL / LD BC,4012h / PUSH BC / RET (a jump) / NOP / 4012: RET
        EmulatorSession session = Load(
            0x00, 0xcd, 0x08, 0x40, 0x01, 0x02, 0x18, 0xfe, 0xe3, 0x23, 0x23, 0xe3, 0x01, 0x12, 0x40, 0xc5, 0xc9, 0x00, 0xc9);
        session.RunTo(new TvcAddress(0x4006), Second);
        Assert.Equal(0x4001, session.StepBack(over: true).ProgramCounter);
        Assert.Equal(0x4000, session.StepBack(over: true).ProgramCounter);
    }

    [Fact]
    public void Stepping_back_over_a_recursive_call_longer_than_a_snapshot_goes_to_the_first_call()
    {
        // 4000 LD B,8 / CALL 4007h / JR $ / 4007: LD DE,0 / 400A: DEC DE / LD A,D / OR E / JR NZ,400Ah / DEC B / CALL NZ,4007h / RET
        EmulatorSession session = Load(
            0x06, 0x08, 0xcd, 0x07, 0x40, 0x18, 0xfe, 0x11, 0x00, 0x00, 0x1b, 0x7a, 0xb3, 0x20, 0xfb, 0x05, 0xc4, 0x07, 0x40, 0xc9);
        session.RunTo(new TvcAddress(0x4005), 10 * Second);
        Assert.Equal(0x4005, session.Core.Cpu.Registers.PC);
        Assert.True(session.Core.TotalTStates > 2 * Second);
        Assert.Equal(0x4002, session.StepBack(over: true).ProgramCounter);
        Assert.Equal(8, session.Core.Cpu.Registers.B);
    }

    [Fact]
    public void Going_back_does_not_print_again_and_shows_the_trace_of_the_way()
    {
        string file = Path.Combine(Path.GetTempPath(), $"yate-{Guid.NewGuid():N}.txt");
        try
        {
            // 4000 LD A,'A' / OUT (1),A / LD A,80h / OUT (6),A / XOR A / OUT (6),A / LD A,0Dh / OUT (1),A / LD A,80h / OUT (6),A / XOR A / OUT (6),A / JR $
            EmulatorSession session = Load(
                0x3e, 0x41, 0xd3, 0x01, 0x3e, 0x80, 0xd3, 0x06, 0xaf, 0xd3, 0x06,
                0x3e, 0x0d, 0xd3, 0x01, 0x3e, 0x80, 0xd3, 0x06, 0xaf, 0xd3, 0x06, 0x18, 0xfe);
            session.Debugger.TraceCapacity = 100;
            session.Core.Printer.StartLogging(file);
            session.RunFrames(2);
            session.GoTo(session.History.End - 1000);
            session.GoTo(session.History.Start + 1);
            Assert.Single(session.Debugger.GetTrace());
            session.GoTo(session.History.End);
            Assert.Equal(100, session.Debugger.GetTrace().Count);
            session.Core.Printer.StopLogging();

            Assert.Equal("A", File.ReadAllText(file).Trim());
        }
        finally
        {
            File.Delete(file);
        }
    }

    /// <summary>Everything that changes in a machine, as a hash.</summary>
    private static string Values(PortableTvcCore core)
    {
        StateArchive archive = StateArchive.ForSaving();
        core.SyncState(archive);

        return TvcTestMachine.Hash<byte>(archive.ToArray());
    }

    private static string Picture(HostVideoFrame frame) => TvcTestMachine.Hash<int>(frame.Int32Pixels);

    private static PortableTvcCore CreateCore(string card)
    {
        IExpansionFileSystem files = new PatternFiles();
        var core = new PortableTvcCore();
        if (card == "HBM")
        {
            core.Memory.HardwareVersion = PortableTvcHardwareVersion.Tvc32k;
        }

        core.Expansions.SetInstalledExpansions([card switch
        {
            "HBM" => new Hbm32kMemoryExpansion(),
            "KiloCart" => new KiloCartExpansion("rom", files),
            "MegaCart" => new MegaCartExpansion("rom", files),
            _ => new MultiCartExpansion("rom", "rom", 0, false, files)
        }]);

        return core;
    }

    private static EmulatorSession BootedSession(PortableTvcRomVersion rom)
    {
        var session = new EmulatorSession { FastBootEnabled = true };
        session.Core.Memory.LoadRom(PortableRomSet.Load(rom));
        session.ColdReset();
        session.CompleteFastBoot();
        session.History.IsEnabled = true;

        return session;
    }

    private static EmulatorSession Load(params byte[] program)
    {
        var session = new EmulatorSession();
        session.Core.Memory.Load(program, Program);
        session.Core.Cpu.Registers.PC = Program;
        session.Core.Cpu.Registers.SP = 0x7f00;
        session.History.IsEnabled = true;

        return session;
    }

    private sealed class CardWithoutState : IPortableTvcExpansion
    {
        public string Id => "Stateless";
        public string DisplayName => "Stateless Card";
        public void Install(PortableTvcCore core) { }
        public void Remove(PortableTvcCore core) { }
    }
}
