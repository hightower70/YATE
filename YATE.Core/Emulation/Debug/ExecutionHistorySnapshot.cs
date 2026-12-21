#nullable enable

namespace YATE.Core.Emulation.Debug;

public sealed class ExecutionHistorySnapshot
{
    public ExecutionHistorySnapshot(
        ExecutionHistoryEntrySnapshot? previousInstruction1,
        ExecutionHistoryEntrySnapshot? previousInstruction2,
        ushort currentPC,
        byte[] currentMemoryBytes)
    {
        PreviousInstruction1 = previousInstruction1;
        PreviousInstruction2 = previousInstruction2;
        CurrentPC = currentPC;
        CurrentMemoryBytes = currentMemoryBytes;
    }

    public ExecutionHistoryEntrySnapshot? PreviousInstruction1 { get; }
    public ExecutionHistoryEntrySnapshot? PreviousInstruction2 { get; }
    public ushort CurrentPC { get; }
    public byte[] CurrentMemoryBytes { get; }

    public byte ReadCurrentMemoryByte(ushort address)
    {
        int index = address - CurrentPC;
        return index >= 0 && index < CurrentMemoryBytes.Length ? CurrentMemoryBytes[index] : (byte)0;
    }
}
