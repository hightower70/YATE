using System;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// The single USB port on the card is shared between a mass-storage pendrive and a mouse; the user
/// switches which one is connected. This mirrors the real card, where only one USB device is present
/// at a time.
/// </summary>
public enum Tvc256kUsbMode
{
    Drive,
    Mouse
}

/// <summary>
/// Live, switchable USB-port mode shared between the card sub-systems: the file system reports the
/// device kind on <c>REG_USB_DETECTED ($D0)</c> and the mouse receiver only emits packets while in
/// <see cref="Tvc256kUsbMode.Mouse"/>. The Config-menu toggle mutates it and the host persists the
/// value back into the expansion's configuration.
/// </summary>
public sealed class Tvc256kUsbModeState
{
    private Tvc256kUsbMode _mode;

    public Tvc256kUsbModeState(Tvc256kUsbMode initialMode)
    {
        _mode = initialMode;
    }

    /// <summary>Raised whenever <see cref="Mode"/> changes.</summary>
    public event EventHandler? Changed;

    public Tvc256kUsbMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    public static Tvc256kUsbMode Parse(string? value)
    {
        return string.Equals(value, nameof(Tvc256kUsbMode.Mouse), StringComparison.OrdinalIgnoreCase)
            ? Tvc256kUsbMode.Mouse
            : Tvc256kUsbMode.Drive;
    }
}
