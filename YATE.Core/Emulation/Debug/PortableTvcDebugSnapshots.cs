using System.Threading;

namespace YATE.Core.Emulation.Debug;

public sealed class PortableTvcDebugSnapshots
{
    private Z80RegisterSnapshot _registers;
    private M6845RegisterSnapshot _m6845Registers = new(new byte[18], 0);
    private AudioDebugSnapshot _audio = new(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<short>());
    private MemoryStatusSnapshot _memory = new(0, 0, 0, string.Empty, string.Empty, string.Empty, string.Empty, string.Empty, 0, 0, 0, 0);
    private ExecutionHistorySnapshot _executionHistory = new(null, null, 0, Array.Empty<byte>());

    public Z80RegisterSnapshot Registers => Volatile.Read(ref _registers);

    public M6845RegisterSnapshot M6845Registers => Volatile.Read(ref _m6845Registers);

    public AudioDebugSnapshot Audio => Volatile.Read(ref _audio);

    public MemoryStatusSnapshot Memory => Volatile.Read(ref _memory);

    public ExecutionHistorySnapshot ExecutionHistory => Volatile.Read(ref _executionHistory);

    internal void PublishRegisters(Z80RegisterSnapshot snapshot)
    {
        Volatile.Write(ref _registers, snapshot);
    }

    internal void PublishM6845Registers(M6845RegisterSnapshot snapshot)
    {
        Volatile.Write(ref _m6845Registers, snapshot);
    }

    internal void PublishAudio(AudioDebugSnapshot snapshot)
    {
        Volatile.Write(ref _audio, snapshot);
    }

    internal void PublishMemory(MemoryStatusSnapshot snapshot)
    {
        Volatile.Write(ref _memory, snapshot);
    }

    internal void PublishExecutionHistory(ExecutionHistorySnapshot snapshot)
    {
        Volatile.Write(ref _executionHistory, snapshot);
    }
}
