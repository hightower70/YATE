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
    ushort SP);
