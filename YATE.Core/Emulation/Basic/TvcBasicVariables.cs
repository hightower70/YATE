#nullable enable

using System.Globalization;
using System.Text;
using YATE.Core.Emulation.Debugging;

namespace YATE.Core.Emulation.Basic;

public enum TvcBasicVariableKind
{
    Number,
    String,
    NumberArray,
    StringArray,

    /// <summary>A type byte this reader does not know, such as a function of DEF.</summary>
    Other
}

/// <summary>One entry of the interpreter's symbol table.</summary>
/// <param name="EntryAddress">Where the entry starts: the link to the entry before it.</param>
/// <param name="DataAddress">The byte after the type byte.</param>
/// <param name="Sizes">For an array, the number of elements of each dimension (the largest index + 1).</param>
/// <param name="ElementsAddress">For an array, where its first element starts.</param>
public sealed record TvcBasicVariable(
    string Name,
    TvcBasicVariableKind Kind,
    byte TypeByte,
    ushort EntryAddress,
    ushort DataAddress,
    IReadOnlyList<int> Sizes,
    ushort ElementsAddress)
{
    public bool IsArray => Kind is TvcBasicVariableKind.NumberArray or TvcBasicVariableKind.StringArray;
}

/// <summary>
/// Reads the variables of an interpreted BASIC 1.2 program from memory. Only reads.
/// <para>
/// The symbol table is a chain: <c>CHAIN</c> (1724h) points at the newest entry, each entry links to the one before it,
/// and the oldest links to F094h, where the ROM's own function names start. An entry is the link (16 bits), the length of
/// the name, the name (upper case, with the <c>$</c> of a string), a type byte, then the data:
/// </para>
/// <list type="bullet">
/// <item>82h, or 02h for the variable of a FOR once its NEXT has run, a number: 6 bytes, see <see cref="TvcBasicNumber.FromVariable"/>.</item>
/// <item>80h, a string, or 00h, a string with a length from <c>DIM A$*n</c>: maximum length, length, the characters
/// (maximum length bytes).</item>
/// <item>03h, a number array, or 01h, a string array: the number of dimensions, a 16-bit size for each, then the elements
/// with the last index fastest. A number element is 6 bytes; a string element is as a string variable, so it carries
/// its own maximum length.</item>
/// </list>
/// Checked against the ROM and a memory dump in YATE.Tests/BasicDebuggingTests.cs.
/// </summary>
public static class TvcBasicVariables
{
    public const ushort ChainAddress = 0x1724;
    public const ushort TopAddress = 0x1726;

    /// <summary>The first of the ROM's function names, where the chain of the program's variables ends.</summary>
    public const ushort ChainEnd = 0xf094;

    private const int MaxEntries = 4096;

    /// <summary>Reads the BASIC RAM, 0 to BFFFh, whatever is paged in now.</summary>
    public static Func<ushort, byte> RamReader(PortableTvcMemory memory) => address => address switch
    {
        < 0x4000 => memory.Peek(new TvcAddress(address, TvcBank.U0)),
        < 0x8000 => memory.Peek(new TvcAddress((ushort)(address - 0x4000), TvcBank.U1)),
        < 0xc000 => memory.Peek(new TvcAddress((ushort)(address - 0x8000), TvcBank.U2)),
        _ => memory.Peek(address)
    };

    /// <summary>The variables, oldest first. Stops at an entry that cannot be right, so a broken chain shows what it can.</summary>
    public static IReadOnlyList<TvcBasicVariable> Read(Func<ushort, byte> peek)
    {
        var entries = new List<TvcBasicVariable>();
        var seen = new HashSet<ushort>();
        ushort entry = Word(peek, ChainAddress);
        while (entry != ChainEnd && entries.Count < MaxEntries && entry >= 0x1700 && entry < 0xc000 && seen.Add(entry))
        {
            if (TryReadEntry(peek, entry, out TvcBasicVariable? variable))
            {
                entries.Add(variable);
            }
            else
            {
                break;
            }

            entry = Word(peek, entry);
        }

        entries.Reverse();
        return entries;
    }

    /// <summary>
    /// An array of a program made by the BASIC compiler, which keeps it outside the chain: a pointer at
    /// <paramref name="slot"/> (0 until <c>DIM</c>) to the number of dimensions, the size of an element (16 bits), a 16-bit
    /// size for each dimension, then the elements as in the interpreter's arrays.
    /// </summary>
    /// <param name="name">The name without parentheses; a <c>$</c> at the end makes it a string array.</param>
    /// <returns>The array, or null before its <c>DIM</c>.</returns>
    public static TvcBasicVariable? ReadCompiledArray(Func<ushort, byte> peek, string name, ushort slot)
    {
        ushort block = Word(peek, slot);
        int dimensions = block == 0 ? 0 : peek(block);
        if (dimensions is 0 or > 16)
        {
            return null;
        }

        var sizes = new int[dimensions];
        for (int i = 0; i < dimensions; i++)
        {
            sizes[i] = Word(peek, (ushort)(block + 3 + 2 * i));
        }

        bool isString = name.EndsWith('$');
        return new TvcBasicVariable(
            name,
            isString ? TvcBasicVariableKind.StringArray : TvcBasicVariableKind.NumberArray,
            isString ? (byte)0x01 : (byte)0x03,
            slot,
            block,
            sizes,
            (ushort)(block + 3 + 2 * dimensions));
    }

    public static TvcBasicVariable? Find(IReadOnlyList<TvcBasicVariable> variables, string name) =>
        variables.LastOrDefault(v => string.Equals(v.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The value as a person reads it: <c>1.5</c>, <c>"HI"</c>, or the sizes of an array, such as <c>(3,4) 12 numbers</c>.</summary>
    public static string Format(Func<ushort, byte> peek, TvcBasicVariable variable) => variable.Kind switch
    {
        TvcBasicVariableKind.Number => FormatNumber(peek, variable.DataAddress),
        TvcBasicVariableKind.String => FormatString(peek, variable.DataAddress),
        TvcBasicVariableKind.NumberArray => $"({string.Join(',', variable.Sizes.Select(s => s - 1))}) {CountElements(variable)} numbers",
        TvcBasicVariableKind.StringArray => $"({string.Join(',', variable.Sizes.Select(s => s - 1))}) {CountElements(variable)} strings of {peek(variable.ElementsAddress)}",
        _ => $"type {variable.TypeByte:X2}h"
    };

    /// <summary>
    /// The value of a watch: a variable such as <c>A</c> or <c>N$</c>, or an element such as <c>B(2,3)</c>, with
    /// whole-number indexes.
    /// </summary>
    /// <returns>The value, or a message that says why there is none.</returns>
    public static string Evaluate(Func<ushort, byte> peek, IReadOnlyList<TvcBasicVariable> variables, string watch)
    {
        string text = watch.Trim();
        int open = text.IndexOf('(');
        string name = (open < 0 ? text : text[..open]).Trim();
        if (Find(variables, name) is not { } variable)
        {
            return $"{name.ToUpperInvariant()} does not exist yet";
        }

        if (open < 0)
        {
            return Format(peek, variable);
        }

        if (!variable.IsArray)
        {
            return $"{variable.Name} is not an array";
        }

        if (!text.EndsWith(')'))
        {
            return "a ) is missing";
        }

        string[] parts = text[(open + 1)..^1].Split(',');
        if (parts.Length != variable.Sizes.Count)
        {
            return $"{variable.Name} has {variable.Sizes.Count} dimensions";
        }

        var indexes = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out indexes[i]))
            {
                return $"'{parts[i].Trim()}' is not an index";
            }

            if (indexes[i] >= variable.Sizes[i])
            {
                return $"index {indexes[i]} is more than {variable.Sizes[i] - 1}";
            }
        }

        return TryGetElement(peek, variable, indexes, out ushort address)
            ? variable.Kind == TvcBasicVariableKind.NumberArray ? FormatNumber(peek, address) : FormatString(peek, address)
            : "the index is outside the array";
    }

    /// <summary>Where an element starts; the indexes are as in BASIC, from 0.</summary>
    public static bool TryGetElement(Func<ushort, byte> peek, TvcBasicVariable variable, IReadOnlyList<int> indexes, out ushort address)
    {
        address = 0;
        if (!variable.IsArray || indexes.Count != variable.Sizes.Count)
        {
            return false;
        }

        long index = 0;
        for (int i = 0; i < indexes.Count; i++)
        {
            if (indexes[i] < 0 || indexes[i] >= variable.Sizes[i])
            {
                return false;
            }

            index = index * variable.Sizes[i] + indexes[i];
        }

        int elementSize = variable.Kind == TvcBasicVariableKind.NumberArray ? TvcBasicNumber.VariableSize : peek(variable.ElementsAddress) + 2;
        long at = variable.ElementsAddress + index * elementSize;
        if (at > 0xffff)
        {
            return false;
        }

        address = (ushort)at;
        return true;
    }

    public static TvcBasicNumber ReadNumber(Func<ushort, byte> peek, ushort address)
    {
        Span<byte> bytes = stackalloc byte[TvcBasicNumber.VariableSize];
        for (int i = 0; i < bytes.Length; i++)
        {
            bytes[i] = peek((ushort)(address + i));
        }

        return TvcBasicNumber.FromVariable(bytes);
    }

    /// <summary>The characters of a string variable or element, whose maximum length byte is at <paramref name="address"/>.</summary>
    public static string ReadString(Func<ushort, byte> peek, ushort address)
    {
        int max = peek(address);
        int length = Math.Min(peek((ushort)(address + 1)), max);
        var text = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            text.Append((char)peek((ushort)(address + 2 + i)));
        }

        return text.ToString();
    }

    /// <summary>A number much as BASIC prints it: <c>1.5</c>, <c>-2</c>, <c>1.23456789E+20</c>.</summary>
    public static string FormatNumber(TvcBasicNumber number)
    {
        if (number.IsZero)
        {
            return "0";
        }

        if (number.Exponent is >= -10 and < 10)
        {
            return number.ToDecimal().ToString(CultureInfo.InvariantCulture);
        }

        string digits = number.MantissaDigits.TrimEnd('0');
        string mantissa = digits.Length > 1 ? $"{digits[0]}.{digits[1..]}" : digits;
        return $"{(number.IsNegative ? "-" : string.Empty)}{mantissa}E{(number.Exponent < 0 ? '-' : '+')}{Math.Abs(number.Exponent)}";
    }

    private static string FormatNumber(Func<ushort, byte> peek, ushort address) => FormatNumber(ReadNumber(peek, address));

    private static string FormatString(Func<ushort, byte> peek, ushort address)
    {
        var text = new StringBuilder("\"");
        foreach (char c in ReadString(peek, address))
        {
            text.Append(c is >= ' ' and < (char)127 ? c : $"\\x{(int)c:X2}");
        }

        return text.Append('"').ToString();
    }

    private static long CountElements(TvcBasicVariable variable) => variable.Sizes.Aggregate(1L, (count, size) => count * size);

    private static bool TryReadEntry(Func<ushort, byte> peek, ushort entry, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TvcBasicVariable? variable)
    {
        variable = null;
        int length = peek((ushort)(entry + 2));
        if (length is 0 or > 64)
        {
            return false;
        }

        var name = new StringBuilder(length);
        for (int i = 0; i < length; i++)
        {
            char c = (char)peek((ushort)(entry + 3 + i));
            if (c is < ' ' or >= (char)127)
            {
                return false;
            }

            name.Append(c);
        }

        ushort typeAddress = (ushort)(entry + 3 + length);
        byte type = peek(typeAddress);
        ushort data = (ushort)(typeAddress + 1);
        TvcBasicVariableKind kind = type switch
        {
            0x82 or 0x02 => TvcBasicVariableKind.Number,
            0x80 or 0x00 => TvcBasicVariableKind.String,
            0x03 => TvcBasicVariableKind.NumberArray,
            0x01 => TvcBasicVariableKind.StringArray,
            _ => TvcBasicVariableKind.Other
        };

        int[] sizes = [];
        ushort elements = 0;
        if (kind is TvcBasicVariableKind.NumberArray or TvcBasicVariableKind.StringArray)
        {
            int dimensions = peek(data);
            if (dimensions is 0 or > 16)
            {
                kind = TvcBasicVariableKind.Other;
            }
            else
            {
                sizes = new int[dimensions];
                for (int i = 0; i < dimensions; i++)
                {
                    sizes[i] = Word(peek, (ushort)(data + 1 + 2 * i));
                }

                elements = (ushort)(data + 1 + 2 * dimensions);
            }
        }

        variable = new TvcBasicVariable(name.ToString(), kind, type, entry, data, sizes, elements);
        return true;
    }

    private static ushort Word(Func<ushort, byte> peek, ushort address) => (ushort)(peek(address) | peek((ushort)(address + 1)) << 8);
}
