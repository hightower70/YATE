namespace YATE.Core.Emulation.Debug;

public sealed class ExecutionHistoryEntrySnapshot
{
    public const int ByteCount = 6;

    public ExecutionHistoryEntrySnapshot(ushort pc, uint tStates, byte[] bytes)
    {
        PC = pc;
        TStates = tStates;
        Bytes = bytes;
    }

    public ushort PC { get; }
    public uint TStates { get; }
    public byte[] Bytes { get; }

    public byte ReadByte(ushort address)
    {
        int index = address - PC;
        return index >= 0 && index < Bytes.Length ? Bytes[index] : (byte)0;
    }
}
