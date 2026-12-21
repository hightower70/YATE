using YATE.Core.Emulation;
using YATE.Core.Platform;
using Xunit;

namespace YATE.Tests;

public sealed class FastBootTests
{
    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12)]
    [InlineData(PortableTvcRomVersion.Basic12Ru)]
    [InlineData(PortableTvcRomVersion.Basic21)]
    [InlineData(PortableTvcRomVersion.Basic22)]
    public void Every_rom_reaches_the_prompt_without_a_key(PortableTvcRomVersion rom)
    {
        var machine = new TvcTestMachine(rom);
        var boot = new PortableTvcFastBoot(machine.Core);

        while (boot.RunFrame())
        {
        }

        Assert.Equal(PortableTvcFastBootState.Ready, boot.State);
        Assert.InRange(boot.Frames, 250, 400);

        // The same screen as a boot at normal speed with a key pressed by hand.
        var manual = new TvcTestMachine(rom);
        manual.BootToPrompt();
        machine.RunFrames(100);
        Assert.Equal(manual.ReadScreen(), machine.ReadScreen());
    }

    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12)]
    [InlineData(PortableTvcRomVersion.Basic21)]
    [InlineData(PortableTvcRomVersion.Basic22)]
    public void The_key_leaves_no_trace_at_the_prompt(PortableTvcRomVersion rom)
    {
        const ushort promptRow = 0x0100 + 6 * 64; // in the screen editor's text
        var machine = new TvcTestMachine(rom);
        var boot = new PortableTvcFastBoot(machine.Core);
        while (boot.RunFrame())
        {
        }

        machine.RunFrames(20);
        machine.Press(HostKey.D7);
        machine.RunFrames(10);

        Assert.Equal((byte)'7', machine.Core.Memory.Peek(promptRow));
    }

    [Fact]
    public void Drawing_nothing_does_not_change_the_machine()
    {
        var drawn = new TvcTestMachine();
        var hidden = new TvcTestMachine();
        hidden.Core.Video.RenderingEnabled = false;
        drawn.BootToPrompt();
        hidden.BootToPrompt();
        Assert.Equal(drawn.MemoryHash, hidden.MemoryHash);
        Assert.Equal(drawn.AudioHash, hidden.AudioHash);
        Assert.Equal(drawn.Core.TotalTStates, hidden.Core.TotalTStates);
        Assert.NotEqual(drawn.FrameHash, hidden.FrameHash);

        hidden.Core.Video.RenderingEnabled = true;
        drawn.RunFrames(3);
        hidden.RunFrames(3);
        Assert.Equal(drawn.FrameHash, hidden.FrameHash);
    }

    [Fact]
    public void A_cartridge_gets_control_at_normal_speed()
    {
        var cartridge = new byte[0x4000];
        "MOPS"u8.CopyTo(cartridge);
        cartridge[4] = 0x18; // JR to itself
        cartridge[5] = 0xfe;
        var machine = new TvcTestMachine();
        machine.Core.Memory.LoadCartridge(cartridge);
        machine.Core.ColdReset();
        var boot = new PortableTvcFastBoot(machine.Core);

        while (boot.RunFrame())
        {
        }

        Assert.Equal(PortableTvcFastBootState.HandedOver, boot.State);
        Assert.True(machine.Core.Memory.IsCartridgeMapped(machine.Core.Cpu.Registers.PC));
        Assert.True(machine.Core.Video.RenderingEnabled);
    }

    [Fact]
    public void A_machine_that_never_asks_for_a_key_times_out()
    {
        var machine = new TvcTestMachine();
        machine.Core.Memory.LoadRom(new PortableRomSet(new byte[0x4000], new byte[0x2000]));
        machine.Core.ColdReset();
        var boot = new PortableTvcFastBoot(machine.Core);

        while (boot.RunFrame())
        {
        }

        Assert.Equal(PortableTvcFastBootState.TimedOut, boot.State);
        Assert.True(machine.Core.Video.RenderingEnabled);
    }
}
