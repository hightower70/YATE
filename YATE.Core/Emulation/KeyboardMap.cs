using System.Reflection;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

/// <summary>A key of the host with what is held with it, and what the TVC sees held then.</summary>
public sealed record HostKeyPress(HostKey Key, HostKeyModifiers Modifiers, bool WithShift, bool WithCtrl, bool WithAlt);

/// <summary>
/// Which key of the TVC a key of the host presses, read from a text. The format is explained in
/// Resources/PositionKeyMapping.txt.
/// </summary>
public sealed class KeyboardMap
{
    /// <summary>Stands for a line that holds with all modifiers.</summary>
    private const HostKeyModifiers AnyModifiers = (HostKeyModifiers)(-1);

    private const HostKeyModifiers AltGr = HostKeyModifiers.Control | HostKeyModifiers.Alt;

    private readonly Dictionary<(HostKey Key, HostKeyModifiers Modifiers), Entry> _entries = new();
    private readonly List<(HostKey Key, HostKeyModifiers Modifiers, Entry Entry)> _lines = [];

    private KeyboardMap()
    {
    }

    /// <summary>The keys type the characters that are on them. Typed texts always use it.</summary>
    public static KeyboardMap Characters { get; } = Parse(CharactersText);

    /// <summary>The keys are where they are on the TVC, for games.</summary>
    public static KeyboardMap Positions { get; } = Parse(PositionsText);

    public static string CharactersText => ReadResource("DefaultKeyMapping.txt");

    public static string PositionsText => ReadResource("PositionKeyMapping.txt");

    /// <summary>The host keys are places on the keyboard, named as on a US keyboard, and not what is on them.</summary>
    public bool UsesPositions { get; private set; }

    public bool IsMapped(HostKey key, HostKeyModifiers modifiers) => Find(key, modifiers) is not null;

    internal Entry? Find(HostKey key, HostKeyModifiers modifiers) =>
        _entries.TryGetValue((key, modifiers), out Entry? entry) || _entries.TryGetValue((key, AnyModifiers), out entry) ? entry : null;

    /// <summary>
    /// The keys of the host that press a key of the TVC, in the order of the text, with Shift as well where the TVC then
    /// sees its own.
    /// </summary>
    public IReadOnlyList<HostKeyPress> GetPresses(int row, int column)
    {
        var presses = new List<HostKeyPress>();
        foreach ((HostKey key, HostKeyModifiers lineModifiers, Entry entry) in _lines.Where(line => line.Entry.Row == row && line.Entry.Column == column))
        {
            HostKeyModifiers own = key switch // held by the key itself
            {
                HostKey.LeftShift or HostKey.RightShift => HostKeyModifiers.Shift,
                HostKey.LeftCtrl or HostKey.RightCtrl => HostKeyModifiers.Control,
                HostKey.LeftAlt or HostKey.RightAlt => HostKeyModifiers.Alt,
                _ => HostKeyModifiers.None
            };
            bool isAny = lineModifiers == AnyModifiers;
            HostKeyModifiers modifiers = isAny ? HostKeyModifiers.None : lineModifiers & ~own;
            Add(modifiers);
            if (own == HostKeyModifiers.None && !modifiers.HasFlag(HostKeyModifiers.Shift) &&
                (entry.Modifiers.HasFlag(KeyModifiers.KeepShift) || isAny && (entry.Modifiers & (KeyModifiers.AddShift | KeyModifiers.RemoveShift)) == 0))
            {
                Add(modifiers | HostKeyModifiers.Shift);
            }

            void Add(HostKeyModifiers held)
            {
                // Ctrl and Alt together are AltGr, which is there to find a character and not for the TVC.
                HostKeyModifiers forTvc = held.HasFlag(AltGr) ? held & ~AltGr : held;
                var press = new HostKeyPress(
                    key,
                    held,
                    IsHeld(HostKeyModifiers.Shift, KeyModifiers.AddShift, KeyModifiers.RemoveShift),
                    IsHeld(HostKeyModifiers.Control, KeyModifiers.AddCtrl, KeyModifiers.RemoveCtrl),
                    IsHeld(HostKeyModifiers.Alt, KeyModifiers.AddAlt, KeyModifiers.RemoveAlt));
                if (!presses.Contains(press))
                {
                    presses.Add(press);
                }

                bool IsHeld(HostKeyModifiers modifier, KeyModifiers add, KeyModifiers remove) =>
                    (entry.Modifiers & add) != 0 || forTvc.HasFlag(modifier) && (entry.Modifiers & remove) == 0;
            }
        }

        return presses;
    }

    /// <exception cref="InvalidDataException">The message has the number of the wrong line.</exception>
    public static KeyboardMap Parse(string text)
    {
        var map = new KeyboardMap();
        string[] lines = text.TrimStart('\uFEFF').ReplaceLineEndings("\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = string.Concat(lines[i].Split(';')[0].Where(c => !char.IsWhiteSpace(c)));
            if (line.Length > 0)
            {
                map.AddLine(line.Split('|'), i + 1);
            }
        }

        return map;
    }

    private void AddLine(string[] fields, int lineNumber)
    {
        if (fields.Length == 2 && fields[0].Equals("HostKeys", StringComparison.OrdinalIgnoreCase))
        {
            UsesPositions = fields[1].ToUpperInvariant() switch
            {
                "POSITIONS" => true,
                "CHARACTERS" => false,
                _ => throw Error("HostKeys is Positions or Characters")
            };
            return;
        }

        if (fields.Length != 5)
        {
            throw Error("expected 5 fields");
        }

        if (!Enum.TryParse(fields[0], true, out HostKey hostKey) || !Enum.IsDefined(hostKey) || hostKey == HostKey.None)
        {
            throw Error($"unknown host key '{fields[0]}'");
        }

        hostKey = hostKey switch // both names are used
        {
            HostKey.Enter => HostKey.Return,
            HostKey.Backspace => HostKey.Back,
            _ => hostKey
        };
        bool isAny = fields[1].Equals("Any", StringComparison.OrdinalIgnoreCase);
        HostKeyModifiers hostModifiers = AnyModifiers;
        if (!isAny && !Enum.TryParse(fields[1], true, out hostModifiers))
        {
            throw Error($"unknown host modifiers '{fields[1]}'");
        }

        if (!int.TryParse(fields[2], out int row) || row is < 0 or >= PortableTvcKeyboard.KeyboardRowCount)
        {
            throw Error($"row must be between 0 and {PortableTvcKeyboard.KeyboardRowCount - 1}");
        }

        if (!int.TryParse(fields[3], out int column) || column is < 0 or > 7)
        {
            throw Error("column must be between 0 and 7");
        }

        if (!Enum.TryParse(fields[4], true, out KeyModifiers modifiers))
        {
            throw Error($"unknown TVC modifiers '{fields[4]}'");
        }

        Add(hostModifiers);
        _lines.Add((hostKey, hostModifiers, new Entry(row, column, modifiers)));
        if (isAny)
        {
            return;
        }

        if (modifiers.HasFlag(KeyModifiers.KeepShift))
        {
            Add(hostModifiers | HostKeyModifiers.Shift);
        }

        if (modifiers.HasFlag(KeyModifiers.KeepCtrl))
        {
            Add(hostModifiers | HostKeyModifiers.Control);
        }

        if (modifiers.HasFlag(KeyModifiers.KeepAlt))
        {
            Add(hostModifiers | HostKeyModifiers.Alt);
        }

        void Add(HostKeyModifiers keyModifiers)
        {
            if (!_entries.TryAdd((hostKey, keyModifiers), new Entry(row, column, modifiers)))
            {
                throw Error($"{hostKey} with {(isAny ? "Any" : keyModifiers)} is there twice");
            }
        }

        InvalidDataException Error(string message) => new($"Keyboard mapping, line {lineNumber}: {message}.");
    }

    private static string ReadResource(string name)
    {
        Assembly assembly = Assembly.GetExecutingAssembly();
        string resource = assembly.GetManifestResourceNames().First(resourceName => resourceName.EndsWith("." + name, StringComparison.OrdinalIgnoreCase));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);

        return reader.ReadToEnd();
    }

    internal sealed record Entry(int Row, int Column, KeyModifiers Modifiers);

    [Flags]
    internal enum KeyModifiers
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
}
