using System;

namespace YATECommon.Platform
{
  public enum HostKey
  {
    None,
    A, B, C, D, E, F, G, H, I, J, K, L, M,
    N, O, P, Q, R, S, T, U, V, W, X, Y, Z,
    D0, D1, D2, D3, D4, D5, D6, D7, D8, D9,
    Enter,
    Escape,
    Space,
    Back,
    Backspace,
    Tab,
    Return,
    Left,
    Right,
    Up,
    Down,
    Home,
    Insert,
    Capital,
    LeftShift,
    RightShift,
    LeftCtrl,
    RightCtrl,
    LeftAlt,
    RightAlt,
    Add,
    Subtract,
    Multiply,
    Divide,
    Decimal,
    NumPad0,
    NumPad1,
    NumPad2,
    NumPad3,
    NumPad4,
    NumPad5,
    NumPad6,
    NumPad7,
    NumPad8,
    NumPad9,
    Semicolon,
    Slash,
    Backquote,
    Backslash,
    RightBracket,
    IntlBackslash,
    Comma,
    Minus,
    LeftBracket,
    Period,
    Equal,
    Quote,

    Oem1 = Semicolon,
    Oem2 = Slash,
    Oem3 = Backquote,
    Oem5 = Backslash,
    Oem6 = RightBracket,
    Oem102 = IntlBackslash,
    OemBackslash = IntlBackslash,
    OemComma = Comma,
    OemMinus = Minus,
    OemOpenBrackets = LeftBracket,
    OemPeriod = Period,
    OemPlus = Equal,
    OemQuotes = Quote,
    F1, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12
  }

  [Flags]
  public enum HostKeyModifiers
  {
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4
  }

  public interface IHostKeyboardInput
  {
    void KeyDown(HostKey key, HostKeyModifiers modifiers);
    void KeyUp(HostKey key, HostKeyModifiers modifiers);
  }
}
