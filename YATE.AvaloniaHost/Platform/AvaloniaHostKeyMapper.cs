using System;
using Avalonia.Input;
using YATE.Core.Platform;

namespace YATE.AvaloniaHost.Platform;

internal static class AvaloniaHostKeyMapper
{
    public static HostKey ToHostKey(Key key)
    {
        string keyName = key.ToString();

        if (keyName.Length == 1 && keyName[0] >= 'A' && keyName[0] <= 'Z')
        {
            return Enum.Parse<HostKey>(keyName);
        }

        if (keyName.Length == 2 && keyName[0] == 'D' && keyName[1] >= '0' && keyName[1] <= '9')
        {
            return Enum.Parse<HostKey>(keyName);
        }

        if (keyName.Length is 2 or 3 && keyName[0] == 'F' && int.TryParse(keyName[1..], out int functionKey) && functionKey is >= 1 and <= 12)
        {
            return Enum.Parse<HostKey>(keyName);
        }

        return keyName switch
        {
            "Return" => HostKey.Return,
            "Enter" => HostKey.Return,
            "Back" => HostKey.Back,
            "Backspace" => HostKey.Back,
            "Esc" => HostKey.Escape,
            "Escape" => HostKey.Escape,
            "CapsLock" => HostKey.Capital,
            "LShiftKey" => HostKey.LeftShift,
            "RShiftKey" => HostKey.RightShift,
            "LeftShift" => HostKey.LeftShift,
            "RightShift" => HostKey.RightShift,
            "LControlKey" => HostKey.LeftCtrl,
            "RControlKey" => HostKey.RightCtrl,
            "LeftCtrl" => HostKey.LeftCtrl,
            "RightCtrl" => HostKey.RightCtrl,
            "LeftControl" => HostKey.LeftCtrl,
            "RightControl" => HostKey.RightCtrl,
            "LMenu" => HostKey.LeftAlt,
            "RMenu" => HostKey.RightAlt,
            "LeftAlt" => HostKey.LeftAlt,
            "RightAlt" => HostKey.RightAlt,
            "Prior" => HostKey.PageUp,
            "Next" => HostKey.PageDown,
            "OemSemicolon" => HostKey.Semicolon,
            "OemQuestion" => HostKey.Slash,
            "OemTilde" => HostKey.Backquote,
            "OemOpenBrackets" => HostKey.LeftBracket,
            "OemCloseBrackets" => HostKey.RightBracket,
            "OemPipe" => HostKey.Backslash,
            "OemBackslash" => HostKey.IntlBackslash,
            "Oem102" => HostKey.IntlBackslash,
            "OemQuotes" => HostKey.Quote,
            "OemPlus" => HostKey.Equal,
            "OemMinus" => HostKey.Minus,
            "OemComma" => HostKey.Comma,
            "OemPeriod" => HostKey.Period,
            _ when Enum.TryParse(keyName, out HostKey hostKey) => hostKey,
            _ => HostKey.None
        };
    }

    /// <summary>The place of a key, with the name it has on a US keyboard.</summary>
    public static HostKey ToHostKey(PhysicalKey key) => key switch
    {
        >= PhysicalKey.A and <= PhysicalKey.Z => HostKey.A + (key - PhysicalKey.A),
        >= PhysicalKey.Digit0 and <= PhysicalKey.Digit9 => HostKey.D0 + (key - PhysicalKey.Digit0),
        >= PhysicalKey.NumPad0 and <= PhysicalKey.NumPad9 => HostKey.NumPad0 + (key - PhysicalKey.NumPad0),
        >= PhysicalKey.F1 and <= PhysicalKey.F12 => HostKey.F1 + (key - PhysicalKey.F1),
        PhysicalKey.BracketLeft => HostKey.LeftBracket,
        PhysicalKey.BracketRight => HostKey.RightBracket,
        PhysicalKey.ShiftLeft => HostKey.LeftShift,
        PhysicalKey.ShiftRight => HostKey.RightShift,
        PhysicalKey.ControlLeft => HostKey.LeftCtrl,
        PhysicalKey.ControlRight => HostKey.RightCtrl,
        PhysicalKey.AltLeft => HostKey.LeftAlt,
        PhysicalKey.AltRight => HostKey.RightAlt,
        PhysicalKey.CapsLock => HostKey.Capital,
        PhysicalKey.Enter or PhysicalKey.NumPadEnter => HostKey.Return,
        PhysicalKey.Backspace => HostKey.Back,
        PhysicalKey.ArrowUp => HostKey.Up,
        PhysicalKey.ArrowDown => HostKey.Down,
        PhysicalKey.ArrowLeft => HostKey.Left,
        PhysicalKey.ArrowRight => HostKey.Right,
        PhysicalKey.NumPadAdd => HostKey.Add,
        PhysicalKey.NumPadSubtract => HostKey.Subtract,
        PhysicalKey.NumPadMultiply => HostKey.Multiply,
        PhysicalKey.NumPadDivide => HostKey.Divide,
        PhysicalKey.NumPadDecimal => HostKey.Decimal,
        _ => Enum.TryParse(key.ToString(), out HostKey hostKey) ? hostKey : HostKey.None
    };

    public static HostKeyModifiers ToHostKeyModifiers(KeyModifiers modifiers)
    {
        string modifierNames = modifiers.ToString();
        HostKeyModifiers hostModifiers = HostKeyModifiers.None;

        if (modifierNames.Contains("Shift", StringComparison.Ordinal))
        {
            hostModifiers |= HostKeyModifiers.Shift;
        }

        if (modifierNames.Contains("Control", StringComparison.Ordinal))
        {
            hostModifiers |= HostKeyModifiers.Control;
        }

        if (modifierNames.Contains("Alt", StringComparison.Ordinal))
        {
            hostModifiers |= HostKeyModifiers.Alt;
        }

        return hostModifiers;
    }
}
