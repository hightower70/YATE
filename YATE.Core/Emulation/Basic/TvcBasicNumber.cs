using System.Globalization;
using System.Text;

namespace YATE.Core.Emulation.Basic;

/// <summary>
/// A number of TVC BASIC 1.2: decimal floating point, 12 BCD digits with a power of ten. It converts between the three
/// layouts the ROM uses and reads number literals the way the ROM does (F914h).
/// <list type="bullet">
/// <item>BASIC stack, 9 bytes at IY: 09h, 6 mantissa bytes (lowest digit pair first), a 00h guard byte, the exponent.</item>
/// <item>Constant, 7 bytes (the ROM's table at C111h, the X and Y registers at 19C0h and 19C7h): the stack entry without
/// its 09h and guard byte.</item>
/// <item>Variable, 6 bytes: the constant without its lowest digit pair, so 10 digits. The ROM rounds to 10 digits when it
/// stores a variable (F767h).</item>
/// </list>
/// The exponent byte is 40h + the power of ten of the first digit, with the sign in bit 7. Zero is all zero bytes.
/// </summary>
public readonly struct TvcBasicNumber : IEquatable<TvcBasicNumber>
{
    public const int Digits = 12;
    public const int VariableDigits = 10;
    public const int StackSize = 9;
    public const int ConstantSize = 7;
    public const int VariableSize = 6;
    public const byte StackNumberId = 0x09;

    /// <summary>The largest power of ten the exponent byte can hold (7Eh - 40h; 7Fh is overflow for the ROM).</summary>
    public const int MaxExponent = 0x3e;

    /// <summary>The smallest power of ten (exponent byte 00h; F914h reads 1E-64 as a number, 1E-65 as zero).</summary>
    public const int MinExponent = -0x40;

    private readonly byte[] _mantissa; // 6 bytes, lowest digit pair first, as in memory

    private TvcBasicNumber(byte[] mantissa, int exponent, bool negative)
    {
        _mantissa = mantissa;
        Exponent = exponent;
        IsNegative = negative;
    }

    public static TvcBasicNumber Zero => default;

    /// <summary>The power of ten of the first digit: the value is d.ddddddddddd * 10^Exponent.</summary>
    public int Exponent { get; }

    public bool IsNegative { get; }

    public bool IsZero => _mantissa is null || _mantissa.All(b => b == 0);

    /// <summary>The 12 mantissa digits, the first one before the decimal point.</summary>
    public string MantissaDigits
    {
        get
        {
            var text = new StringBuilder(Digits);
            for (int i = 5; i >= 0; i--)
            {
                byte pair = _mantissa?[i] ?? 0;
                text.Append((char)('0' + (pair >> 4))).Append((char)('0' + (pair & 0x0f)));
            }

            return text.ToString();
        }
    }

    public byte ExponentByte => IsZero ? (byte)0 : (byte)((Exponent + 0x40) | (IsNegative ? 0x80 : 0));

    // ----------------------------------------------------------------------------------------------------------------
    // Layouts
    // ----------------------------------------------------------------------------------------------------------------

    public static TvcBasicNumber FromStack(ReadOnlySpan<byte> entry)
    {
        if (entry.Length < StackSize || entry[0] != StackNumberId)
        {
            throw new ArgumentException("Not a number on the BASIC stack (09h and 8 bytes).", nameof(entry));
        }

        return FromMantissaAndExponent(entry.Slice(1, 6), entry[8]);
    }

    public static TvcBasicNumber FromConstant(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < ConstantSize)
        {
            throw new ArgumentException("A constant has 7 bytes.", nameof(bytes));
        }

        return FromMantissaAndExponent(bytes[..6], bytes[6]);
    }

    public static TvcBasicNumber FromVariable(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < VariableSize)
        {
            throw new ArgumentException("A numeric variable has 6 bytes.", nameof(bytes));
        }

        Span<byte> mantissa = stackalloc byte[6];
        bytes[..5].CopyTo(mantissa[1..]);
        return FromMantissaAndExponent(mantissa, bytes[5]);
    }

    public byte[] ToStack()
    {
        var bytes = new byte[StackSize];
        bytes[0] = StackNumberId;
        MantissaBytes().CopyTo(bytes, 1);
        bytes[8] = ExponentByte;
        return bytes;
    }

    public byte[] ToConstant()
    {
        var bytes = new byte[ConstantSize];
        MantissaBytes().CopyTo(bytes, 0);
        bytes[6] = ExponentByte;
        return bytes;
    }

    /// <summary>The 6 bytes of a variable, rounded to 10 digits as the ROM rounds when it stores one.</summary>
    public byte[] ToVariable()
    {
        TvcBasicNumber rounded = RoundToVariable();
        var bytes = new byte[VariableSize];
        Array.Copy(rounded.MantissaBytes(), 1, bytes, 0, 5);
        bytes[5] = rounded.ExponentByte;
        return bytes;
    }

    /// <summary>Rounds to 10 digits as F767h does: up when the lowest digit pair is 50 or more.</summary>
    public TvcBasicNumber RoundToVariable()
    {
        if (IsZero)
        {
            return Zero;
        }

        string digits = MantissaDigits;
        var value = System.Numerics.BigInteger.Parse(digits[..VariableDigits], CultureInfo.InvariantCulture);
        if (int.Parse(digits[VariableDigits..], CultureInfo.InvariantCulture) >= 50)
        {
            value += 1;
        }

        int exponent = Exponent;
        string rounded = value.ToString(CultureInfo.InvariantCulture);
        if (rounded.Length > VariableDigits)
        {
            exponent++;
            rounded = rounded[..VariableDigits];
        }

        return Create(rounded.PadRight(Digits, '0'), exponent, IsNegative);
    }

    private byte[] MantissaBytes() => _mantissa is null ? new byte[6] : (byte[])_mantissa.Clone();

    private static TvcBasicNumber FromMantissaAndExponent(ReadOnlySpan<byte> mantissa, byte exponent)
    {
        byte[] copy = mantissa.ToArray();
        if (copy.All(b => b == 0))
        {
            return Zero;
        }

        return new TvcBasicNumber(copy, (exponent & 0x7f) - 0x40, (exponent & 0x80) != 0);
    }

    /// <summary>A number from 12 digits (the first before the decimal point), a power of ten and a sign.</summary>
    public static TvcBasicNumber Create(string digits, int exponent, bool negative)
    {
        if (digits.Length != Digits || digits.Any(c => c is < '0' or > '9'))
        {
            throw new ArgumentException("12 decimal digits are needed.", nameof(digits));
        }

        if (digits.All(c => c == '0'))
        {
            return Zero;
        }

        if (digits[0] == '0')
        {
            throw new ArgumentException("The first digit of a number other than 0 is not 0.", nameof(digits));
        }

        if (exponent is < MinExponent or > MaxExponent)
        {
            throw new OverflowException($"10^{exponent} is outside the range of TVC BASIC.");
        }

        var mantissa = new byte[6];
        for (int i = 0; i < 6; i++)
        {
            int high = digits[2 * i] - '0';
            int low = digits[2 * i + 1] - '0';
            mantissa[5 - i] = (byte)(high << 4 | low);
        }

        return new TvcBasicNumber(mantissa, exponent, negative);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Text
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Reads a number literal as the ROM's F914h does: optional sign, digits with one decimal point, an optional exponent
    /// (E, then a sign, then digits). Only the first 10 significant digits count; the rest are cut off, not rounded.
    /// </summary>
    /// <exception cref="FormatException">There is no number.</exception>
    /// <exception cref="OverflowException">The number is too large for TVC BASIC (the ROM reports Overflow).</exception>
    public static TvcBasicNumber Parse(string text)
    {
        if (!TryParse(text, out TvcBasicNumber number, out bool overflow))
        {
            throw overflow ? new OverflowException($"{text} is too large for TVC BASIC.") : new FormatException($"{text} is not a number.");
        }

        return number;
    }

    public static bool TryParse(string text, out TvcBasicNumber number, out bool overflow)
    {
        number = Zero;
        overflow = false;
        int pos = 0;
        while (pos < text.Length && text[pos] == ' ')
        {
            pos++;
        }

        bool negative = false;
        if (pos < text.Length && text[pos] is '+' or '-')
        {
            negative = text[pos] == '-';
            pos++;
        }

        var significant = new StringBuilder();
        int pointShift = 0; // power of ten of the first significant digit relative to the digits read
        bool seenPoint = false;
        bool anyDigit = false;
        int integerDigits = 0;
        int leadingFractionZeros = 0;
        for (; pos < text.Length; pos++)
        {
            char c = text[pos];
            if (c == '.' && !seenPoint)
            {
                seenPoint = true;
                continue;
            }

            if (c is < '0' or > '9')
            {
                break;
            }

            anyDigit = true;
            if (significant.Length == 0 && c == '0')
            {
                if (seenPoint)
                {
                    leadingFractionZeros++;
                }

                continue;
            }

            if (!seenPoint)
            {
                integerDigits++;
            }

            if (significant.Length < SignificantLiteralDigits)
            {
                significant.Append(c);
            }
        }

        if (!anyDigit)
        {
            return false;
        }

        int exponent = 0;
        if (pos < text.Length && text[pos] is 'E' or 'e')
        {
            int save = pos;
            pos++;
            bool negativeExponent = false;
            if (pos < text.Length && text[pos] is '+' or '-')
            {
                negativeExponent = text[pos] == '-';
                pos++;
            }

            int start = pos;
            while (pos < text.Length && text[pos] is >= '0' and <= '9')
            {
                exponent = Math.Min(exponent * 10 + (text[pos] - '0'), 1000);
                pos++;
            }

            if (pos == start)
            {
                pos = save;
                exponent = 0;
            }
            else if (negativeExponent)
            {
                exponent = -exponent;
            }
        }

        // The ROM checks the power before it looks at the digits, so 0E64 is an overflow too.
        pointShift = integerDigits > 0 ? integerDigits - 1 : -(leadingFractionZeros + 1);
        int power = pointShift + exponent;
        if (power > MaxExponent)
        {
            overflow = true;
            return false;
        }

        if (significant.Length == 0)
        {
            return true; // zero
        }

        if (power < MinExponent)
        {
            return true; // too small: zero
        }

        number = Create(significant.ToString().PadRight(Digits, '0'), power, negative);
        return true;
    }

    /// <summary>How many significant digits of a literal F914h keeps.</summary>
    public const int SignificantLiteralDigits = 10;

    public decimal ToDecimal() => decimal.Parse(ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    public double ToDouble() => double.Parse(ToString(), NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>The exact value, such as <c>-3.25761789001E4</c> or <c>0</c>. Not the way BASIC prints it.</summary>
    public override string ToString()
    {
        if (IsZero)
        {
            return "0";
        }

        string digits = MantissaDigits.TrimEnd('0');
        string mantissa = digits.Length > 1 ? $"{digits[0]}.{digits[1..]}" : digits;
        return (IsNegative ? "-" : string.Empty) + mantissa + (Exponent != 0 ? $"E{Exponent}" : string.Empty);
    }

    public bool Equals(TvcBasicNumber other) =>
        IsZero ? other.IsZero : !other.IsZero && Exponent == other.Exponent && IsNegative == other.IsNegative &&
                                MantissaDigits == other.MantissaDigits;

    public override bool Equals(object obj) => obj is TvcBasicNumber other && Equals(other);

    public override int GetHashCode() => IsZero ? 0 : HashCode.Combine(Exponent, IsNegative, MantissaDigits);

    public static bool operator ==(TvcBasicNumber left, TvcBasicNumber right) => left.Equals(right);

    public static bool operator !=(TvcBasicNumber left, TvcBasicNumber right) => !left.Equals(right);
}
