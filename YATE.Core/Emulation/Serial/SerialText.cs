#nullable enable

using System.Text;

namespace YATE.Core.Emulation.Serial;

/// <summary>Text for and from the serial line in the window.</summary>
public static class SerialText
{
    /// <summary>Turns \r, \n, \t, \\ and \xNN into their bytes; other characters are sent as their low byte.</summary>
    public static byte[] Parse(string text)
    {
        var bytes = new List<byte>();
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < text.Length)
            {
                char next = text[i + 1];
                if (next is 'r' or 'n' or 't' or '\\')
                {
                    bytes.Add(next switch { 'r' => (byte)13, 'n' => (byte)10, 't' => (byte)9, _ => (byte)'\\' });
                    i++;
                    continue;
                }

                if (next == 'x' && i + 3 < text.Length && byte.TryParse(text.AsSpan(i + 2, 2), System.Globalization.NumberStyles.HexNumber, null, out byte value))
                {
                    bytes.Add(value);
                    i += 3;
                    continue;
                }
            }

            bytes.Add((byte)c);
        }

        return [.. bytes];
    }

    /// <summary>What the TVC sent, each byte as a character, as text that can be read.</summary>
    public static string Show(string bytes)
    {
        var text = new StringBuilder();
        char previous = '\0';
        foreach (char c in bytes)
        {
            if (c == '\n' && previous == '\r')
            {
                previous = c;
                continue;
            }

            previous = c;
            text.Append(c switch
            {
                '\r' => '\n',
                '\n' or '\t' => c,
                < ' ' or (char)0x7f => '·',
                _ => PortableTvcPrinter.TvcCharacterCodePage.TvcCharToUnicodeChar(c)
            });
        }

        return text.ToString();
    }
}
