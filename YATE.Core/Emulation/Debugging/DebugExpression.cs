#nullable enable

using System.Globalization;
using System.Text;

namespace YATE.Core.Emulation.Debugging;

/// <summary>What an expression can see: the machine, and the access or event being checked.</summary>
public sealed class DebugContext
{
    public DebugContext(PortableTvcCore core) => Core = core;

    public PortableTvcCore Core { get; }
    public ushort Address { get; internal set; }
    public byte Value { get; internal set; }
    public int Hits { get; internal set; }

    /// <summary>Where the instruction that made the access starts.</summary>
    internal ushort Instruction { get; set; }
}

/// <summary>
/// A condition such as <c>A == 0x20 &amp;&amp; [HL] != 0</c>. Numbers: 31, 0x1F, $1F, 1Fh. Registers with <c>'</c> for the
/// second set, flags SF ZF HF PF NF CF, <c>[address]</c> for a byte, <c>w[address]</c> for a word, <c>[U0:0x0B20]</c> for a
/// byte of a bank, symbols, and <c>address</c>, <c>value</c>, <c>hits</c>, <c>line</c>, <c>frame</c>. Operators as in C.
/// </summary>
public sealed class DebugExpression
{
    private delegate long Node(DebugContext context);

    private static readonly string[][] OperatorLevels =
    [
        ["||"], ["&&"], ["|"], ["^"], ["&"], ["==", "!="], ["<=", ">=", "<", ">"], ["<<", ">>"], ["+", "-"], ["*", "/", "%"],
    ];

    private readonly Node _root;

    private DebugExpression(string text, Node root)
    {
        Text = text;
        _root = root;
    }

    public string Text { get; }

    public long Evaluate(DebugContext context) => _root(context);

    /// <exception cref="FormatException">The text is not an expression; the message says where and why.</exception>
    public static DebugExpression Parse(string text, SymbolTable? symbols = null)
    {
        var parser = new Parser(text, symbols);

        return new DebugExpression(text, parser.ParseAll());
    }

    public static bool TryParseNumber(string text, out long value)
    {
        NumberStyles style = NumberStyles.AllowHexSpecifier;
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
        else
        {
            style = NumberStyles.None;
        }

        return long.TryParse(text, style, CultureInfo.InvariantCulture, out value) && text.Length <= 12;
    }

    private sealed class Parser(string text, SymbolTable? symbols)
    {
        private const int MaxDepth = 100;
        private int _position;
        private int _depth;

        public Node ParseAll()
        {
            Node node = ParseLevel(0);
            SkipSpace();
            if (_position < text.Length)
            {
                throw Error($"unexpected '{text[_position]}'");
            }

            return node;
        }

        private Node ParseLevel(int level)
        {
            if (level == OperatorLevels.Length)
            {
                return ParseUnary();
            }

            Node left = ParseLevel(level + 1);
            while (TakeOperator(level) is { } op)
            {
                Node a = left;
                Node b = ParseLevel(level + 1);
                left = op switch
                {
                    "||" => c => a(c) != 0 || b(c) != 0 ? 1 : 0,
                    "&&" => c => a(c) != 0 && b(c) != 0 ? 1 : 0,
                    "|" => c => a(c) | b(c),
                    "^" => c => a(c) ^ b(c),
                    "&" => c => a(c) & b(c),
                    "==" => c => a(c) == b(c) ? 1 : 0,
                    "!=" => c => a(c) != b(c) ? 1 : 0,
                    "<=" => c => a(c) <= b(c) ? 1 : 0,
                    ">=" => c => a(c) >= b(c) ? 1 : 0,
                    "<" => c => a(c) < b(c) ? 1 : 0,
                    ">" => c => a(c) > b(c) ? 1 : 0,
                    "<<" => c => a(c) << (int)(b(c) & 63),
                    ">>" => c => a(c) >> (int)(b(c) & 63),
                    "+" => c => a(c) + b(c),
                    "-" => c => a(c) - b(c),
                    "*" => c => a(c) * b(c),
                    // Dividing by zero gives 0, so that a condition can never stop the emulator.
                    "/" => c => b(c) is var d && d is 0 or -1 ? (d == 0 ? 0 : -a(c)) : a(c) / d,
                    _ => c => b(c) is var d && d is 0 or -1 ? 0 : a(c) % d,
                };
            }

            return left;
        }

        private string? TakeOperator(int level)
        {
            SkipSpace();
            foreach (string op in OperatorLevels[level])
            {
                if (string.CompareOrdinal(text, _position, op, 0, op.Length) != 0)
                {
                    continue;
                }

                char next = _position + op.Length < text.Length ? text[_position + op.Length] : ' ';
                if (op is "|" or "&" && next == op[0] || op is "<" or ">" && next == op[0])
                {
                    continue; // a longer operator of another level
                }

                _position += op.Length;
                return op;
            }

            return null;
        }

        private Node ParseUnary()
        {
            if (++_depth > MaxDepth)
            {
                throw Error("too deeply nested");
            }

            try
            {
                SkipSpace();
                char c = Take();
                switch (c)
                {
                    case '-':
                        Node negated = ParseUnary();
                        return x => -negated(x);
                    case '~':
                        Node inverted = ParseUnary();
                        return x => ~inverted(x);
                    case '!':
                        Node not = ParseUnary();
                        return x => not(x) == 0 ? 1 : 0;
                    case '(':
                        Node inner = ParseLevel(0);
                        Expect(')');
                        return inner;
                    case '[':
                        return ParseMemory(word: false);
                }

                if (char.IsAsciiDigit(c) || c == '$')
                {
                    return ParseNumber(c);
                }

                if (char.IsAsciiLetter(c) || "_.@?".Contains(c))
                {
                    return ParseName(c);
                }

                throw Error(c == '\0' ? "unexpected end" : $"unexpected '{c}'", 1);
            }
            finally
            {
                _depth--;
            }
        }

        private Node ParseNumber(char first)
        {
            string number = first + TakeWhile(char.IsAsciiLetterOrDigit);

            return TryParseNumber(number, out long value) ? _ => value : throw Error($"bad number '{number}'");
        }

        private Node ParseMemory(bool word)
        {
            SkipSpace();
            int start = _position;
            string name = TakeWhile(char.IsAsciiLetterOrDigit);
            TvcBank? bank = null;
            if (_position < text.Length && text[_position] == ':' && TvcAddress.TryParseBank(name + " ", out TvcBank parsed))
            {
                bank = parsed;
                _position++;
            }
            else
            {
                _position = start;
            }

            Node address = ParseLevel(0);
            Expect(']');

            return c =>
            {
                PortableTvcMemory memory = c.Core.Memory;
                ushort a = (ushort)address(c);
                byte low = memory.Peek(new TvcAddress(a, bank));

                return word ? low | memory.Peek(new TvcAddress((ushort)(a + 1), bank)) << 8 : low;
            };
        }

        private Node ParseName(char first)
        {
            string name = first + TakeWhile(c => char.IsAsciiLetterOrDigit(c) || "_.@?!'".Contains(c) && !IsNotEqual(c));
            if (name is "w" or "W" && _position < text.Length && text[_position] == '[')
            {
                _position++;
                return ParseMemory(word: true);
            }

            if (Variable(name) is { } variable)
            {
                return variable;
            }

            if (symbols?.Find(name) is { } symbol)
            {
                return _ => symbol.Address;
            }

            throw Error($"unknown name '{name}'");
        }

        private bool IsNotEqual(char c) => c == '!' && _position + 1 < text.Length && text[_position + 1] == '=';

        private static Node? Variable(string name) => name.ToUpperInvariant() switch
        {
            "A" => c => c.Core.Cpu.Registers.A,
            "F" => c => c.Core.Cpu.Registers.F,
            "B" => c => c.Core.Cpu.Registers.B,
            "C" => c => c.Core.Cpu.Registers.C,
            "D" => c => c.Core.Cpu.Registers.D,
            "E" => c => c.Core.Cpu.Registers.E,
            "H" => c => c.Core.Cpu.Registers.H,
            "L" => c => c.Core.Cpu.Registers.L,
            "I" => c => c.Core.Cpu.Registers.I,
            "R" => c => c.Core.Cpu.Registers.R,
            "AF" => c => c.Core.Cpu.Registers.AF,
            "BC" => c => c.Core.Cpu.Registers.BC,
            "DE" => c => c.Core.Cpu.Registers.DE,
            "HL" => c => c.Core.Cpu.Registers.HL,
            "AF'" => c => c.Core.Cpu.Registers._AF_,
            "BC'" => c => c.Core.Cpu.Registers._BC_,
            "DE'" => c => c.Core.Cpu.Registers._DE_,
            "HL'" => c => c.Core.Cpu.Registers._HL_,
            "IX" => c => c.Core.Cpu.Registers.IX,
            "IY" => c => c.Core.Cpu.Registers.IY,
            "SP" => c => c.Core.Cpu.Registers.SP,
            "PC" => c => c.Core.Cpu.Registers.PC,
            "SF" => c => c.Core.Cpu.Registers.SFlag ? 1 : 0,
            "ZF" => c => c.Core.Cpu.Registers.ZFlag ? 1 : 0,
            "HF" => c => c.Core.Cpu.Registers.HFlag ? 1 : 0,
            "PF" => c => c.Core.Cpu.Registers.PFlag ? 1 : 0,
            "NF" => c => c.Core.Cpu.Registers.NFlag ? 1 : 0,
            "CF" => c => c.Core.Cpu.Registers.CFlag ? 1 : 0,
            "ADDRESS" => c => c.Address,
            "VALUE" => c => c.Value,
            "HITS" => c => c.Hits,
            "LINE" => c => c.Core.Video.RasterLine,
            "FRAME" => c => (long)c.Core.Diagnostics.TotalFrames,
            _ => null
        };

        private string TakeWhile(Func<char, bool> accept)
        {
            var result = new StringBuilder();
            while (_position < text.Length && accept(text[_position]))
            {
                result.Append(text[_position++]);
            }

            return result.ToString();
        }

        private char Take() => _position < text.Length ? text[_position++] : '\0';

        private void Expect(char expected)
        {
            SkipSpace();
            if (Take() != expected)
            {
                throw Error($"expected '{expected}'", 1);
            }
        }

        private void SkipSpace()
        {
            while (_position < text.Length && char.IsWhiteSpace(text[_position]))
            {
                _position++;
            }
        }

        private FormatException Error(string message, int back = 0) =>
            new($"{message} at position {Math.Min(text.Length, Math.Max(0, _position - back)) + 1} of '{text}'");
    }
}
