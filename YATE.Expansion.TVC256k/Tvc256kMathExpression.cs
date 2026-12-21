using System.Buffers.Binary;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// Function 37 of the card: calculates an expression in reverse Polish notation, a list of values and operations that ends
/// with 0. The result replaces the start of the list: its type and then its value. As in firmware v0.25 by dikdom.
/// </summary>
internal static class Tvc256kMathExpression
{
    private const int StackSize = 32;
    private const int MinResultSize = 5;
    private const byte DivisionByZero = 10;
    private const byte OutOfStack = 0x80; // the card overwrites its own memory instead

    private const byte Finish = 0;
    private const byte Add = 1;
    private const byte Subtract = 2;
    private const byte Multiply = 3;
    private const byte Divide = 4;
    private const byte Max = 5;
    private const byte Min = 6;
    private const byte Abs = 7;
    private const byte Square = 8;
    private const byte SquareRoot = 9;
    private const byte Sin = 10;
    private const byte Cos = 11;
    private const byte Tan = 12;
    private const byte ToInt = 13;
    private const byte ToFloat = 14;
    private const byte Round = 15;
    private const byte UInt8 = 0x40;
    private const byte Int16 = 0x41;
    private const byte Int32 = 0x42;
    private const byte TvcFloat = 0x43;
    private const byte Float = 0x44;
    private const byte Variable = 0x45;
    private const byte FirstConstant = 0x80;

    private static readonly float[] Constants = [MathF.Tau, MathF.PI, MathF.PI / 2, 0.001f, 0.01f, 0.1f, 1, 10, 100, 1000];

    private struct Value
    {
        public byte Type;
        public int Integer;
        public float Real;

        public readonly bool IsReal => Type == Float;
        public readonly float AsReal => IsReal ? Real : Integer;
    }

    /// <returns>0, or a number for the cause of the failure.</returns>
    public static byte Evaluate(Tvc256kMemory memory, int address)
    {
        var stack = new Value[StackSize];
        int count = 0;
        int position = address;
        while (true)
        {
            if (!TryRead(memory, memory.Ram, ref position, out Value item))
            {
                return 1;
            }

            if (item.Type == Finish)
            {
                break;
            }

            byte error = 0;
            if (item.Type >= UInt8)
            {
                if (count == StackSize)
                {
                    return OutOfStack;
                }

                stack[count++] = item;
            }
            else if (item.Type >= Abs)
            {
                error = count < 1 ? (byte)2 : Calculate(item.Type, ref stack[count - 1]);
            }
            else if (count < 2)
            {
                error = 9;
            }
            else
            {
                count--;
                error = Calculate(item.Type, ref stack[count - 1], stack[count]);
            }

            if (error != 0)
            {
                return error;
            }
        }

        if (count > 0)
        {
            WriteResult(memory.Ram, address, stack[count - 1].Type, stack[0]); // like the card, even if more values are left
        }

        return 0;
    }

    /// <summary>The size of an expression in a chain of functions. The card gives up at "square", for which it has no size.</summary>
    public static int GetSize(byte[] ram, int address)
    {
        int size = 1;
        for (int position = address; position < ram.Length && GetItemSize(ram[position]) is > 0 and int itemSize; position += itemSize)
        {
            size += itemSize;
        }

        return Math.Max(size, MinResultSize);
    }

    private static int GetItemSize(byte type) => type switch
    {
        Finish or Square => 0,
        <= Round => 1,
        UInt8 => 2,
        Int16 => 3,
        Int32 or Float => 5,
        TvcFloat => 7,
        Variable => 4,
        >= FirstConstant when type - FirstConstant < Constants.Length => 1,
        _ => 0,
    };

    private static bool TryRead(Tvc256kMemory memory, byte[] source, ref int position, out Value item)
    {
        item = default;
        Span<byte> data = stackalloc byte[7]; // zeros after the end of the memory
        source.AsSpan(Math.Min(position, source.Length), Math.Clamp(source.Length - position, 0, data.Length)).CopyTo(data);
        byte type = data[0];
        Span<byte> value = data[1..];
        item.Type = type;
        switch (type)
        {
            case <= Round:
                position++;
                return true;

            case UInt8:
                item.Integer = value[0];
                break;

            case Int16:
                item.Integer = BinaryPrimitives.ReadInt16LittleEndian(value);
                break;

            case Int32:
                item.Integer = BinaryPrimitives.ReadInt32LittleEndian(value);
                break;

            case Float:
                item.Real = BinaryPrimitives.ReadSingleLittleEndian(value);
                break;

            case TvcFloat:
                item.Type = Float;
                item.Real = ReadTvcFloat(value);
                break;

            case Variable:
                int address = value[0] | (value[1] << 8) | (value[2] << 16);
                byte[] target = (address & 0x800000) != 0 ? memory.Psram : memory.Ram;
                address &= (address & 0x800000) != 0 ? 0x7fffff : 0x1fffff;
                if (address >= target.Length || target[address] is < UInt8 or > Float || !TryRead(memory, target, ref address, out item))
                {
                    return false;
                }

                break;

            default:
                if (type < FirstConstant || type - FirstConstant >= Constants.Length)
                {
                    return false;
                }

                item.Type = Float;
                item.Real = Constants[type - FirstConstant];
                break;
        }

        position += GetItemSize(type);

        return true;
    }

    /// <summary>A number of TVC BASIC: ten decimal digits, the last ones first, then the exponent and the sign.</summary>
    private static float ReadTvcFloat(ReadOnlySpan<byte> bytes)
    {
        double number = 0;
        for (int i = 0; i < 5; i++)
        {
            number = (number / 10) + (bytes[i] & 0x0f);
            number = (number / 10) + (bytes[i] >> 4);
        }

        int exponent = (bytes[5] & 0x7f) - 0x40;
        for (int i = 0; i < Math.Abs(exponent); i++)
        {
            number = exponent > 0 ? number * 10 : number / 10;
        }

        return (float)((bytes[5] & 0x80) != 0 ? -number : number);
    }

    private static byte Calculate(byte operation, ref Value value)
    {
        switch (operation)
        {
            case Abs:
                value.Real = MathF.Abs(value.Real);
                value.Integer = value.Integer < 0 ? unchecked(-value.Integer) : value.Integer;
                return 0;

            case Square:
                value.Real *= value.Real;
                value.Integer = unchecked(value.Integer * value.Integer);
                return 0;

            case SquareRoot:
                SetReal(ref value, MathF.Sqrt(value.AsReal));
                return 0;

            case ToFloat:
                if (value.IsReal)
                {
                    return 7;
                }

                SetReal(ref value, value.Integer);
                return 0;

            case Round:
                if (value.IsReal)
                {
                    SetInteger(ref value, MathF.Round(value.Real, MidpointRounding.AwayFromZero));
                }

                return 0;
        }

        if (!value.IsReal)
        {
            return (byte)(operation - Sin + 3); // 3 to 6
        }

        switch (operation)
        {
            case Sin:
                value.Real = MathF.Sin(value.Real);
                break;

            case Cos:
                value.Real = MathF.Cos(value.Real);
                break;

            case Tan:
                value.Real = MathF.Tan(value.Real);
                break;

            case ToInt:
                SetInteger(ref value, value.Real);
                break;
        }

        return 0;
    }

    /// <summary>With a real number the result is a real number, otherwise it has the longer type of the two.</summary>
    private static byte Calculate(byte operation, ref Value left, in Value right)
    {
        if (operation == Divide && right.AsReal == 0)
        {
            return DivisionByZero;
        }

        if (left.IsReal || right.IsReal)
        {
            float a = left.AsReal;
            float b = right.AsReal;
            SetReal(ref left, operation switch
            {
                Add => a + b,
                Subtract => a - b,
                Multiply => a * b,
                Divide => a / b,
                Max => float.MaxNumber(a, b),
                _ => float.MinNumber(a, b),
            });

            return 0;
        }

        long x = left.Integer;
        long y = right.Integer;
        left.Type = Math.Max(left.Type, right.Type);
        left.Integer = unchecked((int)(operation switch
        {
            Add => x + y,
            Subtract => x - y,
            Multiply => x * y,
            Divide => x / y,
            Max => Math.Max((uint)x, (uint)y), // the card compares without the sign
            _ => Math.Min((uint)x, (uint)y),
        }));

        return 0;
    }

    private static void SetReal(ref Value value, float number)
    {
        value.Type = Float;
        value.Real = number;
    }

    private static void SetInteger(ref Value value, float number)
    {
        value.Type = Int32;
        value.Integer = (int)number;
    }

    private static void WriteResult(byte[] ram, int address, byte type, in Value value)
    {
        Span<byte> data = stackalloc byte[MinResultSize];
        data[0] = type;
        if (type == Float)
        {
            BinaryPrimitives.WriteSingleLittleEndian(data[1..], value.Real);
        }
        else
        {
            BinaryPrimitives.WriteInt32LittleEndian(data[1..], value.Integer);
        }

        int size = Math.Min(GetItemSize(type), ram.Length - address);
        data[..size].CopyTo(ram.AsSpan(address));
    }
}
