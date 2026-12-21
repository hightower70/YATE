using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// The TVC256k++ register file: 256 addressable registers accessed through the card's IO ports.
///
/// Two independent access contexts exist (ports +0/+1/+2 and +4/+5/+6), each with its own
/// selected-register pointer and auto-increment, so an interrupt handler can use the second set
/// without disturbing the main program's selection.
///
/// Per register the card can install a read and/or write handler; unmapped registers behave as
/// plain readable/writable storage.
/// </summary>
internal sealed class Tvc256kRegisterFile : IPortableTvcState
{
    public delegate byte RegisterReadHandler(byte register);
    public delegate void RegisterWriteHandler(byte register, byte value);

    private const int RegisterCount = 256;

    private readonly byte[] _storage = new byte[RegisterCount];
    private readonly RegisterReadHandler?[] _readHandlers = new RegisterReadHandler?[RegisterCount];
    private readonly RegisterWriteHandler?[] _writeHandlers = new RegisterWriteHandler?[RegisterCount];

    private readonly Context _contextA = new();
    private readonly Context _contextB = new();

    // DIAGNOSTIC: detects the Z80 spinning on a single register (a poll that never completes).
    private Tvc256kLogger? _diagLogger;
    private byte _spinRegister;
    private long _spinCount;

    private sealed class Context
    {
        public byte Selected;
        public byte Increment = 1;
    }

    /// <summary>Maps custom handlers for a register. A null handler falls back to plain storage.</summary>
    public void Map(byte register, RegisterReadHandler? read, RegisterWriteHandler? write)
    {
        _readHandlers[register] = read;
        _writeHandlers[register] = write;
    }

    /// <summary>Maps a read-only register: the read handler supplies the value, writes are ignored.</summary>
    public void MapReadOnly(byte register, RegisterReadHandler read)
    {
        _readHandlers[register] = read;
        _writeHandlers[register] = static (_, _) => { };
    }

    /// <summary>Sets the power-on value of a plain storage register.</summary>
    public void SetDefault(byte register, byte value)
    {
        _storage[register] = value;
    }

    /// <summary>DIAGNOSTIC: enables spin-loop detection on register reads.</summary>
    public void SetDiagnosticLogger(Tvc256kLogger logger)
    {
        _diagLogger = logger;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(_storage);
        foreach (Context context in new[] { _contextA, _contextB })
        {
            archive.Sync(ref context.Selected);
            archive.Sync(ref context.Increment);
        }
    }

    public byte ReadRegister(byte register)
    {
        RegisterReadHandler? handler = _readHandlers[register];
        return handler is null ? _storage[register] : handler(register);
    }

    public void WriteRegister(byte register, byte value)
    {
        RegisterWriteHandler? handler = _writeHandlers[register];
        if (handler is null)
        {
            _storage[register] = value;
        }
        else
        {
            handler(register, value);
        }
    }

    // --- Port level access (decoded by the card from the low nibble of the port address) ---

    public void ResetContexts()
    {
        _contextA.Selected = 0;
        _contextA.Increment = 1;
        _contextB.Selected = 0;
        _contextB.Increment = 1;
    }

    public byte PortRead(int offset)
    {
        return offset switch
        {
            0 => _contextA.Selected,
            1 => ReadData(_contextA),
            2 => _contextA.Increment,
            4 => _contextB.Selected,
            5 => ReadData(_contextB),
            6 => _contextB.Increment,
            _ => 0xff
        };
    }

    public void PortWrite(int offset, byte value)
    {
        switch (offset)
        {
            case 0:
                _contextA.Selected = value;
                break;
            case 1:
                WriteData(_contextA, value);
                break;
            case 2:
                _contextA.Increment = value;
                break;
            case 4:
                _contextB.Selected = value;
                break;
            case 5:
                WriteData(_contextB, value);
                break;
            case 6:
                _contextB.Increment = value;
                break;
        }
    }

    private byte ReadData(Context context)
    {
        byte register = context.Selected;
        byte value = ReadRegister(register);
        if (_diagLogger is not null)
        {
            TraceSpin(register, value);
        }

        context.Selected = (byte)(context.Selected + context.Increment);
        return value;
    }

    // DIAGNOSTIC: logs when the same register is read many times in a row (a stuck poll loop).
    private void TraceSpin(byte register, byte value)
    {
        if (register == _spinRegister)
        {
            if ((++_spinCount % 300000) == 0)
            {
                _diagLogger!.Log($"[spin] register ${register:X2} read {_spinCount} times in a row, last value=${value:X2}");
            }
        }
        else
        {
            _spinRegister = register;
            _spinCount = 1;
        }
    }

    private void WriteData(Context context, byte value)
    {
        WriteRegister(context.Selected, value);
        context.Selected = (byte)(context.Selected + context.Increment);
    }
}
