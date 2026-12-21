#nullable enable

using System.Globalization;

namespace YATE.Core.Emulation.Debugging;

/// <summary>The memories the TVC can page into the CPU's address space.</summary>
public enum TvcBank
{
    Sys,
    Ext,
    Cart,
    U0,
    U1,
    U2,
    U3,
    Vid0,
    Vid1,
    Vid2,
    Vid3,
    Card0,
    Card1,
    Card2,
    Card3
}

/// <summary>
/// An address for the debugger. Without a bank it is a CPU address, 0 to FFFFh, whatever is paged in there. With a
/// bank it is an offset in that bank, 0 to 3FFFh, wherever the bank is paged in. Written <c>1720</c>, <c>U2:1000</c>.
/// </summary>
public readonly record struct TvcAddress(ushort Address, TvcBank? Bank = null)
{
    public override string ToString() => Bank is { } bank
        ? $"{bank.ToString().ToUpperInvariant()}:{Address:X4}"
        : $"{Address:X4}";

    /// <summary>Numbers are hexadecimal: <c>1F00</c>, <c>0x1F00</c>, <c>$1F00</c> or <c>1F00h</c>.</summary>
    public static bool TryParse(string? text, out TvcAddress address)
    {
        address = default;
        string[] parts = (text ?? string.Empty).Trim().Split(':');
        if (parts.Length > 2 || !TryParseHex(parts[^1], out int value))
        {
            return false;
        }

        if (parts.Length == 1)
        {
            address = new TvcAddress((ushort)value);
            return true;
        }

        if (value >= PortableTvcMemory.PageLength || !TryParseBank(parts[0], out TvcBank bank))
        {
            return false;
        }

        address = new TvcAddress((ushort)value, bank);
        return true;
    }

    public static bool TryParseBank(string text, out TvcBank bank)
    {
        text = text.Trim();
        if (text.Equals("VID", StringComparison.OrdinalIgnoreCase))
        {
            bank = TvcBank.Vid0;
            return true;
        }

        return Enum.TryParse(text, ignoreCase: true, out bank) && !char.IsDigit(text[0]) && Enum.IsDefined(bank);
    }

    private static bool TryParseHex(string text, out int value)
    {
        text = text.Trim();
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            text = text[2..];
        }
        else if (text.StartsWith('$'))
        {
            text = text[1..];
        }
        else if (text.EndsWith('h') || text.EndsWith('H'))
        {
            text = text[..^1];
        }

        return int.TryParse(text, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out value) && value is >= 0 and <= 0xffff;
    }
}
