using Xunit;
using YATE.Core.Emulation;
using YATE.Expansion.SID;

namespace YATE.Tests;

public class SidCardTests
{
    private readonly TvcTestMachine _machine = new();

    public SidCardTests()
    {
        _machine.Core.Expansions.SetInstalledExpansions([new SidCardExpansion()]);
        _machine.BootToPrompt();
    }

    [Fact]
    public void Only_four_registers_can_be_read()
    {
        PortableTvcPorts ports = _machine.Core.Ports;
        ports.Write(0xe5, 0x42);
        Assert.Equal(0x42, ports.Read(0xe0)); // what was last on the bus
        Assert.Equal(0xff, ports.Read(0xf9));
        Assert.Equal(0xff, ports.Read(0xfa));
        Assert.Equal(0x00, ports.Read(0xfc));
        Assert.Equal(0x00, ports.Read(0xe5));
        Assert.Equal(0xff, ports.Read(0xfd)); // not the card's
    }

    [Fact]
    public void The_third_voice_is_heard_and_read_while_it_runs()
    {
        PortableTvcPorts ports = _machine.Core.Ports;
        ports.Write(0xf8, 0x0f);
        ports.Write(0xee, 0x00);
        ports.Write(0xef, 0x20);
        ports.Write(0xf3, 0x00);
        ports.Write(0xf4, 0xf0);
        ports.Write(0xf2, 0x21);
        _machine.ClearAudio();
        var waves = new HashSet<byte>();
        for (int i = 0; i < 10; i++)
        {
            _machine.RunFrames(1);
            waves.Add(ports.Read(0xfb));
        }

        Assert.True(waves.Count > 5);
        Assert.Equal(0xff, ports.Read(0xfc));
        Assert.True(_machine.Audio.Max() - _machine.Audio.Min() > 1000);

        _machine.Core.Reset();
        _machine.RunFrames(5);
        Assert.Equal(0, ports.Read(0xfc));
    }
}
