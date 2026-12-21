using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.Automation;

/// <summary>Turns text and key names into the keys that YATE's default keyboard mapping expects.</summary>
public static class KeyboardText
{
    private const HostKeyModifiers AltGr = HostKeyModifiers.Alt | HostKeyModifiers.Control;

    // Has to come before Characters, which is made from it.
    private static readonly HostKey[] HungarianKeys =
    [
        HostKey.Quote, HostKey.Semicolon, HostKey.IntlBackslash, HostKey.Equal, HostKey.Backquote, HostKey.LeftBracket,
        HostKey.RightBracket, HostKey.Slash, HostKey.Backslash
    ];

    private static readonly Dictionary<char, TypedKey> Characters = CreateCharacters();

    /// <summary>
    /// The keys that type a text on the TVC's Hungarian keyboard. Letters keep their case as long as the TVC's own LOCK
    /// is off. A line feed becomes RETURN.
    /// </summary>
    /// <exception cref="FormatException">The TVC's keyboard does not have a character.</exception>
    public static IReadOnlyList<TypedKey> Parse(string text)
    {
        var keys = new List<TypedKey>(text.Length);
        foreach (char c in text.Replace("\r\n", "\n"))
        {
            keys.Add(Characters.TryGetValue(c, out TypedKey key)
                ? key
                : throw new FormatException($"The TVC's keyboard cannot type '{c}' (U+{(int)c:X4})."));
        }

        return keys;
    }

    /// <summary>
    /// One key with or without a modifier: <c>Return</c>, <c>Escape</c>, <c>Up</c>, <c>F</c>, <c>Shift+A</c>,
    /// <c>Ctrl+Escape</c>.
    /// </summary>
    public static TypedKey ParseKey(string name, int frames)
    {
        string[] parts = name.Split('+', StringSplitOptions.TrimEntries);
        HostKeyModifiers modifiers = HostKeyModifiers.None;
        foreach (string part in parts[..^1])
        {
            modifiers |= part.ToUpperInvariant() switch
            {
                "SHIFT" => HostKeyModifiers.Shift,
                "CTRL" or "CONTROL" => HostKeyModifiers.Control,
                "ALT" => HostKeyModifiers.Alt,
                _ => throw new FormatException($"Unknown modifier '{part}'. Use Shift, Ctrl or Alt.")
            };
        }

        string keyName = parts[^1];
        HostKey key = keyName.ToUpperInvariant() switch
        {
            "ENTER" or "RETURN" => HostKey.Return,
            "ESC" => HostKey.Escape,
            "BACKSPACE" or "DEL" or "DELETE" => HostKey.Back,
            "INS" => HostKey.Insert,
            "LOCK" => HostKey.Capital,
            "FIRE" => HostKey.Tab,
            [>= '0' and <= '9' and var digit] => HostKey.D0 + (digit - '0'),
            _ => Enum.TryParse(keyName, ignoreCase: true, out HostKey parsed) && !char.IsDigit(keyName[0]) ? parsed : HostKey.None
        };
        if (key == HostKey.None)
        {
            throw new FormatException(
                $"Unknown key '{name}'. Examples: A, 7, Space, Return, Escape, Backspace, Insert, Lock, Up, Down, Left, Right, Fire, Shift+A, Ctrl+Escape.");
        }

        return new TypedKey(key, modifiers, Math.Max(1, frames));
    }

    private static Dictionary<char, TypedKey> CreateCharacters()
    {
        var keys = new Dictionary<char, TypedKey>
        {
            [' '] = new(HostKey.Space),
            ['\n'] = new(HostKey.Return),
        };
        for (char c = 'a'; c <= 'z'; c++)
        {
            keys[c] = new TypedKey(HostKey.A + (c - 'a'));
            keys[char.ToUpperInvariant(c)] = new TypedKey(HostKey.A + (c - 'a'), HostKeyModifiers.Shift);
        }

        for (char c = '0'; c <= '9'; c++)
        {
            keys[c] = new TypedKey(HostKey.D0 + (c - '0'));
        }

        Add("áéíóöőúüű", HostKeyModifiers.None, HungarianKeys);
        Add("ÁÉÍÓÖŐÚÜŰ", HostKeyModifiers.Shift, HungarianKeys);
        Add(".,-", HostKeyModifiers.None, HostKey.Period, HostKey.Comma, HostKey.Minus);
        Add(":?_", HostKeyModifiers.Shift, HostKey.Period, HostKey.Comma, HostKey.Minus);
        Add("'\"+!%/=()", HostKeyModifiers.Shift, HostKey.D1, HostKey.D2, HostKey.D3, HostKey.D4, HostKey.D5, HostKey.D6, HostKey.D7, HostKey.D8, HostKey.D9);
        Add("*#^~@`;$[{]}<>\\|&", AltGr,
            HostKey.Minus, HostKey.X, HostKey.D3, HostKey.D1, HostKey.V, HostKey.D7, HostKey.Comma, HostKey.Semicolon,
            HostKey.F, HostKey.B, HostKey.G, HostKey.N, HostKey.IntlBackslash, HostKey.Y, HostKey.Q, HostKey.W, HostKey.C);

        return keys;

        void Add(string characters, HostKeyModifiers modifiers, params HostKey[] hostKeys)
        {
            for (int i = 0; i < characters.Length; i++)
            {
                keys[characters[i]] = new TypedKey(hostKeys[i], modifiers);
            }
        }
    }
}
