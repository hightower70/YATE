using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using YATE.Core.Emulation;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

/// <summary>
/// What is on the keys of the host's keyboard. Windows tells it for the language in use; elsewhere they are the names of
/// a US keyboard.
/// </summary>
internal sealed class HostKeyNames
{
    private const uint VirtualKeyToChar = 2;
    private const uint ScanCodeToVirtualKey = 3;
    private const int AltGrState = 6; // Ctrl and Alt

    // The names of the US keyboard, the scan code of the place, and Windows' code of the key, which is elsewhere in
    // other languages.
    private static readonly Dictionary<HostKey, (string UsName, uint ScanCode, uint VirtualKey)> s_characterKeys = CreateCharacterKeys();

    private static readonly Dictionary<HostKey, string> s_otherKeys = new()
    {
        [HostKey.Up] = "↑", [HostKey.Down] = "↓", [HostKey.Left] = "←", [HostKey.Right] = "→",
        [HostKey.Return] = "Enter", [HostKey.Escape] = "Esc", [HostKey.Back] = "Backspace", [HostKey.Insert] = "Ins", [HostKey.Delete] = "Del",
        [HostKey.PageUp] = "PgUp", [HostKey.PageDown] = "PgDn", [HostKey.Capital] = "Caps Lock",
        [HostKey.LeftShift] = "Left Shift", [HostKey.RightShift] = "Right Shift", [HostKey.LeftCtrl] = "Left Ctrl", [HostKey.RightCtrl] = "Right Ctrl",
        [HostKey.LeftAlt] = "Left Alt", [HostKey.RightAlt] = "Right Alt",
        [HostKey.Add] = "Num +", [HostKey.Subtract] = "Num -", [HostKey.Multiply] = "Num *", [HostKey.Divide] = "Num /", [HostKey.Decimal] = "Num Del"
    };

    private readonly IntPtr _layout;
    private readonly string _altGr;

    private HostKeyNames(IntPtr layout)
    {
        _layout = layout;
        _altGr = HasAltGr(layout) ? "AltGr" : "Ctrl+Alt";
    }

    /// <summary>For the language that the keyboard has now.</summary>
    public static HostKeyNames Current => new(CurrentLayout);

    public bool IsCurrent => _layout == CurrentLayout;

    private static IntPtr CurrentLayout => OperatingSystem.IsWindows() ? GetKeyboardLayout(0) : IntPtr.Zero;

    /// <param name="isPlace">The key is a place on the keyboard, see <see cref="KeyboardMap.UsesPositions"/>.</param>
    /// <returns>Null if the keyboard of this language has no such key.</returns>
    public string? GetName(HostKey key, bool isPlace)
    {
        if (!s_characterKeys.TryGetValue(key, out (string UsName, uint ScanCode, uint VirtualKey) codes))
        {
            return s_otherKeys.TryGetValue(key, out string? name) ? name
                : key is >= HostKey.NumPad0 and <= HostKey.NumPad9 ? $"Num {key - HostKey.NumPad0}"
                : key.ToString();
        }

        if (_layout == IntPtr.Zero)
        {
            return codes.UsName;
        }

        uint virtualKey = isPlace ? MapVirtualKeyEx(codes.ScanCode, ScanCodeToVirtualKey, _layout) : codes.VirtualKey;
        if (virtualKey is >= '0' and <= '9' or >= 'A' and <= 'Z')
        {
            return ((char)virtualKey).ToString();
        }

        char character = (char)(MapVirtualKeyEx(virtualKey, VirtualKeyToChar, _layout) & 0xffff); // the top bit marks dead keys

        return character > ' ' ? char.ToUpperInvariant(character).ToString() : null;
    }

    /// <summary>For example AltGr+V. Null as in <see cref="GetName"/>.</summary>
    public string? GetName(HostKeyPress press, bool isPlace)
    {
        if (GetName(press.Key, isPlace) is not { } name)
        {
            return null;
        }

        bool hasCtrl = press.Modifiers.HasFlag(HostKeyModifiers.Control);
        bool hasAlt = press.Modifiers.HasFlag(HostKeyModifiers.Alt);
        string held = (press.Modifiers.HasFlag(HostKeyModifiers.Shift) ? "Shift+" : string.Empty) +
            (hasCtrl && hasAlt ? _altGr + "+" : hasCtrl ? "Ctrl+" : hasAlt ? "Alt+" : string.Empty);

        return held + name;
    }

    private static bool HasAltGr(IntPtr layout) =>
        layout != IntPtr.Zero &&
        Enumerable.Range(' ', 0x17f - ' ').Append('€').Any(c => VkKeyScanEx((char)c, layout) is var key && key != -1 && ((key >> 8) & AltGrState) == AltGrState);

    private static Dictionary<HostKey, (string, uint, uint)> CreateCharacterKeys()
    {
        var keys = new Dictionary<HostKey, (string, uint, uint)>();
        AddLine(0x02, "1234567890");
        AddLine(0x10, "QWERTYUIOP");
        AddLine(0x1e, "ASDFGHJKL");
        AddLine(0x2c, "ZXCVBNM");
        keys[HostKey.Backquote] = ("`", 0x29, 0xc0);
        keys[HostKey.Minus] = ("-", 0x0c, 0xbd);
        keys[HostKey.Equal] = ("=", 0x0d, 0xbb);
        keys[HostKey.LeftBracket] = ("[", 0x1a, 0xdb);
        keys[HostKey.RightBracket] = ("]", 0x1b, 0xdd);
        keys[HostKey.Backslash] = ("\\", 0x2b, 0xdc);
        keys[HostKey.Semicolon] = (";", 0x27, 0xba);
        keys[HostKey.Quote] = ("'", 0x28, 0xde);
        keys[HostKey.IntlBackslash] = ("<", 0x56, 0xe2);
        keys[HostKey.Comma] = (",", 0x33, 0xbc);
        keys[HostKey.Period] = (".", 0x34, 0xbe);
        keys[HostKey.Slash] = ("/", 0x35, 0xbf);

        return keys;

        void AddLine(uint scanCode, string characters)
        {
            foreach (char c in characters)
            {
                keys[char.IsDigit(c) ? HostKey.D0 + (c - '0') : HostKey.A + (c - 'A')] = (c.ToString(), scanCode++, c);
            }
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetKeyboardLayout(uint thread);

    [DllImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr layout);

    [DllImport("user32.dll", EntryPoint = "VkKeyScanExW")]
    private static extern short VkKeyScanEx([MarshalAs(UnmanagedType.U2)] char character, IntPtr layout);
}
