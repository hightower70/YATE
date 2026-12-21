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
    [InlineData(PortableTvcRomVersion.Basic12, "F4971FC8B66BA970", "6B109AA3E6D87D9E", "2C66D4C2F8139AC3", 41134002ul)]
    [InlineData(PortableTvcRomVersion.Basic12Ru, "A1D6D414F41D52F0", "EF374A26A82CAB01", "F795A778D7DA46BD", 41134004ul)]
    [InlineData(PortableTvcRomVersion.Basic21, "194870ADA538239A", "83A3FB2243CAFBBA", "6E8B7D9477C31831", 41134008ul)]
    [InlineData(PortableTvcRomVersion.Basic22, "63148120F7F4221C", "D2320B3991D6AA9D", "6E8B7D9477C31831", 41134008ul)]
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
