using YATE.Core.Emulation;
using Xunit;

namespace YATE.Tests;

/// <summary>
/// Exact fingerprints of today's behaviour. A change here is not always wrong (better timing changes them too),
/// but it must be intended: check the cause, then update the values.
/// </summary>
public sealed class RegressionTests
{
    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12, "207B9989B2530EC0", "A4F17F3F174318FD", "2C66D4C2F8139AC3", 41134002ul)]
    [InlineData(PortableTvcRomVersion.Basic12Ru, "50098112D4207385", "C54AECA7F138FDEC", "F795A778D7DA46BD", 41134004ul)]
    [InlineData(PortableTvcRomVersion.Basic21, "474138FE01B2F76E", "47ECDC9333D41551", "8B30EFCCC5272C52", 41134008ul)]
    [InlineData(PortableTvcRomVersion.Basic22, "8C2820D5C844ED07", "3414CCC4BFE94ED7", "8B30EFCCC5272C52", 41134008ul)]
    public void Session_matches_the_recorded_fingerprint(
        PortableTvcRomVersion rom, string memory, string frame, string audio, ulong tStates)
    {
        TvcTestMachine machine = RunSession(rom);

        Assert.Equal(
            (memory, frame, audio, tStates),
            (machine.MemoryHash, machine.FrameHash, machine.AudioHash, machine.Core.TotalTStates));
    }

    [Fact]
    public void Identical_sessions_give_identical_results()
    {
        TvcTestMachine first = RunSession(PortableTvcRomVersion.Basic22);
        TvcTestMachine second = RunSession(PortableTvcRomVersion.Basic22);

        Assert.Equal(first.MemoryHash, second.MemoryHash);
        Assert.Equal(first.FrameHash, second.FrameHash);
        Assert.Equal(first.AudioHash, second.AudioHash);
        Assert.Equal(first.Core.TotalTStates, second.Core.TotalTStates);
    }

    /// <summary>Boot, a typed command, then a tone, so that memory, picture and sound all take part.</summary>
    private static TvcTestMachine RunSession(PortableTvcRomVersion rom)
    {
        var machine = new TvcTestMachine(rom);
        machine.BootToPrompt();
        machine.TypeLine("print 42");
        SoundTests.StartTone(machine, pitch: 3652);
        machine.RunFrames(25);
        return machine;
    }
}
