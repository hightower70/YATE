using System.Reflection;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public sealed class PortableTvcKeyboard : IHostKeyboardInput, IPortableTvcState
{
    public const int KeyboardRowCount = 16;
    private const int PressedKeyCount = 16;

    [Flags]
    private enum KeyModifiers
    {
        None = 0,

        RemoveShift = 0x0001,
        AddShift = 0x0002,
        KeepShift = 0x0004,

        RemoveCtrl = 0x0010,
        AddCtrl = 0x0020,
        KeepCtrl = 0x0040,

        RemoveAlt = 0x0100,
        AddAlt = 0x0200,
        KeepAlt = 0x0400,

        RemoveAll = RemoveShift | RemoveCtrl | RemoveAlt,
        KeepAll = KeepShift | KeepCtrl | KeepAlt
    }

    private sealed class KeyMappingEntry
    {
        public KeyMappingEntry(HostKey hostKey, HostKeyModifiers hostModifiers, int row, int column, KeyModifiers modifiers)
        {
            HostKey = hostKey;
            HostModifiers = hostModifiers;
            Row = row;
            Column = column;
            Modifiers = modifiers;
        }

        public HostKey HostKey { get; }
        public HostKeyModifiers HostModifiers { get; }
        public int Row { get; }
        public int Column { get; }
        public KeyModifiers Modifiers { get; }
    }

    private readonly byte[] _keyboardMatrix = new byte[KeyboardRowCount];
    private readonly HostKey[] _pressedKeys = new HostKey[PressedKeyCount];
    private readonly HostKeyModifiers[] _pressedKeyModifiers = new HostKeyModifiers[PressedKeyCount];
    private readonly Dictionary<(HostKey Key, HostKeyModifiers Modifiers), KeyMappingEntry> _keyMapping;
    private readonly KeyMappingEntry _shiftKey;
    private readonly KeyMappingEntry _ctrlKey;
    private readonly KeyMappingEntry _altKey;
    private byte _selectedRow;
    private Func<byte>? _joystick1Provider;
    private Func<byte>? _joystick2Provider;

    public PortableTvcKeyboard(PortableTvcPorts ports)
    {
        Reset();

        _keyMapping = LoadDefaultKeyMapping();
        _shiftKey = FindMapping(HostKey.LeftShift, HostKeyModifiers.Shift);
        _ctrlKey = FindMapping(HostKey.LeftCtrl, HostKeyModifiers.Control);
        _altKey = FindMapping(HostKey.LeftAlt, HostKeyModifiers.Alt);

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

    public bool IsMapped(HostKey key, HostKeyModifiers modifiers)
    {
        return key != HostKey.None && _keyMapping.ContainsKey((key, modifiers));
    }

    public void Reset()
    {
        _selectedRow = 0;

        for (int i = 0; i < _keyboardMatrix.Length; i++)
        {
            _keyboardMatrix[i] = 0xff;
        }

        for (int i = 0; i < _pressedKeys.Length; i++)
        {
            _pressedKeys[i] = HostKey.None;
            _pressedKeyModifiers[i] = HostKeyModifiers.None;
        }
    }

    public void KeyDown(HostKey key, HostKeyModifiers modifiers)
    {
        if (key == HostKey.None)
        {
            return;
        }

        for (int i = 0; i < _pressedKeys.Length; i++)
        {
            if (_pressedKeys[i] == key)
            {
                _pressedKeyModifiers[i] = modifiers;
                UpdateKeyboardMatrix();
                return;
            }
        }

        for (int i = 0; i < _pressedKeys.Length; i++)
        {
            if (_pressedKeys[i] == HostKey.None)
            {
                _pressedKeys[i] = key;
                _pressedKeyModifiers[i] = modifiers;
                UpdateKeyboardMatrix();
                return;
            }
        }
    }

    public void KeyUp(HostKey key, HostKeyModifiers modifiers)
    {
        if (key == HostKey.None)
        {
            return;
        }

        for (int i = 0; i < _pressedKeys.Length; i++)
        {
            if (_pressedKeys[i] == key)
            {
                _pressedKeys[i] = HostKey.None;
                _pressedKeyModifiers[i] = HostKeyModifiers.None;
            }
        }

        UpdateKeyboardMatrix();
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
        byte[] keyboardMatrix = new byte[KeyboardRowCount];
        Array.Fill<byte>(keyboardMatrix, 0xff);

        KeyModifiers modifiers = KeyModifiers.None;

        for (int i = 0; i < _pressedKeys.Length; i++)
        {
            if (_pressedKeys[i] == HostKey.None)
            {
                continue;
            }

            if (_keyMapping.TryGetValue((_pressedKeys[i], _pressedKeyModifiers[i]), out KeyMappingEntry entry))
            {
                keyboardMatrix[entry.Row] &= (byte)~(1 << entry.Column);
                modifiers |= entry.Modifiers;
            }
        }

        ApplyModifierKey(keyboardMatrix, _shiftKey, modifiers, KeyModifiers.AddShift, KeyModifiers.RemoveShift);
        ApplyModifierKey(keyboardMatrix, _ctrlKey, modifiers, KeyModifiers.AddCtrl, KeyModifiers.RemoveCtrl);
        ApplyModifierKey(keyboardMatrix, _altKey, modifiers, KeyModifiers.AddAlt, KeyModifiers.RemoveAlt);

        Array.Copy(keyboardMatrix, _keyboardMatrix, KeyboardRowCount);
    }

    private static void ApplyModifierKey(byte[] keyboardMatrix, KeyMappingEntry modifierKey, KeyModifiers modifiers, KeyModifiers addModifier, KeyModifiers removeModifier)
    {
        if (modifierKey is null)
        {
            return;
        }

        if ((modifiers & removeModifier) != 0)
        {
            keyboardMatrix[modifierKey.Row] |= (byte)(1 << modifierKey.Column);
        }

        if ((modifiers & addModifier) != 0)
        {
            keyboardMatrix[modifierKey.Row] &= (byte)~(1 << modifierKey.Column);
        }
    }

    private KeyMappingEntry FindMapping(HostKey key, HostKeyModifiers modifiers)
    {
        _keyMapping.TryGetValue((key, modifiers), out KeyMappingEntry entry);
        return entry;
    }

    private static Dictionary<(HostKey Key, HostKeyModifiers Modifiers), KeyMappingEntry> LoadDefaultKeyMapping()
    {
        string resourceName = Assembly.GetExecutingAssembly()
            .GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(".DefaultKeyMapping.txt", StringComparison.OrdinalIgnoreCase));

        if (resourceName is null)
        {
            throw new InvalidDataException("Keyboard mapping resource is missing.");
        }

        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName)
            ?? throw new InvalidDataException("Keyboard mapping resource stream is missing.");

        return LoadKeyMapping(stream);
    }

    private static Dictionary<(HostKey Key, HostKeyModifiers Modifiers), KeyMappingEntry> LoadKeyMapping(Stream stream)
    {
        Dictionary<(HostKey Key, HostKeyModifiers Modifiers), KeyMappingEntry> keyMapping = new();

        using StreamReader reader = new(stream);
        int lineNumber = 0;

        while (!reader.EndOfStream)
        {
            string line = reader.ReadLine();
            lineNumber++;

            int commentPosition = line.IndexOf(';');
            if (commentPosition >= 0)
            {
                line = line[..commentPosition];
            }

            line = line.Replace(" ", string.Empty, StringComparison.Ordinal);
            line = line.Replace("\t", string.Empty, StringComparison.Ordinal);

            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string[] fields = line.Split('|');
            if (fields.Length != 5)
            {
                throw new InvalidDataException($"Invalid keyboard mapping at line {lineNumber}: expected 5 fields.");
            }

            if (!Enum.TryParse(fields[0], true, out HostKey hostKey))
            {
                throw new InvalidDataException($"Invalid keyboard mapping at line {lineNumber}: unknown host key '{fields[0]}'.");
            }

            if (!Enum.TryParse(fields[1], true, out HostKeyModifiers hostModifiers))
            {
                throw new InvalidDataException($"Invalid keyboard mapping at line {lineNumber}: unknown host modifiers '{fields[1]}'.");
            }

            if (!int.TryParse(fields[2], out int row) || row < 0 || row >= KeyboardRowCount)
            {
                throw new InvalidDataException($"Invalid keyboard mapping at line {lineNumber}: row must be between 0 and {KeyboardRowCount - 1}.");
            }

            if (!int.TryParse(fields[3], out int column) || column < 0 || column > 7)
            {
                throw new InvalidDataException($"Invalid keyboard mapping at line {lineNumber}: column must be between 0 and 7.");
            }

            if (!Enum.TryParse(fields[4], true, out KeyModifiers keyModifiers))
            {
                throw new InvalidDataException($"Invalid keyboard mapping at line {lineNumber}: unknown TVC modifiers '{fields[4]}'.");
            }

            AddKeyMappingEntry(keyMapping, hostKey, hostModifiers, row, column, keyModifiers, lineNumber);

            if (keyModifiers.HasFlag(KeyModifiers.KeepShift))
            {
                AddKeyMappingEntry(keyMapping, hostKey, hostModifiers | HostKeyModifiers.Shift, row, column, keyModifiers, lineNumber);
            }

            if (keyModifiers.HasFlag(KeyModifiers.KeepCtrl))
            {
                AddKeyMappingEntry(keyMapping, hostKey, hostModifiers | HostKeyModifiers.Control, row, column, keyModifiers, lineNumber);
            }

            if (keyModifiers.HasFlag(KeyModifiers.KeepAlt))
            {
                AddKeyMappingEntry(keyMapping, hostKey, hostModifiers | HostKeyModifiers.Alt, row, column, keyModifiers, lineNumber);
            }
        }

        return keyMapping;
    }

    private static void AddKeyMappingEntry(
        Dictionary<(HostKey Key, HostKeyModifiers Modifiers), KeyMappingEntry> keyMapping,
        HostKey hostKey,
        HostKeyModifiers hostModifiers,
        int row,
        int column,
        KeyModifiers keyModifiers,
        int lineNumber)
    {
        (HostKey Key, HostKeyModifiers Modifiers) key = (hostKey, hostModifiers);

        if (keyMapping.TryGetValue(key, out KeyMappingEntry existingEntry))
        {
            throw new InvalidDataException($"Duplicate keyboard mapping at line {lineNumber}: {hostKey} with {hostModifiers} is already mapped to row {existingEntry.Row}, column {existingEntry.Column}.");
        }

        keyMapping.Add(key, new KeyMappingEntry(hostKey, hostModifiers, row, column, keyModifiers));
    }
}
