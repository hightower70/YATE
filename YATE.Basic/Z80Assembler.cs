using System.Globalization;

namespace YATE.Basic;

/// <summary>
/// Turns one line of Z80 assembler text into bytes, for the runtime library: the instructions the compiler uses, with
/// labels (<c>name</c> or <c>name+3</c>) as 16-bit operands and as targets of JR and DJNZ.
/// </summary>
internal static class Z80Assembler
{
    /// <summary>An instruction: its bytes, and where a label goes in them.</summary>
    /// <param name="LabelAt">The byte offset of the label's value, or -1.</param>
    /// <param name="Relative">The label is the target of a relative jump (one byte).</param>
    public sealed record Instruction(byte[] Bytes, string? Label, int Addend, int LabelAt, bool Relative);

    private static readonly string[] Registers8 = ["B", "C", "D", "E", "H", "L", "(HL)", "A"];
    private static readonly string[] Pairs = ["BC", "DE", "HL", "SP"];
    private static readonly string[] PushPairs = ["BC", "DE", "HL", "AF"];
    private static readonly string[] Conditions = ["NZ", "Z", "NC", "C", "PO", "PE", "P", "M"];
    private static readonly string[] Alu = ["ADD", "ADC", "SUB", "SBC", "AND", "XOR", "OR", "CP"];
    private static readonly string[] Rotations = ["RLC", "RRC", "RL", "RR", "SLA", "SRA", "SLL", "SRL"];

    private static readonly Dictionary<string, byte[]> Simple = new(StringComparer.Ordinal)
    {
        ["NOP"] = [0x00], ["RLCA"] = [0x07], ["RRCA"] = [0x0f], ["RLA"] = [0x17], ["RRA"] = [0x1f], ["DAA"] = [0x27],
        ["CPL"] = [0x2f], ["SCF"] = [0x37], ["CCF"] = [0x3f], ["HALT"] = [0x76], ["RET"] = [0xc9], ["EXX"] = [0xd9],
        ["DI"] = [0xf3], ["EI"] = [0xfb], ["NEG"] = [0xed, 0x44], ["LDIR"] = [0xed, 0xb0], ["LDDR"] = [0xed, 0xb8],
        ["LDI"] = [0xed, 0xa0], ["LDD"] = [0xed, 0xa8], ["CPIR"] = [0xed, 0xb1], ["EX DE,HL"] = [0xeb],
        ["EX (SP),HL"] = [0xe3], ["EX AF,AF'"] = [0x08], ["JP (HL)"] = [0xe9], ["LD SP,HL"] = [0xf9],
        ["LD A,I"] = [0xed, 0x57], ["LD A,R"] = [0xed, 0x5f], ["LD A,(BC)"] = [0x0a], ["LD A,(DE)"] = [0x1a],
        ["LD (BC),A"] = [0x02], ["LD (DE),A"] = [0x12], ["PUSH IX"] = [0xdd, 0xe5], ["POP IX"] = [0xdd, 0xe1],
        ["PUSH IY"] = [0xfd, 0xe5], ["POP IY"] = [0xfd, 0xe1], ["INC IY"] = [0xfd, 0x23], ["DEC IY"] = [0xfd, 0x2b],
        ["INC IX"] = [0xdd, 0x23], ["DEC IX"] = [0xdd, 0x2b], ["JP (IY)"] = [0xfd, 0xe9], ["JP (IX)"] = [0xdd, 0xe9],
        ["LD SP,IY"] = [0xfd, 0xf9], ["EX (SP),IY"] = [0xfd, 0xe3],
    };

    /// <exception cref="FormatException">The text is not an instruction this assembler knows.</exception>
    public static Instruction Assemble(string text)
    {
        string line = Normalize(text);
        if (Simple.TryGetValue(line, out byte[]? simple))
        {
            return new Instruction(simple, null, 0, -1, false);
        }

        int space = line.IndexOf(' ', StringComparison.Ordinal);
        string mnemonic = space < 0 ? line : line[..space];
        string[] operands = space < 0 ? [] : SplitOperands(line[(space + 1)..]);
        return mnemonic switch
        {
            "LD" => Ld(operands, text),
            "PUSH" or "POP" => PushPop(mnemonic, operands, text),
            "INC" or "DEC" => IncDec(mnemonic, operands, text),
            "ADD" or "ADC" or "SBC" when operands.Length == 2 && IsPairLike(operands[0]) => Add16(mnemonic, operands, text),
            "ADD" or "ADC" or "SUB" or "SBC" or "AND" or "XOR" or "OR" or "CP" => Arithmetic(mnemonic, operands, text),
            "RLC" or "RRC" or "RL" or "RR" or "SLA" or "SRA" or "SLL" or "SRL" => Rotate(mnemonic, operands, text),
            "BIT" or "SET" or "RES" => Bit(mnemonic, operands, text),
            "JP" => Jump(0xc3, 0xc2, operands, text),
            "CALL" => Jump(0xcd, 0xc4, operands, text),
            "JR" => Relative(operands, text),
            "DJNZ" => new Instruction([0x10, 0], Label(operands[0]).Name, Label(operands[0]).Addend, 1, true),
            "RET" => new Instruction([(byte)(0xc0 | Condition(operands[0], text) << 3)], null, 0, -1, false),
            "RST" => new Instruction([(byte)(0xc7 | Number(operands[0], text))], null, 0, -1, false),
            "OUT" => Out(operands, text),
            "IN" => In(operands, text),
            "DB" => new Instruction(operands.Select(o => (byte)Number(o, text)).ToArray(), null, 0, -1, false),
            _ => throw Bad(text),
        };
    }

    private static string Normalize(string text)
    {
        string line = text.Trim();
        int comment = line.IndexOf(';', StringComparison.Ordinal);
        if (comment >= 0)
        {
            line = line[..comment].TrimEnd();
        }

        // one space after the mnemonic, none elsewhere
        int space = line.IndexOf(' ', StringComparison.Ordinal);
        if (space < 0)
        {
            return line.ToUpperInvariant();
        }

        string head = line[..space].ToUpperInvariant();
        string rest = string.Concat(line[(space + 1)..].Where(c => c != ' '));
        return head + " " + UpperOutsideLabels(rest);
    }

    /// <summary>Registers and conditions in capitals; labels keep their case.</summary>
    private static string UpperOutsideLabels(string operands) =>
        string.Join(",", SplitOperands(operands).Select(operand =>
        {
            string upper = operand.ToUpperInvariant();
            return IsKnownWord(upper) ? upper : operand;
        }));

    private static bool IsKnownWord(string upper)
    {
        string inner = upper.Trim('(', ')');
        if (inner.StartsWith("IX", StringComparison.Ordinal) || inner.StartsWith("IY", StringComparison.Ordinal))
        {
            return true;
        }

        return Registers8.Contains(upper) || Pairs.Contains(inner) || PushPairs.Contains(upper) || Conditions.Contains(upper)
            || upper is "AF'" or "I" or "R" or "(C)" or "IX" or "IY" || IsNumberText(inner);
    }

    private static string[] SplitOperands(string text)
    {
        var parts = new List<string>();
        int depth = 0;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] == '(')
            {
                depth++;
            }
            else if (text[i] == ')')
            {
                depth--;
            }
            else if (text[i] == ',' && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        return parts.ToArray();
    }

    // ----------------------------------------------------------------------------------------------------------------

    private static Instruction Ld(string[] o, string text)
    {
        if (o.Length != 2)
        {
            throw Bad(text);
        }

        string dst = o[0];
        string src = o[1];

        // 8-bit registers and (HL)
        int d = Array.IndexOf(Registers8, dst);
        int s = Array.IndexOf(Registers8, src);
        if (d >= 0 && s >= 0)
        {
            return Bytes(0x40 | d << 3 | s);
        }

        if (d >= 0 && TryIndex(src, out byte prefix, out sbyte offset))
        {
            return Bytes(prefix, 0x46 | d << 3, (byte)offset);
        }

        if (s >= 0 && TryIndex(dst, out prefix, out offset))
        {
            return Bytes(prefix, 0x70 | s, (byte)offset);
        }

        if (TryIndex(dst, out prefix, out offset))
        {
            return Bytes(prefix, 0x36, (byte)offset, (byte)Number(src, text));
        }

        if (dst == "A" && IsMemory(src))
        {
            return Word([0x3a], Inner(src), text);
        }

        if (src == "A" && IsMemory(dst))
        {
            return Word([0x32], Inner(dst), text);
        }

        if (d >= 0)
        {
            return Bytes(0x06 | d << 3, (byte)Number(src, text));
        }

        // 16-bit
        int dd = Array.IndexOf(Pairs, dst);
        if (dst is "IX" or "IY")
        {
            byte p = dst == "IX" ? (byte)0xdd : (byte)0xfd;
            return IsMemory(src) ? Word([p, 0x2a], Inner(src), text) : Word([p, 0x21], src, text);
        }

        if (src is "IX" or "IY" && IsMemory(dst))
        {
            return Word([src == "IX" ? (byte)0xdd : (byte)0xfd, 0x22], Inner(dst), text);
        }

        if (dd >= 0)
        {
            if (IsMemory(src))
            {
                return dd == 2 ? Word([0x2a], Inner(src), text) : Word([0xed, (byte)(0x4b | dd << 4)], Inner(src), text);
            }

            return Word([(byte)(0x01 | dd << 4)], src, text);
        }

        int ss = Array.IndexOf(Pairs, src);
        if (ss >= 0 && IsMemory(dst))
        {
            return ss == 2 ? Word([0x22], Inner(dst), text) : Word([0xed, (byte)(0x43 | ss << 4)], Inner(dst), text);
        }

        throw Bad(text);
    }

    private static Instruction PushPop(string mnemonic, string[] o, string text)
    {
        int q = Array.IndexOf(PushPairs, o[0]);
        if (q < 0)
        {
            throw Bad(text);
        }

        return Bytes((mnemonic == "PUSH" ? 0xc5 : 0xc1) | q << 4);
    }

    private static Instruction IncDec(string mnemonic, string[] o, string text)
    {
        bool inc = mnemonic == "INC";
        int r = Array.IndexOf(Registers8, o[0]);
        if (r >= 0)
        {
            return Bytes((inc ? 0x04 : 0x05) | r << 3);
        }

        if (TryIndex(o[0], out byte prefix, out sbyte offset))
        {
            return Bytes(prefix, inc ? 0x34 : 0x35, (byte)offset);
        }

        int dd = Array.IndexOf(Pairs, o[0]);
        if (dd >= 0)
        {
            return Bytes((inc ? 0x03 : 0x0b) | dd << 4);
        }

        throw Bad(text);
    }

    private static bool IsPairLike(string operand) => operand is "HL" or "IX" or "IY";

    private static Instruction Add16(string mnemonic, string[] o, string text)
    {
        string src = o[1] == o[0] ? "HL" : o[1];
        int ss = Array.IndexOf(Pairs, src);
        if (ss < 0)
        {
            throw Bad(text);
        }

        byte[] prefix = o[0] switch
        {
            "IX" => [0xdd],
            "IY" => [0xfd],
            _ => [],
        };

        return mnemonic switch
        {
            "ADD" => new Instruction([.. prefix, (byte)(0x09 | ss << 4)], null, 0, -1, false),
            "ADC" when prefix.Length == 0 => Bytes(0xed, 0x4a | ss << 4),
            "SBC" when prefix.Length == 0 => Bytes(0xed, 0x42 | ss << 4),
            _ => throw Bad(text),
        };
    }

    private static Instruction Arithmetic(string mnemonic, string[] o, string text)
    {
        int op = Array.IndexOf(Alu, mnemonic);
        string operand = o.Length == 2 && o[0] == "A" ? o[1] : o.Length == 1 ? o[0] : throw Bad(text);
        int r = Array.IndexOf(Registers8, operand);
        if (r >= 0)
        {
            return Bytes(0x80 | op << 3 | r);
        }

        if (TryIndex(operand, out byte prefix, out sbyte offset))
        {
            return Bytes(prefix, 0x86 | op << 3, (byte)offset);
        }

        return Bytes(0xc6 | op << 3, (byte)Number(operand, text));
    }

    private static Instruction Rotate(string mnemonic, string[] o, string text)
    {
        int op = Array.IndexOf(Rotations, mnemonic);
        int r = Array.IndexOf(Registers8, o[0]);
        if (r >= 0)
        {
            return Bytes(0xcb, op << 3 | r);
        }

        if (TryIndex(o[0], out byte prefix, out sbyte offset))
        {
            return Bytes(prefix, 0xcb, (byte)offset, op << 3 | 6);
        }

        throw Bad(text);
    }

    private static Instruction Bit(string mnemonic, string[] o, string text)
    {
        int b = Number(o[0], text);
        int code = mnemonic switch
        {
            "BIT" => 0x40,
            "RES" => 0x80,
            _ => 0xc0,
        };

        int r = Array.IndexOf(Registers8, o[1]);
        if (r >= 0)
        {
            return Bytes(0xcb, code | b << 3 | r);
        }

        if (TryIndex(o[1], out byte prefix, out sbyte offset))
        {
            return Bytes(prefix, 0xcb, (byte)offset, code | b << 3 | 6);
        }

        throw Bad(text);
    }

    private static Instruction Jump(byte plain, byte conditional, string[] o, string text) => o.Length switch
    {
        1 => Word([plain], o[0], text),
        2 => Word([(byte)(conditional | Condition(o[0], text) << 3)], o[1], text),
        _ => throw Bad(text),
    };

    private static Instruction Relative(string[] o, string text)
    {
        if (o.Length == 1)
        {
            (string name, int addend) = Label(o[0]);
            return new Instruction([0x18, 0], name, addend, 1, true);
        }

        int c = Condition(o[0], text);
        if (c > 3)
        {
            throw Bad(text);
        }

        (string target, int add) = Label(o[1]);
        return new Instruction([(byte)(0x20 | c << 3), 0], target, add, 1, true);
    }

    private static Instruction Out(string[] o, string text)
    {
        if (o[0] == "(C)")
        {
            return Bytes(0xed, 0x41 | Array.IndexOf(Registers8, o[1]) << 3);
        }

        return o[1] == "A" ? Bytes(0xd3, (byte)Number(Inner(o[0]), text)) : throw Bad(text);
    }

    private static Instruction In(string[] o, string text)
    {
        if (o[1] == "(C)")
        {
            return Bytes(0xed, 0x40 | Array.IndexOf(Registers8, o[0]) << 3);
        }

        return o[0] == "A" ? Bytes(0xdb, (byte)Number(Inner(o[1]), text)) : throw Bad(text);
    }

    // ----------------------------------------------------------------------------------------------------------------

    private static Instruction Bytes(params int[] bytes) => new(bytes.Select(b => (byte)b).ToArray(), null, 0, -1, false);

    /// <summary>The opcode bytes, then a 16-bit number or label.</summary>
    private static Instruction Word(byte[] opcode, string operand, string text)
    {
        if (IsNumberText(operand))
        {
            int value = Number(operand, text);
            return new Instruction([.. opcode, (byte)value, (byte)(value >> 8)], null, 0, -1, false);
        }

        (string name, int addend) = Label(operand);
        return new Instruction([.. opcode, 0, 0], name, addend, opcode.Length, false);
    }

    private static (string Name, int Addend) Label(string operand)
    {
        int sign = operand.IndexOfAny(['+', '-'], 1);
        if (sign < 0)
        {
            return (operand, 0);
        }

        int addend = int.Parse(operand[(sign + 1)..], CultureInfo.InvariantCulture);
        return (operand[..sign], operand[sign] == '-' ? -addend : addend);
    }

    private static bool IsMemory(string operand) => operand.StartsWith('(') && operand.EndsWith(')');

    private static string Inner(string operand) => operand[1..^1];

    private static bool TryIndex(string operand, out byte prefix, out sbyte offset)
    {
        prefix = 0;
        offset = 0;
        if (!IsMemory(operand))
        {
            return false;
        }

        string inner = Inner(operand);
        if (!inner.StartsWith("IX", StringComparison.Ordinal) && !inner.StartsWith("IY", StringComparison.Ordinal))
        {
            return false;
        }

        prefix = inner[1] == 'X' ? (byte)0xdd : (byte)0xfd;
        offset = inner.Length == 2 ? (sbyte)0 : (sbyte)int.Parse(inner[2..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        return true;
    }

    private static int Condition(string operand, string text)
    {
        int c = Array.IndexOf(Conditions, operand);
        return c >= 0 ? c : throw Bad(text);
    }

    private static bool IsNumberText(string operand) =>
        operand.Length > 0 && (char.IsAsciiDigit(operand[0]) || operand[0] == '-' && operand.Length > 1 && char.IsAsciiDigit(operand[1]));

    private static int Number(string operand, string text)
    {
        string s = operand.ToUpperInvariant();
        bool negative = s.StartsWith('-');
        if (negative)
        {
            s = s[1..];
        }

        int value;
        if (s.EndsWith('H') && int.TryParse(s[..^1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value))
        {
        }
        else if (!int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out value))
        {
            throw Bad(text);
        }

        return negative ? -value : value;
    }

    private static FormatException Bad(string text) => new($"The Z80 assembler does not know \"{text}\".");
}
