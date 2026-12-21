using YATE.Core.Emulation.States;
using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation;

public sealed class PortableTvcPorts : IZ80Port, IPortableTvcState
{
    public delegate void PortReadHandler(ushort address, ref byte data);
    public delegate void PortWriteHandler(ushort address, byte data);
    public delegate void PortResetHandler();

    private readonly byte[] _lastWrittenValues = new byte[PortCount];
    private readonly PortReadHandler[] _readHandlers = new PortReadHandler[PortCount];
    private readonly PortWriteHandler[] _writeHandlers = new PortWriteHandler[PortCount];
    private readonly PortResetHandler[] _resetHandlers = new PortResetHandler[PortCount];
    private Z80 _cpu;

    public const int PortCount = 256;

    public void SetCPU(Z80 in_cpu)
    {
        _cpu = in_cpu;
    }

    public byte Read(ushort addr)
    {
        byte data = 0xff;
        _readHandlers[addr & 0xff]?.Invoke(addr, ref data);

        return data;
    }

    public void Write(ushort addr, byte value)
    {
        _lastWrittenValues[addr & 0xff] = value; // the high byte is only what B or A happens to hold
        _writeHandlers[addr & 0xff]?.Invoke(addr, value);
    }

    public byte GetLastWrittenValue(ushort addr)
    {
        return _lastWrittenValues[addr & 0xff];
    }

    public void Reset()
    {
        for (int i = 0; i < PortCount; i++)
        {
            _resetHandlers[i]?.Invoke();
        }
    }

    public void SyncState(StateArchive archive) => archive.Sync(_lastWrittenValues);

    public void AddPortReader(ushort address, PortReadHandler reader)
    {
        _readHandlers[address & 0xff] += reader;
    }

    public void RemovePortReader(ushort address, PortReadHandler reader)
    {
        _readHandlers[address & 0xff] -= reader;
    }

    public void AddPortWriter(ushort address, PortWriteHandler writer)
    {
        _writeHandlers[address & 0xff] += writer;
    }

    public void RemovePortWriter(ushort address, PortWriteHandler writer)
    {
        _writeHandlers[address & 0xff] -= writer;
    }

    public void AddPortReset(ushort address, PortResetHandler reset)
    {
        _resetHandlers[address & 0xff] += reset;
    }
}
