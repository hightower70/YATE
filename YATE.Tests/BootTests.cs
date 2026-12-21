using YATE.Core.Emulation;
using Xunit;

namespace YATE.Tests;

public sealed class BootTests
{
    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12, "TV COMPUTER BASIC 1.2", "42255  bytes free")]
    [InlineData(PortableTvcRomVersion.Basic12Ru, "TV COMPUTER BASIC 1.2", "42255  bytes free")]
    [InlineData(PortableTvcRomVersion.Basic21, "TV COMPUTER BASIC 2.1", "42155  bytes free")]
    [InlineData(PortableTvcRomVersion.Basic22, "TV COMPUTER BASIC 2.2", "42155  bytes free")]
    public void Boots_to_the_BASIC_prompt(PortableTvcRomVersion rom, string title, string freeMemory)
    {
        var machine = new TvcTestMachine(rom);

        machine.BootToPrompt();

        string[] screen = machine.ReadScreen();
        Assert.Equal(title, screen[0]);
        Assert.Equal(freeMemory, screen[3]);
        Assert.Equal("ok", screen[5]);
    }

    // The Russian ROM is left out: its key layout differs, so the same keys type other letters.
    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12)]
    [InlineData(PortableTvcRomVersion.Basic21)]
    [InlineData(PortableTvcRomVersion.Basic22)]
    public void Typed_command_runs(PortableTvcRomVersion rom)
    {
        var machine = new TvcTestMachine(rom);
        machine.BootToPrompt();

        machine.TypeLine("print 42");

        string[] screen = machine.ReadScreen();
        Assert.Equal("print 42", screen[6]);
        Assert.Equal(" 42", screen[7]);
        Assert.Equal("ok", screen[8]);
    }
}
