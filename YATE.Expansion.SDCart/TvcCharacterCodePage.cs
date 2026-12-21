namespace YATE.Expansion.SDCart;

/// <summary>
/// TVC &lt;-&gt; Unicode character map conversion routines.
/// Ported from the legacy YATECommon.TVCCharacterCodePage (only the Unicode
/// conversions used by the SDCart file system emulation are kept).
/// </summary>
internal static class TvcCharacterCodePage
{
    private const int CharacterNumber = 18;

    private readonly struct UnicodeToTvcCharMap
    {
        public readonly char UChar;
        public readonly char TvcChar;

        public UnicodeToTvcCharMap(char unicodeChar, byte tvcChar)
        {
            UChar = unicodeChar;
            TvcChar = (char)tvcChar;
        }
    }

    /// <summary>
    /// Converts a single TVC character to its Unicode representation.
    /// </summary>
    public static char TvcCharToUnicodeChar(char tvc)
    {
        return (byte)tvc < 128 ? tvc : TvcToUnicode[(byte)tvc - 128];
    }

    /// <summary>
    /// Converts a TVC encoded string to Unicode.
    /// </summary>
    public static string TvcStringToUnicodeString(string tvcString)
    {
        var builder = new System.Text.StringBuilder(tvcString.Length);
        foreach (char c in tvcString)
        {
            builder.Append(TvcCharToUnicodeChar(c));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Converts a single Unicode character to its TVC representation.
    /// </summary>
    public static char UnicodeCharToTvcChar(char unicodeChar)
    {
        if (unicodeChar < UnicodeToTvc[0].UChar)
        {
            return unicodeChar;
        }

        int first = 0;
        int last = CharacterNumber - 1;
        while (first <= last)
        {
            int middle = (first + last) / 2;
            if (UnicodeToTvc[middle].UChar < unicodeChar)
            {
                first = middle + 1;
            }
            else if (UnicodeToTvc[middle].UChar == unicodeChar)
            {
                return UnicodeToTvc[middle].TvcChar;
            }
            else
            {
                last = middle - 1;
            }
        }

        return '\0';
    }

    /// <summary>
    /// Converts a Unicode string to TVC encoding.
    /// </summary>
    public static string UnicodeStringToTvcString(string unicodeString)
    {
        var builder = new System.Text.StringBuilder(unicodeString.Length);
        foreach (char c in unicodeString)
        {
            builder.Append(UnicodeCharToTvcChar(c));
        }

        return builder.ToString();
    }

    // TVC (0x80..0xff) -> Unicode lookup table.
    private static readonly char[] TvcToUnicode =
    {
        '\x00c1', '\x00c9', '\x00cd', '\x00d3', '\x00d6', '\x0150', '\x00da', '\x00dc', '\x0170', '\x0089', '\x008a', '\x008b', '\x008c', '\x008d', '\x008e', '\x008f',
        '\x00e1', '\x00e9', '\x00ed', '\x00f3', '\x00f6', '\x0151', '\x00fa', '\x00fc', '\x0171', '\x0099', '\x009a', '\x009b', '\x009c', '\x009d', '\x009e', '\x009f',
        '\x00a0', '\x00a1', '\x00a2', '\x00a3', '\x00a4', '\x00a5', '\x00a6', '\x00a7', '\x00a8', '\x00a9', '\x00aa', '\x00ab', '\x00ac', '\x00ad', '\x00ae', '\x00af',
        '\x00b0', '\x00b1', '\x00b2', '\x00b3', '\x00b4', '\x00b5', '\x00b6', '\x00b7', '\x00b8', '\x00b9', '\x00ba', '\x00bb', '\x00bc', '\x00bd', '\x00be', '\x00bf',
        '\x00c0', '\x00c1', '\x00c2', '\x00c3', '\x00c4', '\x00c5', '\x00c6', '\x00c7', '\x00c8', '\x00c9', '\x00ca', '\x00cb', '\x00cc', '\x00cd', '\x00ce', '\x00cf',
        '\x00d0', '\x00d1', '\x00d2', '\x00d3', '\x00d4', '\x00d5', '\x00d6', '\x00d7', '\x00d8', '\x00d9', '\x00da', '\x00db', '\x00dc', '\x00dd', '\x00de', '\x00df',
        '\x00e0', '\x00e1', '\x00e2', '\x00e3', '\x00e4', '\x00e5', '\x00e6', '\x00e7', '\x00e8', '\x00e9', '\x00ea', '\x00eb', '\x00ec', '\x00ed', '\x00ee', '\x00ef',
        '\x00f0', '\x00f1', '\x00f2', '\x00f3', '\x00f4', '\x00f5', '\x00f6', '\x00f7', '\x00f8', '\x00f9', '\x00fa', '\x00fb', '\x00fc', '\x00fd', '\x00fe', '\x00ff'
    };

    // Sorted-by-UChar Unicode -> TVC lookup table (used by binary search).
    private static readonly UnicodeToTvcCharMap[] UnicodeToTvc =
    {
        new UnicodeToTvcCharMap('\x00c1', 0x80),
        new UnicodeToTvcCharMap('\x00c9', 0x81),
        new UnicodeToTvcCharMap('\x00cd', 0x82),
        new UnicodeToTvcCharMap('\x00d3', 0x83),
        new UnicodeToTvcCharMap('\x00d6', 0x84),
        new UnicodeToTvcCharMap('\x00da', 0x86),
        new UnicodeToTvcCharMap('\x00dc', 0x87),
        new UnicodeToTvcCharMap('\x00e1', 0x90),
        new UnicodeToTvcCharMap('\x00e9', 0x91),
        new UnicodeToTvcCharMap('\x00ed', 0x92),
        new UnicodeToTvcCharMap('\x00f3', 0x93),
        new UnicodeToTvcCharMap('\x00f6', 0x94),
        new UnicodeToTvcCharMap('\x00fa', 0x96),
        new UnicodeToTvcCharMap('\x00fc', 0x97),
        new UnicodeToTvcCharMap('\x0150', 0x85),
        new UnicodeToTvcCharMap('\x0151', 0x95),
        new UnicodeToTvcCharMap('\x0170', 0x88),
        new UnicodeToTvcCharMap('\x0171', 0x98)
    };
}
