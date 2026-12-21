#nullable enable

namespace YATE.Core.Emulation.Debugging;

public enum StepKind
{
    Into,
    Over,
    Out
}

public enum DebugStopReason
{
    Breakpoint,
    StepCompleted,
    AddressReached,

    /// <summary>The run used up the time it was given.</summary>
    LimitReached,
    Cancelled,

    /// <summary>Going back ended at the oldest moment that is known.</summary>
    HistoryStart
}

/// <summary>A data access that a breakpoint watched.</summary>
public readonly record struct DebugAccess(BreakpointKind Kind, ushort Address, byte Value);

/// <summary>Why the machine stopped, and where.</summary>
/// <param name="ProgramCounter">The next instruction.</param>
/// <param name="InstructionAddress">The instruction executed last, which made <paramref name="Access"/>.</param>
public sealed record DebugStop(
    DebugStopReason Reason,
    ushort ProgramCounter,
    TvcAddress Location,
    ushort InstructionAddress,
    ulong TotalTStates,
    Breakpoint? Breakpoint = null,
    DebugAccess? Access = null);

/// <summary>State of the CPU before an instruction that was executed.</summary>
/// <param name="Bytes">The first four bytes at PC, which hold the whole instruction; the first is the lowest byte.</param>
/// <param name="Iff">IFF1 in bit 0, IFF2 in bit 1.</param>
/// <param name="Interrupts">Interrupts taken since the reset, before the instruction.</param>
public readonly record struct TraceEntry(
    ulong TStates,
    TvcAddress Location,
    ushort PC,
    uint Bytes,
    ushort AF,
    ushort BC,
    ushort DE,
    ushort HL,
    ushort IX,
    ushort IY,
    ushort SP,
    ushort AltAF = 0,
    ushort AltBC = 0,
    ushort AltDE = 0,
    ushort AltHL = 0,
    byte I = 0,
    byte Iff = 0,
    byte IM = 0,
    ulong Interrupts = 0)
{
    /// <summary>
    /// The registers an instruction changed, as the CPU was before it and before the next one: A, F, BC, DE, HL, IX, IY,
    /// SP, the alternate set, I, IM and IFF; not R or PC. When an interrupt followed it, SP and IFF are left out, as the
    /// interrupt changed them too.
    /// </summary>
    public static IReadOnlyList<string> GetChanges(TraceEntry before, TraceEntry after)
    {
        bool interrupted = after.Interrupts != before.Interrupts;
        var changes = new List<string>();
        void Add(string name, int was, int now)
        {
            if (was != now)
            {
                changes.Add(name);
            }
        }

        Add("A", before.AF >> 8, after.AF >> 8);
        Add("F", before.AF & 0xff, after.AF & 0xff);
        Add("BC", before.BC, after.BC);
        Add("DE", before.DE, after.DE);
        Add("HL", before.HL, after.HL);
        Add("IX", before.IX, after.IX);
        Add("IY", before.IY, after.IY);
        Add("SP", before.SP, interrupted ? before.SP : after.SP);
        Add("AF'", before.AltAF, after.AltAF);
        Add("BC'", before.AltBC, after.AltBC);
        Add("DE'", before.AltDE, after.AltDE);
        Add("HL'", before.AltHL, after.AltHL);
        Add("I", before.I, after.I);
        Add("IM", before.IM, after.IM);
        Add("IFF", before.Iff, interrupted ? before.Iff : after.Iff);

        return changes;
    }
}
