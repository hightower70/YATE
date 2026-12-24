using YATE.Core.Emulation;
using YATE.Core.Emulation.States;
using Xunit;

namespace YATE.Tests;

/// <summary>
/// Changes of the picture while the beam draws a line. A line has 100 characters of two T-states; character n is fetched at
/// T-state 2n + 1. A program of NOPs puts one instruction at a known time.
/// </summary>
public sealed class BeamTests
{
    private const int Width = PortableTvcVideo.Width;
    private const int LineTStates = 200;
    private const int FirstRowLine = 24;     // the raster line of the topmost row that is drawn
    private const int FirstPictureLine = 28; // with the registers after power on
    private const int FirstPixel = 62;       // with HSYNC at character 75
    private const ushort Program = 0x4000;
    private const ushort Video = 0x8000;
    private const ushort Source = 0x7f00;

    [Theory]
    [InlineData(100, 0, 9)]    // OUT (n),A: 4 3 4, and the byte arrives two T-states after the start of the last cycle
    [InlineData(100, 120, 9)]
    [InlineData(100, 144, 9)]  // right border
    [InlineData(100, 184, 9)]  // the left border of the next row
    [InlineData(20, 60, 9)]    // above the picture
    public void Border_changes_at_the_character_the_beam_draws(int line, int start, int delay)
    {
        PortableTvcCore core = CreateCore();
        core.Cpu.Registers.A = 0xaa; // white
        Run(core, line * LineTStates + start, 0xd3, 0x00);

        int characters = (start + delay + 1) / 2;
        int firstWhite = Array.IndexOf(Picture(core), unchecked((int)0xffffffff));
        int row = line - FirstRowLine;
        int x = FirstPixel + characters * 8;
        bool isPicture = line >= FirstPictureLine;
        int expected = characters < (isPicture ? 64 : 0) ? row * Width + FirstPixel + 64 * 8
            : x < Width ? row * Width + x
            : (row + 1) * Width + Math.Max(0, x - 800);
        Assert.Equal(line == 20 ? 0 : expected, firstWhite);
    }

    /// <summary>The first number is the time from the start of the instruction to its write cycle, from the Z80 manual.</summary>
    [Theory]
    [InlineData(4, "77")]            // LD (HL),A
    [InlineData(7, "36FF")]          // LD (HL),FFh
    [InlineData(10, "320080")]       // LD (8000h),A
    [InlineData(10, "220080")]       // LD (8000h),HL, whose first byte is L
    [InlineData(8, "35")]            // DEC (HL)
    [InlineData(5, "F5")]            // PUSH AF
    [InlineData(5, "FF")]            // RST 38h
    [InlineData(11, "CD0080")]       // CALL
    [InlineData(4 + 8, "CBC6")]      // SET 0,(HL)
    [InlineData(4 + 7, "EDA0")]      // LDI
    [InlineData(4 + 10, "ED430080")] // LD (8000h),BC
    [InlineData(4 + 12, "DD7700")]   // LD (IX+0),A
    [InlineData(4 + 12, "DD3600FF")] // LD (IX+0),FFh
    [InlineData(4 + 16, "FD3500")]   // DEC (IY+0)
    [InlineData(4 + 16, "DDCB00C6")] // SET 0,(IX+0)
    [InlineData(4 + 5, "DDE5")]      // PUSH IX
    public void A_byte_shows_if_it_is_written_before_the_beam_comes(int writeCycle, string code)
    {
        const int line = FirstPictureLine;
        const int start = 40;
        int fetched = (start + writeCycle + 2 + 1) / 2; // characters
        foreach ((int character, bool isNew) in new[] { (fetched - 1, false), (fetched, true) })
        {
            PortableTvcCore core = CreateCore();
            ushort address = (ushort)(Video + character);
            byte[] program = Convert.FromHexString(code);
            int operand = Array.IndexOf(program, (byte)0x80);
            if (operand > 0 && code[..2] != "CD")
            {
                (program[operand - 1], program[operand]) = ((byte)address, (byte)(address >> 8));
            }

            PointTo(core, address, isStack: code is "F5" or "FF" or "DDE5" || code[..2] == "CD");
            if (code == "EDA0")
            {
                core.Cpu.Registers.HL = Source;
            }

            Run(core, line * LineTStates + start, program);
            Assert.NotEqual(0, core.Memory.Read(address));

            int position = (line - FirstRowLine) * Width + FirstPixel + character * 8;
            bool shows = Picture(core).AsSpan(position, 8).IndexOfAnyExcept(unchecked((int)0xff000000)) >= 0;
            Assert.Equal(isNew, shows);
        }
    }

    [Fact]
    public void Second_byte_of_a_push_comes_three_TStates_later()
    {
        const int start = 40;
        int fetched = (start + 5 + 3 + 2 + 1) / 2;
        foreach ((int character, bool isNew) in new[] { (fetched - 1, false), (fetched, true) })
        {
            PortableTvcCore core = CreateCore();
            core.Cpu.Registers.BC = 0x00ff;
            core.Cpu.Registers.SP = (ushort)(Video + character + 2);
            Run(core, FirstPictureLine * LineTStates + start, 0xc5);

            int position = (FirstPictureLine - FirstRowLine) * Width + FirstPixel + character * 8;
            Assert.Equal(isNew, Picture(core)[position] != unchecked((int)0xff000000));
        }
    }

    [Fact]
    public void Mode_and_palette_change_within_a_line()
    {
        PortableTvcCore core = CreateCore();
        for (int i = 0; i < 64; i++)
        {
            core.Memory.Write((ushort)(Video + i), 0xff);
        }

        core.Cpu.Registers.A = 0x44; // colour 1 becomes bright red instead of white
        Run(core, FirstPictureLine * LineTStates + 40, 0xd3, 0x61);

        int left = (FirstPictureLine - FirstRowLine) * Width + FirstPixel;
        int[] picture = Picture(core);
        Assert.Equal(unchecked((int)0xffffffff), picture[left + 25 * 8 - 1]);
        Assert.Equal(unchecked((int)0xffff0000), picture[left + 25 * 8]);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(63)]
    public void The_cursor_interrupts_at_its_character(int character)
    {
        PortableTvcCore core = CreateCore();
        SetRegister(core, 10, 3);
        SetRegister(core, 14, 0);
        SetRegister(core, 15, (byte)(64 + character)); // the second row of characters, its last line
        core.Memory.Load([.. Enumerable.Repeat((byte)0, 0x3fff)], Program);
        int due = (FirstPictureLine + 7) * LineTStates + 2 * character + 1;
        for (int frame = 0; frame < 2; frame++)
        {
            while (core.Interrupt.TotalRequests == (ulong)frame)
            {
                core.StepInstruction();
                core.Cpu.Registers.PC = Program;
            }

            Assert.InRange((long)core.TotalTStates - frame * 312 * LineTStates, due, due + 3);
            core.Ports.Write(0x07, 0);
        }
    }

    [Fact]
    public void A_start_address_written_in_the_upper_border_counts_for_this_frame()
    {
        foreach ((int line, bool isNew) in new[] { (FirstPictureLine - 1, true), (FirstPictureLine, false) })
        {
            PortableTvcCore core = CreateCore();
            core.Memory.Write(Video + 1, 0xff); // comes to the first place when the start moves by one
            core.Ports.Write(0x70, 13);
            core.Cpu.Registers.A = 1;
            Run(core, line * LineTStates + 20, 0xd3, 0x71);

            bool isAtFirstPlace = Picture(core)[(FirstPictureLine - FirstRowLine) * Width + FirstPixel] != unchecked((int)0xff000000);
            Assert.Equal(isNew, isAtFirstPlace);
        }
    }

    [Theory]
    [InlineData(80, 75)]
    [InlineData(255, 0)]
    [InlineData(64, 120)]
    public void Impossible_line_lengths_do_no_harm(byte characters, byte retrace)
    {
        PortableTvcCore core = CreateCore();
        SetRegister(core, 1, characters);
        SetRegister(core, 2, retrace);

        Assert.NotNull(core.RunFrame().VideoFrame);
        Assert.NotNull(core.RenderFrame());
    }

    /// <summary>A still picture is not drawn again; the first change in a frame must not lose the part above it.</summary>
    [Fact]
    public void A_change_in_a_still_picture_gives_the_same_as_drawing_everything()
    {
        PortableTvcCore core = CreateCore();
        for (int i = 0; i < 0x3c00; i++)
        {
            core.Memory.Write((ushort)(Video + i), (byte)(i * 7));
        }

        core.RunFrame();
        core.Cpu.Registers.PC = Program;
        core.RunFrame();
        core.Cpu.Registers.PC = Program;
        core.Cpu.Registers.A = 0x5a;
        core.Memory.Load([0x32, 0x40, 0x9e], Program + 5000); // LD (9E40h),A below the beam
        core.RunFrame();

        Assert.Equal(0x5a, core.Memory.Read(0x9e40));
        Assert.Equal(core.RenderFrame().Int32Pixels.ToArray(), Picture(core));
    }

    /// <summary>
    /// A picture in the middle of a frame keeps the mode of every line: this frame's above the beam, the last frame's
    /// below it. A program that splits the screen every frame looks the same at any instant.
    /// </summary>
    [Fact]
    public void A_picture_in_the_middle_of_a_frame_keeps_the_mode_of_every_line()
    {
        PortableTvcCore core = CreateCore();
        for (int i = 0; i < 0x3c00; i++)
        {
            core.Memory.Write((ushort)(Video + i), (byte)(i * 7));
        }

        core.Memory.Load([0x3e, 0x02, 0xd3, 0x06], Program + (100 * LineTStates + 132) / 4); // 16 colours from line 101 (in the border)
        core.Memory.Load([0xaf, 0xd3, 0x06], Program + (200 * LineTStates + 132) / 4); // 2 colours from line 201
        for (int frame = 0; frame < 3; frame++)
        {
            core.Cpu.Registers.PC = Program;
            core.RunFrame();
        }

        int[] frameDrawn = Picture(core);
        core.Cpu.Registers.PC = Program;
        for (int step = 0; step < 150 * LineTStates / 4; step++)
        {
            core.StepInstruction(); // to line 150, in 16 colours
        }

        Assert.False(core.IsFrameBoundary);
        AssertSamePicture(frameDrawn, core.RenderFrame().Int32Pixels.ToArray());

        core.RunFrame();
        core.StepInstruction(); // just after the end of the frame
        Assert.False(core.IsFrameBoundary);
        AssertSamePicture(frameDrawn, core.RenderFrame().Int32Pixels.ToArray());
    }

    /// <summary>A state has no pixels and no place in the line, but the program must go on in the same way.</summary>
    [Fact]
    public void A_state_can_be_saved_in_the_middle_of_a_line()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcCore core = machine.Core;
        ulong interrupts = core.Interrupt.TotalRequests;
        for (int i = 0; i < 40; i++)
        {
            byte[] state = MachineStateFile.Save(core);
            for (int step = 0; step < 397; step++)
            {
                core.StepInstruction();
            }

            string expected = $"{core.TotalTStates} {core.Cpu.Registers.PC} {core.Interrupt.TotalRequests}";
            MachineStateFile.Load(core, state);
            for (int step = 0; step < 397; step++)
            {
                core.StepInstruction();
            }

            Assert.Equal(expected, $"{core.TotalTStates} {core.Cpu.Registers.PC} {core.Interrupt.TotalRequests}");
        }

        Assert.True(core.Interrupt.TotalRequests > interrupts);
    }

    private static PortableTvcCore CreateCore()
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        core.Video.InterruptMarkerMode = TvcInterruptMarkerMode.Off;
        core.Ports.Write(0x02, 0x50); // RAM at 4000h, video memory at 8000h
        SetRegister(core, 2, 75);
        core.Ports.Write(0x61, 0x55); // white
        core.Cpu.Registers.PC = Program;

        return core;
    }

    private static void PointTo(PortableTvcCore core, ushort address, bool isStack)
    {
        var registers = core.Cpu.Registers;
        (registers.AF, registers.BC) = (0xffff, 0xffff);
        (registers.HL, registers.DE, registers.IX, registers.IY) = (address, address, address, address);
        if (isStack)
        {
            registers.IX = 0xffff;
            registers.SP = (ushort)(address + 1); // the first byte goes to the address
        }

        core.Memory.Write(Source, 0xff);
    }

    /// <summary>Runs one frame, in which the instruction starts at the given time.</summary>
    private static void Run(PortableTvcCore core, int time, params byte[] instruction)
    {
        core.Memory.Load(instruction, (ushort)(Program + time / 4));
        core.RunFrame();
    }

    private static void SetRegister(PortableTvcCore core, byte register, byte value)
    {
        core.Ports.Write(0x70, register);
        core.Ports.Write(0x71, value);
    }

    private static void AssertSamePicture(int[] expected, int[] actual)
    {
        int at = Enumerable.Range(0, expected.Length).FirstOrDefault(i => expected[i] != actual[i], -1);
        Assert.True(at < 0, $"first difference at row {at / Width}, x {at % Width}");
    }

    private static int[] Picture(PortableTvcCore core) => core.Video.GetCompletedFrame().Int32Pixels.ToArray();
}
