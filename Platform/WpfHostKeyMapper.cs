using System;
using System.Windows.Input;
using YATECommon.Platform;

namespace YATE.Platform
{
  internal static class WpfHostKeyMapper
  {
    public static HostKey MapKey(Key key)
    {
      switch (key)
      {
        case Key.OemSemicolon:
          return HostKey.Semicolon;

        case Key.OemQuestion:
          return HostKey.Slash;

        case Key.OemTilde:
          return HostKey.Backquote;

        case Key.OemOpenBrackets:
          return HostKey.LeftBracket;

        case Key.OemPipe:
          return HostKey.Backslash;

        case Key.OemCloseBrackets:
          return HostKey.RightBracket;

        case Key.OemQuotes:
          return HostKey.Quote;

        case Key.OemBackslash:
          return HostKey.IntlBackslash;

        case Key.Return:
          return HostKey.Return;

        case Key.Back:
          return HostKey.Back;
      }

      if (Enum.TryParse(key.ToString(), true, out HostKey hostKey))
        return hostKey;

      return HostKey.None;
    }

    public static HostKeyModifiers MapModifiers(ModifierKeys modifiers)
    {
      HostKeyModifiers hostModifiers = HostKeyModifiers.None;

      if ((modifiers & ModifierKeys.Shift) != 0)
        hostModifiers |= HostKeyModifiers.Shift;

      if ((modifiers & ModifierKeys.Control) != 0)
        hostModifiers |= HostKeyModifiers.Control;

      if ((modifiers & ModifierKeys.Alt) != 0)
        hostModifiers |= HostKeyModifiers.Alt;

      return hostModifiers;
    }
  }
}
