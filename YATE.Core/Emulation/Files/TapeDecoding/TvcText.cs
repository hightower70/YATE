#nullable enable

namespace YATE.Core.Emulation.Files.TapeDecoding;

/// <summary>
/// The TVC's characters in names on tapes: ASCII, the Hungarian accented letters at 80h-88h and 90h-98h, and the rest
/// as Latin-1, as TVCTape reads them.
/// </summary>
public static class TvcText
{
    private const string Capitals = "ÁÉÍÓÖŐÚÜŰ";
    private const string SmallLetters = "áéíóöőúüű";

    public static string ToUnicode(ReadOnlySpan<byte> text)
    {
        char[] chars = new char[text.Length];
        for (int i = 0; i < text.Length; i++)
        {
            byte c = text[i];
            chars[i] = c switch
            {
                >= 0x80 and <= 0x88 => Capitals[c - 0x80],
                >= 0x90 and <= 0x98 => SmallLetters[c - 0x90],
                0 => ' ',
                _ => (char)c
            };
        }

        return new string(chars);
    }

    /// <summary>A character that the TVC does not have becomes a question mark.</summary>
    public static byte[] ToTvc(string text) => [.. text.Select(ToTvc)];

    private static byte ToTvc(char c)
    {
        int capital = Capitals.IndexOf(c), small = SmallLetters.IndexOf(c);

        return capital >= 0 ? (byte)(0x80 + capital)
            : small >= 0 ? (byte)(0x90 + small)
            : c is >= ' ' and < (char)0x7f or >= (char)0xa0 and <= (char)0xff ? (byte)c
            : (byte)'?';
    }
}
