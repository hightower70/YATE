using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Chips;

public sealed class I8255 : IPortableTvcState
{
    private const byte ControlMode = 1 << 7;
    private const byte PortAInput = 1 << 4;
    private const byte PortBInput = 1 << 1;
    private const byte PortCLoInput = 1 << 0;
    private const byte PortCHiInput = 1 << 3;

    private byte _control;
    private byte _portAOut;
    private byte _portBOut;
    private byte _portCOut;
    private byte _portAIn;
    private byte _portBIn;
    private byte _portCIn;

    public I8255()
    {
        Reset();
    }

    public event EventHandler<PortChangedEventArgs> PortAChanged;
    public event EventHandler<PortChangedEventArgs> PortBChanged;
    public event EventHandler<PortChangedEventArgs> PortCChanged;

    public bool IsPortAOutput => (_control & PortAInput) == 0;
    public bool IsPortBOutput => (_control & PortBInput) == 0;
    public bool IsPortCLoOutput => (_control & PortCLoInput) == 0;
    public bool IsPortCHiOutput => (_control & PortCHiInput) == 0;

    public byte PortA
    {
        get => IsPortAOutput ? _portAOut : _portAIn;
        set => _portAIn = value;
    }

    public byte PortB
    {
        get => IsPortBOutput ? _portBOut : _portBIn;
        set => _portBIn = value;
    }

    public byte PortC
    {
        get
        {
            byte data = _portCIn;
            if (IsPortCHiOutput)
            {
                data = (byte)((data & 0x0f) | (_portCOut & 0xf0));
            }

            if (IsPortCLoOutput)
            {
                data = (byte)((data & 0xf0) | (_portCOut & 0x0f));
            }

            return data;
        }
        set => _portCIn = value;
    }

    public void Reset()
    {
        _control = ControlMode | PortCLoInput | PortCHiInput | PortBInput | PortAInput;
        SetPortAOut(0);
        SetPortBOut(0);
        SetPortCOut(0);
    }

    /// <summary>Loading raises no events: what is connected to the ports has its own state.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _control);
        archive.Sync(ref _portAOut);
        archive.Sync(ref _portBOut);
        archive.Sync(ref _portCOut);
        archive.Sync(ref _portAIn);
        archive.Sync(ref _portBIn);
        archive.Sync(ref _portCIn);
    }

    public void PortRead(ushort address, ref byte data)
    {
        data = (address & 0x03) switch
        {
            0 => PortA,
            1 => PortB,
            2 => PortC,
            3 => _control,
            _ => 0xff
        };
    }

    public void PortWrite(ushort address, byte data)
    {
        switch (address & 0x03)
        {
            case 0:
                SetPortAOut(data);
                break;

            case 1:
                SetPortBOut(data);
                break;

            case 2:
                SetPortCOut(data);
                break;

            case 3:
                WriteControl(data);
                break;
        }
    }

    private void WriteControl(byte data)
    {
        if ((data & ControlMode) != 0)
        {
            byte oldControl = _control;
            _control = data;
            _portAOut = 0;
            _portBOut = 0;
            _portCOut = 0;

            if ((oldControl & PortAInput) != 0 && IsPortAOutput)
            {
                PortAChanged?.Invoke(this, new PortChangedEventArgs(_portAIn, 0));
            }

            if ((oldControl & PortBInput) != 0 && IsPortBOutput)
            {
                PortBChanged?.Invoke(this, new PortChangedEventArgs(_portBIn, 0));
            }

            if (((oldControl & PortCHiInput) != 0 && IsPortCHiOutput) ||
                ((oldControl & PortCLoInput) != 0 && IsPortCLoOutput))
            {
                PortCChanged?.Invoke(this, new PortChangedEventArgs(_portCIn, 0));
            }
        }
        else
        {
            byte oldValue = _portCOut;
            byte mask = (byte)(1 << ((data >> 1) & 0x07));
            _portCOut = (data & 0x01) != 0
                ? (byte)(_portCOut | mask)
                : (byte)(_portCOut & ~mask);
            OnPortCChanged(oldValue);
        }
    }

    private void SetPortAOut(byte value)
    {
        byte oldValue = _portAOut;
        _portAOut = value;
        if (IsPortAOutput)
        {
            PortAChanged?.Invoke(this, new PortChangedEventArgs(value, oldValue));
        }
    }

    private void SetPortBOut(byte value)
    {
        byte oldValue = _portBOut;
        _portBOut = value;
        if (IsPortBOutput)
        {
            PortBChanged?.Invoke(this, new PortChangedEventArgs(value, oldValue));
        }
    }

    private void SetPortCOut(byte value)
    {
        byte oldValue = _portCOut;
        _portCOut = value;
        OnPortCChanged(oldValue);
    }

    private void OnPortCChanged(byte oldValue)
    {
        if (IsPortCHiOutput || IsPortCLoOutput)
        {
            PortCChanged?.Invoke(this, new PortChangedEventArgs(_portCOut, oldValue));
        }
    }
}

public sealed class PortChangedEventArgs : EventArgs
{
    public PortChangedEventArgs(byte newValue, byte oldValue)
    {
        NewValue = newValue;
        OldValue = oldValue;
    }

    public byte NewValue { get; }
    public byte OldValue { get; }
}
