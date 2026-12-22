using System.Text;
using YATE.Core.Emulation.Basic;

namespace YATE.Basic;

/// <summary>The token bytes of TVC BASIC that the compiler needs, as YATE's tokeniser and ROM 1.2 store them.</summary>
internal static class Tok
{
    public const byte CloseParen = 0x95;
    public const byte OpenParen = 0x96;
    public const byte Ampersand = 0x97;
    public const byte Plus = 0x98;
    public const byte Less = 0x99;
    public const byte Equal = 0x9a;
    public const byte LessEqual = 0x9b;
    public const byte Greater = 0x9c;
    public const byte NotEqual = 0x9d;
    public const byte GreaterEqual = 0x9e;
    public const byte Power = 0x9f;
    public const byte Semicolon = 0xa0;
    public const byte Divide = 0xa1;
    public const byte Minus = 0xa2;
    public const byte EqualLess = 0xa3;
    public const byte Comma = 0xa4;
    public const byte GreaterLess = 0xa5;
    public const byte EqualGreater = 0xa6;
    public const byte Hash = 0xa7;
    public const byte Multiply = 0xa8;

    public const byte Border = 0xae;
    public const byte Using = 0xaf;
    public const byte At = 0xb0;
    public const byte Atn = 0xb1;
    public const byte Xor = 0xb2;
    public const byte Volume = 0xb3;
    public const byte To = 0xb4;
    public const byte Then = 0xb5;
    public const byte Tab = 0xb6;
    public const byte Style = 0xb7;
    public const byte Step = 0xb8;
    public const byte Rate = 0xb9;
    public const byte Prompt = 0xba;
    public const byte Pitch = 0xbb;
    public const byte Paper = 0xbc;
    public const byte Palette = 0xbd;
    public const byte Paint = 0xbe;
    public const byte Or = 0xbf;
    public const byte Ord = 0xc0;
    public const byte Not = 0xc2;
    public const byte Mode = 0xc3;
    public const byte Ink = 0xc4;
    public const byte Inkey = 0xc5;
    public const byte Duration = 0xc6;
    public const byte Delay = 0xc7;
    public const byte Character = 0xc8;
    public const byte And = 0xc9;

    public const byte Lprint = 0xd0;

    public const byte Ext = 0xd1;
    public const byte Stop = 0xd4;
    public const byte Sound = 0xd5;
    public const byte Set = 0xd6;
    public const byte Run = 0xd8;
    public const byte Return = 0xd9;
    public const byte Restore = 0xda;
    public const byte Read = 0xdb;
    public const byte Randomize = 0xdc;
    public const byte Print = 0xdd;
    public const byte Poke = 0xde;
    public const byte Plot = 0xdf;
    public const byte Out = 0xe0;
    public const byte Output = 0xe1;
    public const byte Open = 0xe2;
    public const byte On = 0xe3;
    public const byte Next = 0xe5;
    public const byte Let = 0xeb;
    public const byte Input = 0xec;
    public const byte If = 0xed;
    public const byte Graphics = 0xee;
    public const byte Goto = 0xef;
    public const byte Gosub = 0xf0;
    public const byte Get = 0xf1;
    public const byte For = 0xf2;
    public const byte End = 0xf3;
    public const byte Else = 0xf4;
    public const byte Dim = 0xf5;
    public const byte Def = 0xf7;
    public const byte Cls = 0xf9;
    public const byte Close = 0xfa;
    public const byte Data = 0xfb;
    public const byte Rem = 0xfc;
    public const byte Colon = 0xfd;
    public const byte Comment = 0xfe;
    public const byte LineEnd = 0xff;

    /// <summary>The text of the token bytes A9h–FFh, as LIST shows them in BASIC 1.2 (2.x-only tokens are marked).</summary>
    private static readonly string[] Names =
    [
        "?A9", "?AA", "POLIGON", "RECTANGLE", "ELLIPSE", "BORDER", "USING", "AT", "ATN", "XOR", "VOLUME", "TO", "THEN",
        "TAB", "STYLE", "STEP", "RATE", "PROMPT", "PITCH", "PAPER", "PALETTE", "PAINT", "OR", "ORD", "OFF", "NOT", "MODE",
        "INK", "INKEY$", "DURATION", "DELAY", "CHARACTER", "AND", "?CA", "?CB", "EXCEPTION", "RENUMBER", "FKEY", "AUTO",
        "LPRINT", "EXT", "VERIFY", "TRACE", "STOP", "SOUND", "SET", "SAVE", "RUN", "RETURN", "RESTORE", "READ",
        "RANDOMIZE", "PRINT", "POKE", "PLOT", "OUT", "OUTPUT", "OPEN", "ON", "OK", "NEXT", "NEW", "LOMEM", "LOAD", "LLIST",
        "LIST", "LET", "INPUT", "IF", "GRAPHICS", "GOTO", "GOSUB", "GET", "FOR", "END", "ELSE", "DIM", "DELETE", "DEF",
        "CONTINUE", "CLS", "CLOSE", "DATA", "REM", ":", "!", "",
    ];

    private static readonly string[] Operators =
        [")", "(", "&", "+", "<", "=", "<=", ">", "<>", ">=", "^", ";", "/", "-", "=<", ",", "><", "=>", "#", "*"];

    public static bool IsOperator(byte code) => code is >= CloseParen and <= Multiply;

    /// <summary>Tokens of BASIC 2.x only, which ROM 1.2 does not know.</summary>
    public static bool IsNotIn12(byte code) => code is >= 0xa9 and <= 0xad or >= 0xca and <= 0xcf;

    public static string Name(byte code) => code switch
    {
        >= 0xa9 => Names[code - 0xa9],
        >= CloseParen => Operators[code - CloseParen],
        _ => ((char)code).ToString(),
    };

    /// <summary>A keyword written only with letters, which the ROM keeps inside a name such as <c>LONGNAME</c> (L, ON, GNAME).</summary>
    public static bool CanBePartOfName(byte code) => code >= 0xa9 && code < Colon && Name(code).All(char.IsAsciiLetterUpper);
}

internal enum TokenKind
{
    End,
    Keyword,
    Operator,
    Number,
    Name,
    String,
}

/// <param name="Offset">Where the token starts in the line's text, from the first byte after the line number.</param>
internal readonly record struct BasicToken(TokenKind Kind, byte Code, string Text, TvcBasicNumber Number, byte[] Bytes, int Offset)
{
    public bool Is(byte code) => (Kind is TokenKind.Keyword or TokenKind.Operator) && Code == code;

    public override string ToString() => Kind switch
    {
        TokenKind.End => "the end of the statement",
        TokenKind.String => $"\"{Text}\"",
        _ => Text,
    };
}

/// <summary>
/// Reads the tokens of one tokenised BASIC line, as the ROM's fetch routine does: keyword and operator bytes, numbers,
/// names, quoted strings. Spaces separate tokens.
/// </summary>
internal sealed class BasicLexer
{
    private readonly byte[] _text;
    private int _position;

    public BasicLexer(byte[] text) => _text = text;

    public int Position => _position;

    /// <summary>The bytes from the current position to the end of the line, for REM and comments.</summary>
    public byte[] Rest() => _text[_position..];

    public void SkipToEnd() => _position = _text.Length;

    /// <summary>
    /// The bytes of the rest of the statement as written, for DATA: up to <c>:</c>, <c>!</c> or the end of the line
    /// outside quotes. The position moves to that end.
    /// </summary>
    public byte[] RawStatement()
    {
        int start = _position;
        bool quoted = false;
        while (_position < _text.Length)
        {
            byte b = _text[_position];
            if (b == '"')
            {
                quoted = !quoted;
            }
            else if (!quoted && b is Tok.Colon or Tok.Comment or Tok.LineEnd)
            {
                break;
            }
            else if (b == Tok.LineEnd)
            {
                break;
            }

            _position++;
        }

        return _text[start.._position];
    }

    public BasicToken Next()
    {
        while (_position < _text.Length && _text[_position] == ' ')
        {
            _position++;
        }

        int start = _position;
        if (_position >= _text.Length || _text[_position] == Tok.LineEnd)
        {
            return new BasicToken(TokenKind.End, 0, string.Empty, default, [], start);
        }

        byte b = _text[_position];
        if (b == '"')
        {
            // "" inside the quotes stands for one quotation mark
            _position++;
            var characters = new List<byte>();
            while (_position < _text.Length && _text[_position] != Tok.LineEnd)
            {
                if (_text[_position] == '"')
                {
                    if (_position + 1 < _text.Length && _text[_position + 1] == '"')
                    {
                        characters.Add((byte)'"');
                        _position += 2;
                        continue;
                    }

                    _position++;
                    break;
                }

                characters.Add(_text[_position++]);
            }

            byte[] bytes = characters.ToArray();

            return new BasicToken(TokenKind.String, 0, Encoding.Latin1.GetString(bytes), default, bytes, start);
        }

        if (IsDigit(b) || (b == '.' && _position + 1 < _text.Length && IsDigit(_text[_position + 1])))
        {
            return ReadNumber(start);
        }

        if (IsLetter(b))
        {
            return ReadName(start);
        }

        _position++;
        if (b >= 0x80)
        {
            return new BasicToken(Tok.IsOperator(b) ? TokenKind.Operator : TokenKind.Keyword, b, Tok.Name(b), default, [b], start);
        }

        return new BasicToken(TokenKind.Operator, b, ((char)b).ToString(), default, [b], start);
    }

    public BasicToken Peek()
    {
        int position = _position;
        BasicToken token = Next();
        _position = position;
        return token;
    }

    private BasicToken ReadNumber(int start)
    {
        var text = new StringBuilder();
        while (_position < _text.Length && (IsDigit(_text[_position]) || _text[_position] == '.'))
        {
            text.Append((char)_text[_position++]);
        }

        // an exponent: E, an optional sign (the + and - tokens), digits
        if (_position < _text.Length && _text[_position] == 'E')
        {
            int signAt = _position + 1;
            int digitAt = signAt < _text.Length && _text[signAt] is Tok.Plus or Tok.Minus ? signAt + 1 : signAt;
            if (digitAt < _text.Length && IsDigit(_text[digitAt]))
            {
                text.Append('E');
                if (digitAt > signAt)
                {
                    text.Append(_text[signAt] == Tok.Plus ? '+' : '-');
                }

                _position = digitAt;
                while (_position < _text.Length && IsDigit(_text[_position]))
                {
                    text.Append((char)_text[_position++]);
                }
            }
        }

        string literal = text.ToString();
        if (!TvcBasicNumber.TryParse(literal, out TvcBasicNumber number, out bool overflow) && !overflow)
        {
            throw new BasicCompileException($"{literal} is not a number.", start);
        }

        if (overflow)
        {
            throw new BasicCompileException($"{literal} is too large: Overflow.", start);
        }

        return new BasicToken(TokenKind.Number, 0, literal, number, _text[start.._position], start);
    }

    private BasicToken ReadName(int start)
    {
        var text = new StringBuilder();
        while (_position < _text.Length)
        {
            byte b = _text[_position];
            if (IsLetter(b) || IsDigit(b))
            {
                text.Append((char)b);
            }
            else if (Tok.CanBePartOfName(b))
            {
                text.Append(Tok.Name(b));
            }
            else
            {
                break;
            }

            _position++;
        }

        if (_position < _text.Length && _text[_position] == '$')
        {
            text.Append('$');
            _position++;
        }

        return new BasicToken(TokenKind.Name, 0, text.ToString(), default, _text[start.._position], start);
    }

    private static bool IsDigit(byte b) => b is >= (byte)'0' and <= (byte)'9';

    private static bool IsLetter(byte b) => b is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z';
}

/// <summary>An error in the BASIC program, at a place in the line's tokenised text.</summary>
internal sealed class BasicCompileException(string message, int offset) : Exception(message)
{
    public int Offset { get; } = offset;
}
