using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using Xunit;

namespace YATE.Tests;

/// <summary>The waits of the CPU for the video memory, and the profiler, which counts time.</summary>
public sealed class TimingTests
{
    private const ushort Program = 0x4000;
    private const ushort Data = 0x9000; // video memory in page 2

    /// <summary>
    /// The bus cycles of each instruction, from the Z80 manual: O is an opcode, M is the memory at HL, IX or SP, I is
    /// internal work and a plain number reads the rest of the instruction. The expected time is counted with the other way to write the rule, that of ep128emu.
    /// </summary>
    [Theory]
    [InlineData("7E", "O4 M3")]                         // LD A,(HL)
    [InlineData("77", "O4 M3")]                         // LD (HL),A
    [InlineData("34", "O4 M4 M3")]                      // INC (HL)
    [InlineData("C5", "O5 M3 M3")]                      // PUSH BC
    [InlineData("DDE5", "O4 O5 M3 M3")]                 // PUSH IX
    [InlineData("C5 C1", "O5 M3 M3 O4 M3 M3")]          // PUSH BC, POP BC
    [InlineData("E3", "O4 M3 M4 M3 M5")]                // EX (SP),HL
    [InlineData("DDE3", "O4 O4 M3 M4 M3 M5")]           // EX (SP),IX
    [InlineData("CB46", "O4 O4 M4")]                    // BIT 0,(HL)
    [InlineData("CBC6", "O4 O4 M4 M3")]                 // SET 0,(HL)
    [InlineData("DD7E05", "O4 O4 3 I5 M3")]              // LD A,(IX+5)
    [InlineData("DD7705", "O4 O4 3 I5 M3")]              // LD (IX+5),A
    [InlineData("DD3605AA", "O4 O4 3 5 M3")]            // LD (IX+5),AAh
    [InlineData("DD3405", "O4 O4 3 I5 M4 M3")]           // INC (IX+5)
    [InlineData("DDCB0546", "O4 O4 3 5 M4")]            // BIT 0,(IX+5)
    [InlineData("DDCB05C6", "O4 O4 3 5 M4 M3")]         // SET 0,(IX+5)
    [InlineData("ED67", "O4 O4 M3 I4 M3")]              // RRD
    [InlineData("22 00 90", "O4 3 3 M3 M3")]            // LD (9000h),HL
    [InlineData("CD 03 40 E1", "O4 3 4 M3 M3 O4 M3 M3")] // CALL 4003h, POP HL
    [InlineData("00", "O4")]
    public void The_cpu_waits_for_its_turn_at_the_video_memory(string code, string cycles)
    {
        byte[] program = Convert.FromHexString(code.Replace(" ", string.Empty));
        for (int phase = 0; phase < 4; phase++)
        {
            foreach (bool codeInVideoMemory in new[] { false, true })
            {
                if (codeInVideoMemory && code.StartsWith("CD"))
                {
                    continue;
                }

                PortableTvcCore core = CreateCore(stretching: true);
                ushort start = codeInVideoMemory ? (ushort)0x8000 : Program;
                core.Memory.Load(program, start);
                core.Cpu.Registers.PC = start;
                core.Cpu.TotalTState += (ulong)phase;
                ulong before = core.TotalTStates;
                while (core.Cpu.Registers.PC != start + program.Length)
                {
                    core.StepInstruction();
                }

                int expected = ExpectedHalves(cycles, (int)(before % 2) * 2, codeInVideoMemory) / 2;
                Assert.Equal(expected, (int)(core.TotalTStates - before));
            }
        }
    }

    [Theory]
    [InlineData(new byte[] { 0x3a, 0x00, 0x80 }, 0x4000, 14)] // LD A,(8000h): 13 T-states without waits
    [InlineData(new byte[] { 0x00 }, 0x8000, 6)]              // NOP in video memory
    [InlineData(new byte[] { 0x00 }, 0x4000, 4)]              // NOP in RAM
    public void Repeated_instructions_settle_at_a_steady_time(byte[] instruction, int address, int expected)
    {
        PortableTvcCore core = CreateCore(stretching: true);
        core.Memory.Load(Enumerable.Repeat(instruction, 200).SelectMany(bytes => bytes).ToArray(), (ushort)address);
        core.Cpu.Registers.PC = (ushort)address;
        for (int i = 0; i < 20; i++)
        {
            core.StepInstruction();
        }

        ulong start = core.TotalTStates;
        for (int i = 0; i < 100; i++)
        {
            core.StepInstruction();
        }

        Assert.Equal(expected * 100, (int)(core.TotalTStates - start));
    }

    [Fact]
    public void The_operating_system_works_with_waits_and_loses_time()
    {
        ulong BootTime(bool stretching)
        {
            var machine = new TvcTestMachine();
            machine.Core.ClockStretchingEnabled = stretching;
            machine.BootToPrompt();
            machine.TypeLine("print 42");
            Assert.Contains(machine.ReadScreen(), row => row.Trim() == "42");

            return machine.Core.Diagnostics.TotalInstructions;
        }

        Assert.InRange((double)BootTime(true) / BootTime(false), 0.5, 0.999); // fewer instructions in the same time
    }

    [Fact]
    public void Profiler_finds_the_slow_routine()
    {
        // 4000 main: CALL 4010h / CALL 4020h / JR 4000h; 4010 slow: LD B,0 / 4012 slow.loop: DJNZ $ / RET; 4020 quick: RET
        var session = new EmulatorSession();
        session.Core.Memory.Load([0xf3, 0xcd, 0x10, 0x40, 0xcd, 0x20, 0x40, 0x18, 0xf8], Program);
        session.Core.Memory.Load([0x06, 0x00, 0x10, 0xfe, 0xc9], 0x4010);
        session.Core.Memory.Load([0xc9], 0x4020);
        session.Core.Cpu.Registers.PC = Program;
        session.Core.Cpu.Registers.SP = 0x7f00;
        foreach ((string name, ushort address) in new[] { ("main", (ushort)0x4000), ("slow", (ushort)0x4010), ("slow.loop", (ushort)0x4012), ("quick", (ushort)0x4020) })
        {
            session.Debugger.Symbols.Add(new Symbol(name, address, null, "program", string.Empty));
        }

        session.Debugger.IsProfiling = true;
        ulong start = session.Core.TotalTStates;
        session.RunFrames(20);
        session.Debugger.IsProfiling = false;
        ulong elapsed = session.Core.TotalTStates - start;
        session.RunFrames(20);
        Profiler profiler = session.Debugger.Profiler;
        IReadOnlyList<ProfileEntry> routines = profiler.GetEntries(10, session.Debugger.Symbols.CreateRoutineLookup());

        Assert.Equal(elapsed, profiler.TotalTStates);
        Assert.Equal(["slow", "main", "quick"], routines.Select(routine => routine.Name));
        Assert.Equal(new TvcAddress(0x0010, TvcBank.U1), routines[0].Location);
        Assert.InRange(routines[0].Percent, 97, 99.9);
        Assert.Equal(elapsed, routines.Aggregate(0ul, (sum, routine) => sum + routine.TStates));
        ProfileEntry loop = profiler.GetEntries(1)[0];
        Assert.Equal(new TvcAddress(0x0012, TvcBank.U1), loop.Location);
        Assert.InRange(loop.TStates, 12.9 * loop.Instructions, 13.0 * loop.Instructions);
        profiler.Clear();
        Assert.Empty(profiler.GetEntries(10));
    }

    private static PortableTvcCore CreateCore(bool stretching)
    {
        var core = new PortableTvcCore { ClockStretchingEnabled = stretching };
        core.Ports.Write(0x02, 0x50); // SYS in page 3, video memory in page 2
        core.Cpu.Registers.HL = Data;
        core.Cpu.Registers.IX = Data;
        core.Cpu.Registers.SP = Data;

        return core;
    }

    /// <summary>Half T-states of an instruction; phase 0 is the start of the CPU's turn.</summary>
    private static int ExpectedHalves(string cycles, int phase, bool codeInVideoMemory)
    {
        int time = phase + 2; // ep128emu counts from the start of the picture's turn
        int start = time;
        foreach (string cycle in cycles.Split(' '))
        {
            bool isOpcode = cycle[0] == 'O';
            bool isInternal = cycle[0] == 'I';
            int length = 2 * int.Parse(cycle.TrimStart('O', 'M', 'I'));
            if (isOpcode && codeInVideoMemory)
            {
                time += 3;
                time += 4 - (time & 3) + 1 + length - 4;
            }
            else if (cycle[0] == 'M' || codeInVideoMemory && !isOpcode && !isInternal)
            {
                time += 4;
                time += 4 - (time & 3) + 1 + length - 5;
            }
            else
            {
                time += length;
            }
        }

        return time - start;
    }
}
