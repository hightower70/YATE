using YATE.Core.Platform;

namespace YATE.Core.Emulation;

/// <summary>A key of the TVC: its place in the matrix, what is on it, and where it is, in widths of a letter key.</summary>
/// <param name="ShiftedLegend">What it types with SHIFT, if that is not just the capital letter.</param>
/// <param name="FirstChoice">The host key to name when several press this one.</param>
public sealed record TvcKey(
    int Row, int Column, string Legend, string? ShiftedLegend, double X, double Y, double Width, bool IsFunctionKey, HostKey FirstChoice = HostKey.None);

/// <summary>
/// The TVC's keyboard as it looks, after the photo on the cover of the BASIC books. The joysticks are switches in the
/// same matrix, so they are here as a line of keys below it.
/// </summary>
public static class TvcKeyboardLayout
{
    public const double Width = 18;
    public const double Height = 6.5;

    /// <summary>The line of the joysticks.</summary>
    public const double JoystickY = 5.5;

    public const double Joystick1X = 0;
    public const double Joystick2X = 9.5;

    public static IReadOnlyList<TvcKey> Keys { get; } = Create();

    private static List<TvcKey> Create()
    {
        var keys = new List<TvcKey>();
        double x = 0;
        double y = 0;

        Key(0, 5, "Í");
        Key(0, 3, "0", "&");
        Key(0, 6, "1", "'");
        Key(0, 2, "2", "\"");
        Key(0, 1, "3", "+");
        Key(0, 7, "4", "!");
        Key(0, 0, "5", "%");
        Key(0, 4, "6", "/");
        Key(1, 7, "7", "=");
        Key(1, 1, "8", "(");
        Key(1, 2, "9", ")");
        Key(1, 6, "Ö");
        Key(1, 3, "Ü");
        Key(1, 5, "Ó");
        Key(1, 4, "*", "#");
        Key(1, 0, "^", "~");
        Function(8, 0, "INS");
        Function(7, 3, "ESC");

        StartLine(0.5, 1);
        Key(2, 5, "@", "`");
        Key(2, 3, ";", "$");
        Key(2, 6, "Q");
        Key(2, 2, "W");
        Key(2, 1, "E");
        Key(2, 7, "R");
        Key(2, 0, "T");
        Key(2, 4, "Z");
        Key(3, 7, "U");
        Key(3, 1, "I");
        Key(3, 2, "O");
        Key(3, 6, "P");
        Key(3, 3, "Ő");
        Key(3, 5, "Ú");
        Key(3, 4, "[", "{");
        Key(3, 0, "]", "}");
        Key(5, 0, "DEL");

        StartLine(0.75, 2);
        Key(4, 5, "<", ">");
        Key(4, 3, "\\", "|");
        Key(4, 6, "A");
        Key(4, 2, "S");
        Key(4, 1, "D");
        Key(4, 7, "F");
        Key(4, 0, "G");
        Key(4, 4, "H");
        Key(5, 7, "J");
        Key(5, 1, "K");
        Key(5, 2, "L");
        Key(5, 6, "É");
        Key(5, 3, "Á");
        Key(5, 5, "Ű");
        Function(5, 4, "RETURN", 1.5);

        StartLine(0.75, 3);
        Function(6, 5, "LOCK");
        Function(6, 3, "SHIFT", 1.5, HostKey.LeftShift);
        Key(6, 6, "Y");
        Key(6, 2, "X");
        Key(6, 1, "C");
        Key(6, 7, "V");
        Key(6, 0, "B");
        Key(6, 4, "N");
        Key(7, 7, "M");
        Key(7, 1, ",", "?");
        Key(7, 2, ".", ":");
        Key(7, 6, "-", "_");
        Function(6, 3, "SHIFT", 1.5, HostKey.RightShift);

        StartLine(2.5, 4);
        Function(7, 4, "CTRL", 1.5);
        Add(7, 5, "SPACE", null, 8, false);
        Function(7, 0, "ALT", 1.5);

        foreach ((int row, double left) in new[] { (8, Joystick1X), (9, Joystick2X) })
        {
            StartLine(left + 2.5, JoystickY);
            Function(row, 6, "←");
            Function(row, 5, "→");
            Function(row, 1, "↑");
            Function(row, 2, "↓");
            Function(row, 3, "FIRE");
            Function(row, 4, "ACC");
        }

        return keys;

        void StartLine(double left, double top) => (x, y) = (left, top);

        void Key(int row, int column, string legend, string? shifted = null) => Add(row, column, legend, shifted, 1, false);

        void Function(int row, int column, string legend, double width = 1, HostKey firstChoice = HostKey.None) =>
            Add(row, column, legend, null, width, true, firstChoice);

        void Add(int row, int column, string legend, string? shifted, double width, bool isFunctionKey, HostKey firstChoice = HostKey.None)
        {
            keys.Add(new TvcKey(row, column, legend, shifted, x, y, width, isFunctionKey, firstChoice));
            x += width;
        }
    }
}
