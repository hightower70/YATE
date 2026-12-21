using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public sealed class PortableTvcKeyboard : IHostKeyboardInput, IPortableTvcState
{
    public const int KeyboardRowCount = 16;
    private const int PressedKeyCount = 16;

    /// <summary>Eight rows of keys and two joysticks.</summary>
    private const int WiredRowCount = 10;

    private readonly byte[] _keyboardMatrix = new byte[KeyboardRowCount];
    private readonly PressedKey?[] _pressedKeys = new PressedKey?[PressedKeyCount];
    private byte _selectedRow;
    private Func<byte>? _joystick1Provider;
    private Func<byte>? _joystick2Provider;

    public PortableTvcKeyboard(PortableTvcPorts ports)
    {
        Reset();

        ports.AddPortWriter(0x03, PortWrite03H);
        ports.AddPortReader(0x58, PortRead58H);
        ports.AddPortReset(0x03, Reset);
        ports.AddPortReset(0x58, Reset);
    }

    /// <summary>
    /// Sees every row of keys that the program reads, joysticks included, and can replace it. The machine gets no other
    /// input while it runs, so whoever notes these values can repeat a run exactly.
    /// </summary>
    internal Func<int, byte, byte>? RowFilter { get; set; }

    /// <summary>The pressed keys belong to the user, not to the machine, so they are not part of its state.</summary>
    public void SyncState(StateArchive archive) => archive.Sync(ref _selectedRow);

    public void SetJoystickProviders(Func<byte>? joystick1, Func<byte>? joystick2)
    {
        _joystick1Provider = joystick1;
        _joystick2Provider = joystick2;
    }

    public void Reset()
    {
        _selectedRow = 0;

        for (int i = 0; i < _keyboardMatrix.Length; i++)
        {
            _keyboardMatrix[i] = 0xff;
        }

        Array.Clear(_pressedKeys);
    }

    public void KeyDown(HostKey key, HostKeyModifiers modifiers) => KeyDown(key, modifiers, KeyboardMap.Characters);

    public void KeyDown(HostKey key, HostKeyModifiers modifiers, KeyboardMap map)
    {
        if (key == HostKey.None)
        {
            return;
        }

        int index = Array.FindIndex(_pressedKeys, pressed => pressed?.Key == key);
        if (index < 0)
        {
            index = Array.IndexOf(_pressedKeys, null);
        }

        if (index >= 0)
        {
            _pressedKeys[index] = new PressedKey(key, map.Find(key, modifiers));
            UpdateKeyboardMatrix();
        }
    }

    public void KeyUp(HostKey key, HostKeyModifiers modifiers)
    {
        int index = Array.FindIndex(_pressedKeys, pressed => pressed?.Key == key);
        if (index >= 0)
        {
            _pressedKeys[index] = null;
            UpdateKeyboardMatrix();
        }
    }

    private void PortWrite03H(ushort address, byte data)
    {
        _selectedRow = (byte)(data & 0x0f);
    }

    private void PortRead58H(ushort address, ref byte data)
    {
        // Joystick 1 is on row 8, Joystick 2 is on row 9
        if (_selectedRow == 8 && _joystick1Provider != null)
        {
            data = (byte)(_keyboardMatrix[_selectedRow] & _joystick1Provider());
        }
        else if (_selectedRow == 9 && _joystick2Provider != null)
        {
            data = (byte)(_keyboardMatrix[_selectedRow] & _joystick2Provider());
        }
        else
        {
            data = _keyboardMatrix[_selectedRow];
        }

        if (RowFilter is not null)
        {
            data = RowFilter(_selectedRow, data);
        }
    }

    private void UpdateKeyboardMatrix()
    {
        byte[] pressed = new byte[KeyboardRowCount]; // 1 is a closed switch
        KeyboardMap.KeyModifiers modifiers = KeyboardMap.KeyModifiers.None;
        foreach (PressedKey? key in _pressedKeys)
        {
            if (key?.Entry is { } entry)
            {
                pressed[entry.Row] |= (byte)(1 << entry.Column);
                modifiers |= entry.Modifiers;
            }
        }

        ApplyModifiers(ref pressed[6], 3, KeyboardMap.KeyModifiers.AddShift, KeyboardMap.KeyModifiers.RemoveShift);
        ApplyModifiers(ref pressed[7], 4, KeyboardMap.KeyModifiers.AddCtrl, KeyboardMap.KeyModifiers.RemoveCtrl);
        ApplyModifiers(ref pressed[7], 0, KeyboardMap.KeyModifiers.AddAlt, KeyboardMap.KeyModifiers.RemoveAlt);

        for (int row = 0; row < KeyboardRowCount; row++)
        {
            _keyboardMatrix[row] = (byte)~GetConnectedColumns(pressed, row);
        }

        void ApplyModifiers(ref byte row, int column, KeyboardMap.KeyModifiers add, KeyboardMap.KeyModifiers remove)
        {
            if ((modifiers & add) != 0)
            {
                row |= (byte)(1 << column);
            }
            else if ((modifiers & remove) != 0)
            {
                row &= (byte)~(1 << column);
            }
        }
    }

    /// <summary>
    /// The switches have no diodes, so a pressed key connects its row with its column in both directions: with three
    /// corners of a rectangle pressed, the TVC sees the fourth as well.
    /// </summary>
    private static byte GetConnectedColumns(byte[] pressed, int row)
    {
        byte columns = pressed[row];
        while (true)
        {
            byte reached = columns;
            for (int i = 0; i < WiredRowCount && row < WiredRowCount; i++)
            {
                if ((pressed[i] & reached) != 0)
                {
                    reached |= pressed[i];
                }
            }

            if (reached == columns)
            {
                return columns;
            }

            columns = reached;
        }
    }

    private sealed record PressedKey(HostKey Key, KeyboardMap.Entry? Entry);
}
