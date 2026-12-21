using System;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Functional emulation of the card's USB mouse (registers $D1-$D5). A real USB mouse reports
/// relative motion counts; the card accumulates them (scaled by the $D5 speed multiplier) and hands
/// the host the signed delta since its last read. Host pointer events are fed in via
/// <see cref="OnDisplayMouseInput"/>; the mouse is only live while the USB port is in
/// <see cref="Tvc256kUsbMode.Mouse"/> mode.
/// </summary>
internal sealed class Tvc256kMouse : IPortableTvcState
{
    // $D5 layout: bits 7-6 = integer part, bits 4-0 = 1/32 fractional part. Default 0x10 => 0.5x.
    public const byte DefaultSpeed = 0x10;

    private readonly object _sync = new();
    private readonly Tvc256kUsbModeState _usbMode;

    private double _accumulatedX;
    private double _accumulatedY;
    private byte _buttons;
    private byte _speed = DefaultSpeed;

    public Tvc256kMouse(Tvc256kUsbModeState usbMode)
    {
        _usbMode = usbMode;
        // Dropping the pendrive/mouse connection clears any pending motion and button state.
        _usbMode.Changed += (_, _) => Reset();
    }

    /// <summary>Set it while the card is installed: what the mouse says comes from the host.</summary>
    public PortableTvcHostInput? HostInput { get; set; }

    /// <summary>Raised when the $D5 speed value changes (write from the guest), so it can be persisted.</summary>
    public event EventHandler? SpeedChanged;

    /// <summary>The raw $D5 speed byte (used for persistence).</summary>
    public byte Speed
    {
        get { lock (_sync) { return _speed; } }
    }

    public void SetInitialSpeed(byte speed)
    {
        lock (_sync)
        {
            _speed = speed;
        }
    }

    public void RegisterInto(Tvc256kRegisterFile registers)
    {
        registers.MapReadOnly(Tvc256kRegisters.REG_USB_MOUSE_BUTTONS, _ => Ask(ReadButtons));
        registers.MapReadOnly(Tvc256kRegisters.REG_USB_MOUSE_DX, _ => Ask(ReadDeltaX));
        registers.MapReadOnly(Tvc256kRegisters.REG_USB_MOUSE_DY, _ => Ask(ReadDeltaY));
        registers.MapReadOnly(Tvc256kRegisters.REG_USB_MOUSE_DW, static _ => 0); // wheel: not implemented
        registers.Map(Tvc256kRegisters.REG_USB_MOUSE_SPEED, _ => ReadSpeed(), (_, value) => WriteSpeed(value));
    }

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input)
    {
        if (_usbMode.Mode != Tvc256kUsbMode.Mouse)
        {
            return;
        }

        lock (_sync)
        {
            double multiplier = SpeedMultiplier(_speed);
            switch (input.Kind)
            {
                case PortableTvcDisplayMouseEventKind.Move:
                    _accumulatedX += input.DeltaX * multiplier;
                    _accumulatedY += input.DeltaY * multiplier;
                    _buttons = MapButtons(input.Buttons);
                    break;

                case PortableTvcDisplayMouseEventKind.ButtonDown:
                case PortableTvcDisplayMouseEventKind.ButtonUp:
                    _buttons = MapButtons(input.Buttons);
                    break;

                case PortableTvcDisplayMouseEventKind.Leave:
                case PortableTvcDisplayMouseEventKind.CaptureLost:
                    _buttons = 0;
                    break;
            }
        }
    }

    /// <summary>Clears pending motion and button state (on a card reset or USB disconnect); keeps the
    /// flash-persisted speed.</summary>
    public void Reset()
    {
        lock (_sync)
        {
            _accumulatedX = 0;
            _accumulatedY = 0;
            _buttons = 0;
        }
    }

    /// <summary>The motion that the program has not read yet belongs to the host.</summary>
    public void SyncState(StateArchive archive)
    {
        lock (_sync)
        {
            archive.Sync(ref _speed);
        }
    }

    private byte Ask(Func<byte> read) => HostInput?.Read(read, 0) ?? read();

    private byte ReadButtons()
    {
        lock (_sync)
        {
            return _usbMode.Mode == Tvc256kUsbMode.Mouse ? _buttons : (byte)0;
        }
    }

    private byte ReadDeltaX()
    {
        lock (_sync)
        {
            return _usbMode.Mode == Tvc256kUsbMode.Mouse ? DrainDelta(ref _accumulatedX) : (byte)0;
        }
    }

    private byte ReadDeltaY()
    {
        lock (_sync)
        {
            return _usbMode.Mode == Tvc256kUsbMode.Mouse ? DrainDelta(ref _accumulatedY) : (byte)0;
        }
    }

    private byte ReadSpeed()
    {
        lock (_sync)
        {
            return _speed;
        }
    }

    private void WriteSpeed(byte value)
    {
        bool changed;
        lock (_sync)
        {
            changed = _speed != value;
            _speed = value;
        }

        if (changed && HostInput?.IsReplaying != true)
        {
            SpeedChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Takes the whole-count portion of an accumulated axis, leaves the sub-count fraction behind for
    /// smooth slow motion, and saturates the reported value to a signed byte (matching the hardware
    /// register width). Excess beyond the byte range is discarded so the cursor never lags behind.
    /// </summary>
    private static byte DrainDelta(ref double accumulator)
    {
        int whole = (int)accumulator; // truncates toward zero
        accumulator -= whole;
        if (whole > sbyte.MaxValue)
        {
            whole = sbyte.MaxValue;
        }
        else if (whole < sbyte.MinValue)
        {
            whole = sbyte.MinValue;
        }

        return (byte)(sbyte)whole;
    }

    private static double SpeedMultiplier(byte speed)
    {
        int integerPart = (speed >> 6) & 0x03;
        int fractionPart = speed & 0x1F;
        return integerPart + (fractionPart / 32.0);
    }

    private static byte MapButtons(PortableTvcDisplayMouseButtons buttons)
    {
        // Host: Left=1, Right=2, Middle=4.  Card ($D1): bit0=left, bit1=middle, bit2=right.
        byte result = 0;
        if ((buttons & PortableTvcDisplayMouseButtons.Left) != 0) result |= 0x01;
        if ((buttons & PortableTvcDisplayMouseButtons.Middle) != 0) result |= 0x02;
        if ((buttons & PortableTvcDisplayMouseButtons.Right) != 0) result |= 0x04;
        return result;
    }
}
