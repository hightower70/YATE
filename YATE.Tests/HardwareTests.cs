using YATE.Core.Emulation;
using Xunit;

namespace YATE.Tests;

/// <summary>Details of the machine's chips and wiring, as the TVC's hardware book describes them.</summary>
public sealed class HardwareTests
{
    private const ushort ProgramStart = 0x3000;

    [Fact]
    public void Interrupt_mode_2_reads_FFh_from_the_bus()
    {
        TvcTestMachine machine = Start(
            0x3e, 0x31, 0xed, 0x47, 0xed, 0x5e, // LD A,31h; LD I,A; IM 2
            0xfb, 0x18, 0xfe);                  // EI; JR to itself
        Load(machine, 0x31ff, 0x00, 0x33);      // the vector at I * 256 + FFh
        Load(machine, 0x3300, 0x76);            // DI is in force: HALT

        machine.RunFrames(2);

        Assert.True(machine.Core.Cpu.Halted);
        Assert.Equal(0x3300, machine.Core.Cpu.Registers.PC);
    }

    [Theory]
    [InlineData(14, 0x0e)]
    [InlineData(15, 0xff)]
    [InlineData(1, 0x00)] // write only
    public void The_cursor_registers_of_the_6845_can_be_read(byte register, byte expected)
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();

        machine.Core.Ports.Write(0x70, register);

        Assert.Equal(expected, machine.Core.Ports.Read(0x71));
        Assert.Equal(expected, machine.Core.Ports.Read(0x7f));
    }

    [Fact]
    public void Ports_answer_at_all_their_addresses()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcPorts ports = machine.Core.Ports;

        ports.Write(0x6e, 0x41); // palette 2
        Assert.Equal(0x41, machine.Core.Video.PalettePorts[2]);

        ports.Write(0x7e, 12); // 6845
        ports.Write(0x7f, 0x05);
        Assert.Equal(0x05, machine.Core.Video.M6845Registers[12]);

        for (ushort port = 0x58; port <= 0x5a; port++)
        {
            Assert.Equal(ports.Read(port), ports.Read((ushort)(port + 4)));
        }

        machine.Core.Memory.HardwareVersion = PortableTvcHardwareVersion.Tvc64kPlus; // only this one has banks
        ports.Write(0x02, 0x50); // video memory in page 2
        for (ushort port = 0x0c; port <= 0x0f; port++)
        {
            ports.Write(0x0f, 0x00);
            machine.Core.Memory.Write(0x8000, 0x11);
            ports.Write(port, 0x04); // bank 1 in page 2
            machine.Core.Memory.Write(0x8000, 0x22);
            ports.Write(0x0f, 0x00);
            Assert.Equal(0x11, machine.Core.Memory.Read(0x8000));
        }

        ports.Write(0x10, 0x01); // a card's ports are all different
        ports.Write(0x14, 0x02);
        Assert.Equal(0x01, ports.GetLastWrittenValue(0x10));
    }

    [Fact]
    public void The_sound_interrupt_comes_once_per_tone_period()
    {
        TvcTestMachine machine = Start(0xf3, 0x00, 0x18, 0xfd); // DI; NOP; JR back to it
        const int pitch = 3596;
        const ulong period = (4096 - pitch) * 16;
        machine.Core.Ports.Write(0x70, 10);
        machine.Core.Ports.Write(0x71, 0x20); // no interrupt from the picture
        machine.Core.Ports.Write(0x04, pitch & 0xff);
        machine.Core.Ports.Write(0x05, 0x20 | pitch >> 8);
        machine.Core.Ports.Read(0x5b); // start a period
        machine.Core.Ports.Write(0x07, 0);
        ulong start = machine.Core.TotalTStates;

        ulong previous = RunToRequest(machine);
        Assert.InRange(previous - start, period, period + 20);
        for (int i = 2; i <= 50; i++)
        {
            machine.Core.Ports.Write(0x07, 0);
            Assert.InRange(RunToRequest(machine) - start, period * (ulong)i, period * (ulong)i + 20);
        }
    }

    [Fact]
    public void Pitch_4095_stops_the_sound_interrupt()
    {
        TvcTestMachine machine = Start(0xf3, 0x00, 0x18, 0xfd);
        machine.Core.Ports.Write(0x70, 10);
        machine.Core.Ports.Write(0x71, 0x20);
        machine.Core.Ports.Write(0x04, 0xff);
        machine.Core.Ports.Write(0x05, 0x2f);
        machine.Core.Ports.Write(0x07, 0);
        ulong requests = machine.Core.Interrupt.TotalRequests;

        machine.RunFrames(5);

        Assert.Equal(requests, machine.Core.Interrupt.TotalRequests);

        ulong start = machine.Core.TotalTStates;
        machine.Core.Ports.Write(0x04, 0x00); // pitch F00h
        Assert.InRange(RunToRequest(machine) - start, 0x100 * 16ul, 0x100 * 16ul + 20);
    }

    private static ulong RunToRequest(TvcTestMachine machine)
    {
        ulong requests = machine.Core.Interrupt.TotalRequests;
        while (machine.Core.Interrupt.TotalRequests == requests)
        {
            machine.Core.StepInstruction();
        }

        return machine.Core.TotalTStates;
    }

    private static TvcTestMachine Start(params byte[] program)
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        Load(machine, ProgramStart, program);
        machine.Core.Cpu.Registers.PC = ProgramStart;
        machine.Core.Cpu.Registers.SP = 0x3f00;

        return machine;
    }

    private static void Load(TvcTestMachine machine, ushort address, params byte[] data)
    {
        foreach (byte value in data)
        {
            machine.Core.Memory.Write(address++, value);
        }
    }
}
