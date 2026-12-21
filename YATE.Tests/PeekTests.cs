using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Expansion.KiloCart;
using YATE.Expansion.MultiCart;
using YATE.Expansion.SDCart;
using Xunit;

namespace YATE.Tests;

public sealed class PeekTests
{
    [Fact]
    public void Peek_shows_what_the_cpu_reads()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        foreach (byte mapping in new byte[] { 0x00, 0x10, 0x50, 0x70, 0x90, 0xb0, 0xd0, 0xf0 })
        {
            machine.Core.Ports.Write(0x02, mapping);
            for (int address = 0; address < 0x10000; address++)
            {
                Assert.Equal(machine.Core.Memory.Read((ushort)address), machine.Core.Memory.Peek((ushort)address));
            }
        }
    }

    [Theory]
    [InlineData("KiloCart")]
    [InlineData("MultiCart")]
    [InlineData("SDCart")]
    public void Peeking_a_cartridge_does_not_change_it(string name)
    {
        var files = new PatternFiles();
        IPortableTvcExpansion Create() => name switch
        {
            "KiloCart" => new KiloCartExpansion("rom", files),
            "MultiCart" => new MultiCartExpansion("rom", "rom", 0, false, files),
            _ => new SDCartExpansion("", files),
        };
        PortableTvcCore peeked = CreateCore(Create());
        PortableTvcCore untouched = CreateCore(Create());
        byte[] first = PeekAll(peeked);

        Assert.Equal(first, PeekAll(peeked));
        for (int address = 0xffef; address >= 0xc000; address--) // from the top: the first reads must not hit a register
        {
            Assert.Equal(untouched.Memory.Read((ushort)address), peeked.Memory.Read((ushort)address));
        }
    }

    private static PortableTvcCore CreateCore(IPortableTvcExpansion expansion)
    {
        var core = new PortableTvcCore();
        core.Expansions.SetInstalledExpansions([expansion]);
        core.ColdReset();
        core.Ports.Write(0x02, 0x00); // cartridge in page 3
        core.Memory.Write(0xc000, 0x05); // selects another page on the MultiCart, ignored by the others
        Assert.True(core.Memory.IsCartridgeMapped(0xc000));

        return core;
    }

    private static byte[] PeekAll(PortableTvcCore core) =>
        Enumerable.Range(0xc000, 0x4000).Select(address => core.Memory.Peek((ushort)address)).ToArray();
}
