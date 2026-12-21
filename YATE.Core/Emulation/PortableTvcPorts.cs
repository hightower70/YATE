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

    /// <summary>
    /// The port that answers an address. The high byte is only what B or A happens to hold, and the TVC leaves out some
    /// low address lines too, so several of its ports appear at more than one address.
    /// </summary>
    public static int Decode(ushort address)
    {
        int port = address & 0xff;

        return port switch
        {
            >= 0x0c and <= 0x0f => 0x0f,        // video paging
            >= 0x58 and <= 0x5f => port & 0x5b, // keyboard, interrupts, card numbers, sound
            >= 0x60 and <= 0x6f => port & 0x63, // palette
            >= 0x70 and <= 0x7f => port & 0x71, // 6845
            _ => port
        };
    }

    public void SetCPU(Z80 in_cpu)
    {
        _cpu = in_cpu;
    }

    public byte Read(ushort addr)
    {
        byte data = 0xff;
        _readHandlers[Decode(addr)]?.Invoke(addr, ref data);

        return data;
    }

    public void Write(ushort addr, byte value)
    {
        _lastWrittenValues[Decode(addr)] = value;
        _writeHandlers[Decode(addr)]?.Invoke(addr, value);
    }

    public byte GetLastWrittenValue(ushort addr)
    {
        return _lastWrittenValues[Decode(addr)];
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
        _readHandlers[Decode(address)] += reader;
    }

    public void RemovePortReader(ushort address, PortReadHandler reader)
    {
        _readHandlers[Decode(address)] -= reader;
    }

    public void AddPortWriter(ushort address, PortWriteHandler writer)
    {
        _writeHandlers[Decode(address)] += writer;
    }

    public void RemovePortWriter(ushort address, PortWriteHandler writer)
    {
        _writeHandlers[Decode(address)] -= writer;
    }

    public void AddPortReset(ushort address, PortResetHandler reset)
    {
        _resetHandlers[Decode(address)] += reset;
    }

    public void RemovePortReset(ushort address, PortResetHandler reset)
    {
        _resetHandlers[Decode(address)] -= reset;
    }
}
