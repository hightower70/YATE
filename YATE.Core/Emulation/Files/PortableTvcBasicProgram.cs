///////////////////////////////////////////////////////////////////////////////
// TV Computer BASIC program codec (portable).
//
// Converts between the tokenized in-memory BASIC representation used by the TVC
// ROM and human-readable Unicode text.
//
//   Detokenize : tokenized program bytes -> Unicode source text
//   Tokenize   : Unicode source text     -> tokenized program storage
//
// This is a faithful C# port of the reference C implementation (TVCTape,
// src/BASFile.c by Laszlo Arvai). In particular it reproduces:
//   * the tokenizing/quotation/data/remark/non-basic state machine,
//   * "\xNN" / "\\" escape handling (needed for binary bytes, e.g. inside REM),
//   * the Hungarian accented character mapping,
//   * the trailing binary section (BYTESOFFSET / BYTES / AUTOSTART).
///////////////////////////////////////////////////////////////////////////////

using System.Globalization;
using System.Text;

namespace YATE.Core.Emulation.Files;

public static class PortableTvcBasicProgram
{
    private const byte LineEnd = 0xff;      // line terminator
    private const byte ProgramEnd = 0x00;   // program terminator

    private const byte TokenData = 0xfb;    // DATA  - stop tokenizing until ':'
    private const byte TokenRem = 0xfc;     // REM   - stop tokenizing to end of line
    private const byte TokenColon = 0xfd;   // ':'   - resume tokenizing (unless in comment)
    private const byte TokenComment = 0xfe; // '!'   - stop tokenizing to end of line

    private const int LineHeaderSize = 3;   // length byte + 2 line-number bytes
    private const int MaxLineLength = 252;  // TVC maximum tokenized line length
    private const int MaxLineNumber = 65535;
    private const int MaxBytesPerLine = 16; // bytes per "BYTES" line when saving the binary tail

    [System.Flags]
    private enum ParserState
    {
        Tokenizing = 0,
        Quotation = 1, // within quotation marks
        Data = 2,      // inside DATA
        Remark = 4,    // inside REM / '!' comment
        NonBasic = 8   // non-basic (binary) tail of the program
    }

    // ----------------------------------------------------------------------------------------
    // Detokenize: tokenized bytes -> text
    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Converts a tokenized BASIC program (as stored in TVC memory / a CAS buffer) into Unicode
    /// source text. Any bytes after the program-end marker are emitted as a BYTES binary section.
    /// </summary>
    public static string Detokenize(ReadOnlySpan<byte> buffer, bool autoStart = false)
    {
        var sb = new StringBuilder();
        int pos = 0;

        // BASIC lines, until the program-end byte.
        while (pos < buffer.Length && buffer[pos] != ProgramEnd)
        {
            byte lineLength = buffer[pos];
            if (lineLength < LineHeaderSize || pos + lineLength > buffer.Length)
            {
                sb.Append("\n*** Broken BASIC program\n");
                return sb.ToString();
            }

            int nextLine = pos + lineLength;

            ushort lineNumber = (ushort)(buffer[pos + 1] | buffer[pos + 2] << 8);
            sb.Append(lineNumber.ToString(CultureInfo.InvariantCulture).PadLeft(4));
            sb.Append(' ');

            int dataPos = pos + LineHeaderSize;
            int dataEnd = nextLine;
            if (dataEnd - 1 >= dataPos && buffer[dataEnd - 1] == LineEnd)
            {
                dataEnd--;
            }

            ParserState state = ParserState.Tokenizing;
            while (dataPos < dataEnd)
            {
                int value = buffer[dataPos];

                if (state == ParserState.Tokenizing)
                {
                    sb.Append(TokenMap[value]);
                }
                else if (value < 0x80)
                {
                    sb.Append(TokenMap[value]);
                }
                else
                {
                    sb.Append("\\x").Append(value.ToString("x2", CultureInfo.InvariantCulture));
                }

                UpdateState(ref state, value);
                dataPos++;
            }

            sb.Append('\n');
            pos = nextLine;
        }

        // Binary tail (everything after the program-end byte).
        int remaining = pos + 1; // +1 for the program-end byte itself
        if (remaining < buffer.Length)
        {
            sb.Append("BYTESOFFSET ").Append(remaining.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        int bytesInLine = 0;
        while (remaining < buffer.Length)
        {
            if (bytesInLine == 0)
            {
                sb.Append("BYTES ");
            }

            sb.Append("\\x").Append(buffer[remaining].ToString("x2", CultureInfo.InvariantCulture));
            remaining++;
            bytesInLine++;

            if (bytesInLine > MaxBytesPerLine)
            {
                sb.Append('\n');
                bytesInLine = 0;
            }
        }

        if (bytesInLine > 0)
        {
            sb.Append('\n');
        }

        if (autoStart)
        {
            sb.Append("AUTOSTART");
        }

        return sb.ToString();
    }

    private static void UpdateState(ref ParserState state, int value)
    {
        if (value == '"')
        {
            state ^= ParserState.Quotation;
        }
        else if ((state & ParserState.Quotation) == 0)
        {
            switch (value)
            {
                case TokenData:
                    state |= ParserState.Data;
                    break;
                case TokenColon:
                    state &= ~ParserState.Data;
                    break;
                case TokenRem:
                case TokenComment:
                    state |= ParserState.Remark;
                    break;
            }
        }
    }

    // ----------------------------------------------------------------------------------------
    // Renumber
    // ----------------------------------------------------------------------------------------

    // Tokens after which a line-number reference may appear.
    private const byte TokenGoto = 0xef;
    private const byte TokenGosub = 0xf0;
    private const byte TokenThen = 0xb5;
    private const byte TokenElse = 0xf4;
    private const byte TokenRestore = 0xda;
    private const byte TokenRun = 0xd8;
    private const byte TokenComma = 0xa4;

    /// <summary>
    /// Renumbers a BASIC program: assigns new line numbers (<paramref name="start"/>, then increasing by
    /// <paramref name="step"/>) and updates line-number references in GOTO / GOSUB / THEN / ELSE / RESTORE /
    /// RUN statements (including comma-separated ON..GOTO/GOSUB lists). References to non-existent lines are
    /// left unchanged. The program is tokenized for correct handling of strings, DATA and REM, so the
    /// returned text is in canonical (LIST-style) form.
    /// </summary>
    public static string Renumber(string sourceText, int start = 10, int step = 10)
    {
        if (start < 0 || start > MaxLineNumber)
        {
            throw new TvcBasicException($"Start line number must be between 0 and {MaxLineNumber}.");
        }

        if (step < 1)
        {
            throw new TvcBasicException("Renumber step must be at least 1.");
        }

        PortableProgramStorage storage = Tokenize(sourceText);
        byte[] program = new byte[storage.Length];
        Array.Copy(storage.Data, program, storage.Length);

        // Pass 1: map old line numbers to new ones.
        var map = new Dictionary<int, int>();
        int pos = 0;
        long nextNumber = start;
        while (pos < program.Length && program[pos] != ProgramEnd)
        {
            byte lineLength = program[pos];
            if (lineLength < LineHeaderSize || pos + lineLength > program.Length)
            {
                break;
            }

            int oldNumber = program[pos + 1] | program[pos + 2] << 8;
            if (nextNumber > MaxLineNumber)
            {
                throw new TvcBasicException($"Renumbering would exceed the maximum line number ({MaxLineNumber}). Use a smaller start or step.");
            }

            map[oldNumber] = (int)nextNumber;
            nextNumber += step;
            pos += lineLength;
        }

        // Pass 2: rebuild the program with new headers and remapped references.
        var output = new List<byte>();
        pos = 0;
        while (pos < program.Length && program[pos] != ProgramEnd)
        {
            byte lineLength = program[pos];
            if (lineLength < LineHeaderSize || pos + lineLength > program.Length)
            {
                break;
            }

            int oldNumber = program[pos + 1] | program[pos + 2] << 8;
            int newNumber = map[oldNumber];

            int lineStart = output.Count;
            output.Add(0); // length placeholder
            output.Add((byte)(newNumber & 0xff));
            output.Add((byte)(newNumber >> 8));

            RenumberLineBody(program, pos + LineHeaderSize, pos + lineLength, output, map);

            int newLength = output.Count - lineStart;
            if (newLength > MaxLineLength)
            {
                throw new TvcBasicException($"Renumbered line {newNumber} became too long ({newLength} > {MaxLineLength} bytes).");
            }

            output[lineStart] = (byte)newLength;
            pos += lineLength;
        }

        output.Add(ProgramEnd);
        return Detokenize(output.ToArray());
    }

    private static void RenumberLineBody(byte[] program, int start, int end, List<byte> output, Dictionary<int, int> map)
    {
        var state = ParserState.Tokenizing;
        int i = start;
        while (i < end)
        {
            byte b = program[i];

            if (state == ParserState.Tokenizing && IsLineReferenceKeyword(b))
            {
                output.Add(b);
                i++;

                bool allowList = b == TokenGoto || b == TokenGosub;
                while (i < end)
                {
                    // Preserve spaces before the (possible) line number.
                    while (i < end && program[i] == (byte)' ')
                    {
                        output.Add(program[i]);
                        i++;
                    }

                    if (i >= end || program[i] < '0' || program[i] > '9')
                    {
                        break; // no line number here (e.g. THEN followed by a statement)
                    }

                    int value = 0;
                    while (i < end && program[i] >= '0' && program[i] <= '9')
                    {
                        value = value * 10 + (program[i] - '0');
                        i++;
                    }

                    int mapped = map.TryGetValue(value, out int nv) ? nv : value;
                    foreach (char c in mapped.ToString(CultureInfo.InvariantCulture))
                    {
                        output.Add((byte)c);
                    }

                    if (!allowList)
                    {
                        break;
                    }

                    // ON..GOTO/GOSUB: continue if a comma separates more line numbers.
                    int peek = i;
                    while (peek < end && program[peek] == (byte)' ')
                    {
                        peek++;
                    }

                    if (peek >= end || program[peek] != TokenComma)
                    {
                        break;
                    }

                    while (i <= peek)
                    {
                        output.Add(program[i]);
                        i++;
                    }
                }

                continue;
            }

            output.Add(b);
            UpdateState(ref state, b);
            i++;
        }
    }

    private static bool IsLineReferenceKeyword(byte token) =>
        token is TokenGoto or TokenGosub or TokenThen or TokenElse or TokenRestore or TokenRun;

    // ----------------------------------------------------------------------------------------
    // Tokenize: text -> tokenized storage
    // ----------------------------------------------------------------------------------------

    /// <summary>
    /// Converts Unicode BASIC source text into a tokenized program ready to be written into TVC
    /// memory. Handles the BYTES/BYTESOFFSET/AUTOSTART trailing binary section.
    /// </summary>
    public static PortableProgramStorage Tokenize(string sourceText) => Tokenize(sourceText, null);

    /// <summary>
    /// Like <see cref="Tokenize(string)"/>, and also lists, for each BASIC line of the result in order, the line of the
    /// text it came from (from 1), so a compiler can point diagnostics at text lines.
    /// </summary>
    public static PortableProgramStorage Tokenize(string sourceText, IList<int> sourceLines)
    {
        var buffer = new List<byte>();
        var state = ParserState.Tokenizing;
        bool autoStart = false;

        int textLine = 0;
        foreach (string line in SplitLines(sourceText ?? string.Empty))
        {
            textLine++;
            int before = buffer.Count;
            bool wasBasic = state == ParserState.Tokenizing;
            ParseLine(line, buffer, ref state, ref autoStart);
            if (sourceLines != null && wasBasic && state == ParserState.Tokenizing && buffer.Count > before)
            {
                sourceLines.Add(textLine);
            }
        }

        // Terminate the program if there was no explicit non-basic section.
        if (state == ParserState.Tokenizing)
        {
            buffer.Add(ProgramEnd);
        }

        int length = System.Math.Min(buffer.Count, PortableProgramStorage.StorageSize);
        var storage = new PortableProgramStorage
        {
            FileType = PortableProgramStorage.ProgramType.Program,
            Length = (ushort)length,
            AutoStart = autoStart
        };

        for (int i = 0; i < length; i++)
        {
            storage.Data[i] = buffer[i];
        }

        return storage;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        return text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    }

    private static void ParseLine(string line, List<byte> buffer, ref ParserState state, ref bool autoStart)
    {
        // Skip leading characters up to the first alphanumeric one (empty/whitespace lines are ignored).
        int index = 0;
        while (index < line.Length && !char.IsLetterOrDigit(line[index]))
        {
            index++;
        }

        if (index >= line.Length)
        {
            return;
        }

        if (state == ParserState.Tokenizing)
        {
            if (line[index] >= '0' && line[index] <= '9')
            {
                index = TokenizeBasicLine(line, index, buffer, ref state);
            }
            else
            {
                // A non-numeric line ends the BASIC program; the rest of the file is a binary tail.
                buffer.Add(ProgramEnd);
                state = ParserState.NonBasic;
            }
        }

        if (state == ParserState.NonBasic)
        {
            ParseNonBasicLine(line, index, buffer, ref autoStart);
        }
    }

    private static int TokenizeBasicLine(string line, int index, List<byte> buffer, ref ParserState state)
    {
        // Parse the line number.
        int lineNumber = 0;
        while (index < line.Length && line[index] >= '0' && line[index] <= '9')
        {
            lineNumber = lineNumber * 10 + (line[index] - '0');
            if (lineNumber > MaxLineNumber)
            {
                throw new TvcBasicException($"BASIC line number exceeds {MaxLineNumber}: \"{line}\"");
            }

            index++;
        }

        // Skip whitespace between the line number and the statement.
        while (index < line.Length && (line[index] == ' ' || line[index] == '\t'))
        {
            index++;
        }

        int lineStart = buffer.Count;
        buffer.Add(0); // line length placeholder
        buffer.Add((byte)(lineNumber & 0xff));
        buffer.Add((byte)(lineNumber >> 8));

        int currentToken = -1;

        while (index < line.Length)
        {
            char current = line[index];

            if (current == '\\')
            {
                // Escape sequence: consume the backslash and the following character.
                index++;
                char escape = index < line.Length ? line[index] : '\0';
                index++;

                if (escape == '\\')
                {
                    buffer.Add((byte)'\\');
                }
                else if (escape == 'x' || escape == 'X')
                {
                    buffer.Add(ReadHexByte(line, index));
                    index += 2;
                }
                // Any other escape (including a trailing backslash) is ignored, matching the reference.

                currentToken = -1;
                continue;
            }

            // A colon outside quotation ends a DATA statement.
            if ((state & ParserState.Quotation) == 0 && current == ':')
            {
                state &= ~ParserState.Data;
            }

            bool stored = false;
            if (state == ParserState.Tokenizing)
            {
                int tokenLength = MatchToken(line, index, out byte token);
                if (tokenLength > 0)
                {
                    buffer.Add(token);
                    index += tokenLength;
                    currentToken = token;
                    stored = true;
                }
            }

            if (!stored)
            {
                char ch = line[index];
                index++;

                if ((state & ParserState.Quotation) == 0)
                {
                    ch = char.ToUpperInvariant(ch);
                }

                if (ch > 0x7f)
                {
                    if (HungarianChars.TryGetValue(ch, out byte tvc))
                    {
                        buffer.Add(tvc);
                        currentToken = tvc;
                    }
                    else
                    {
                        // Character cannot be represented on the TVC; skip it (matches the reference).
                        currentToken = -1;
                    }
                }
                else if (ch >= ' ')
                {
                    buffer.Add((byte)ch);
                    currentToken = ch;
                }
                else
                {
                    // Control character; skip it.
                    currentToken = -1;
                }
            }

            if (currentToken >= 0)
            {
                UpdateState(ref state, currentToken);
            }
        }

        buffer.Add(LineEnd);

        int lineLength = buffer.Count - lineStart;
        if (lineLength > MaxLineLength)
        {
            throw new TvcBasicException($"BASIC line {lineNumber} is too long ({lineLength} > {MaxLineLength} bytes).");
        }

        buffer[lineStart] = (byte)lineLength;

        // Quotation marks must be balanced (unless the line is a comment).
        if ((state & ParserState.Quotation) != 0 && (state & ParserState.Remark) == 0)
        {
            throw new TvcBasicException($"Unterminated string on BASIC line {lineNumber}.");
        }

        state = ParserState.Tokenizing;
        return index;
    }

    private static void ParseNonBasicLine(string line, int index, List<byte> buffer, ref bool autoStart)
    {
        string rest = line.Substring(index);

        if (rest.StartsWith("BYTESOFFSET", StringComparison.OrdinalIgnoreCase))
        {
            // Informational only; the byte offset is implicit from the buffer contents.
            return;
        }

        if (rest.StartsWith("AUTOSTART", StringComparison.OrdinalIgnoreCase))
        {
            autoStart = true;
            return;
        }

        if (rest.StartsWith("BYTES", StringComparison.OrdinalIgnoreCase))
        {
            int pos = index + 5;
            while (pos < line.Length && (line[pos] == ' ' || line[pos] == '\t'))
            {
                pos++;
            }

            while (pos < line.Length)
            {
                if (line[pos] == '\\' && pos + 1 < line.Length && char.ToUpperInvariant(line[pos + 1]) == 'X')
                {
                    pos += 2;
                    buffer.Add(ReadHexByte(line, pos));
                    pos += 2;
                }
                else
                {
                    throw new TvcBasicException($"Invalid BYTES data: \"{line}\"");
                }
            }

            return;
        }

        throw new TvcBasicException($"Unexpected line after the BASIC program: \"{line}\"");
    }

    private static byte ReadHexByte(string line, int pos)
    {
        if (pos + 1 >= line.Length || !IsHexDigit(line[pos]) || !IsHexDigit(line[pos + 1]))
        {
            throw new TvcBasicException($"Invalid \\x escape in: \"{line}\"");
        }

        return (byte)((HexValue(line[pos]) << 4) | HexValue(line[pos + 1]));
    }

    private static bool IsHexDigit(char c) =>
        (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');

    private static int HexValue(char c)
    {
        if (c >= '0' && c <= '9') return c - '0';
        if (c >= 'a' && c <= 'f') return c - 'a' + 10;
        return c - 'A' + 10;
    }

    /// <summary>
    /// Attempts to match a BASIC token at the given position, preferring the longest match. Matching is
    /// case-insensitive against the (upper-case) keyword/operator strings, which naturally excludes the
    /// lower-case error-message fragment tokens (they are display-only, exactly as in the reference).
    /// </summary>
    private static int MatchToken(string text, int position, out byte token)
    {
        int maxLength = System.Math.Min(LongestToken, text.Length - position);
        for (int length = maxLength; length >= 1; length--)
        {
            string candidate = text.Substring(position, length).ToUpperInvariant();
            if (TokenLookup.TryGetValue(candidate, out token))
            {
                return length;
            }
        }

        token = 0;
        return 0;
    }

    // ----------------------------------------------------------------------------------------
    // Encoding tables
    // ----------------------------------------------------------------------------------------

    // Unicode accented character -> TVC BASIC storage code (0x00..0x08 upper, 0x10..0x18 lower).
    private static readonly Dictionary<char, byte> HungarianChars = new()
    {
        ['Á'] = 0x00, ['É'] = 0x01, ['Í'] = 0x02, ['Ó'] = 0x03, ['Ö'] = 0x04, ['Ő'] = 0x05, ['Ú'] = 0x06, ['Ü'] = 0x07, ['Ű'] = 0x08,
        ['á'] = 0x10, ['é'] = 0x11, ['í'] = 0x12, ['ó'] = 0x13, ['ö'] = 0x14, ['ő'] = 0x15, ['ú'] = 0x16, ['ü'] = 0x17, ['ű'] = 0x18,
    };

    // Token byte (0x00..0xff) -> Unicode display text. Ported verbatim from the reference
    // l_tokenized_unicode_char_map. Indices 0x95..0xff are keyword/operator tokens; 0x90..0x94 are
    // display-only error-message fragments; control/unused/binary bytes render as \xNN.
    private static readonly string[] TokenMap =
    {
        // 0x00..0x0f
        "Á", "É", "Í", "Ó", "Ö", "Ő", "Ú", "Ü",
        "Ű", "\\x09", "\\x0a", "\\x0b", "\\x0c", "\\x0d", "\\x0e", "\\x0f",
        // 0x10..0x1f
        "á", "é", "í", "ó", "ö", "ő", "ú", "ü",
        "ű", "\\x19", "\\x1a", "\\x1b", "\\x1c", "\\x1d", "\\x1e", "\\x1f",
        // 0x20..0x2f
        " ", "!", "\"", "#", "$", "%", "&", "'", "(", ")", "*", "+", ",", "-", ".", "/",
        // 0x30..0x3f
        "0", "1", "2", "3", "4", "5", "6", "7", "8", "9", ":", ";", "<", "=", ">", "?",
        // 0x40..0x4f
        "@", "A", "B", "C", "D", "E", "F", "G", "H", "I", "J", "K", "L", "M", "N", "O",
        // 0x50..0x5f  (0x5c backslash rendered as "\\" so it round-trips through the escape parser)
        "P", "Q", "R", "S", "T", "U", "V", "W", "X", "Y", "Z", "[", "\\\\", "]", "^", "_",
        // 0x60..0x6f
        "`", "a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o",
        // 0x70..0x7f
        "p", "q", "r", "s", "t", "u", "v", "w", "x", "y", "z", "{", "|", "}", "~", "\\x7f",
        // 0x80..0x8f
        "\\x80", "\\x81", "\\x82", "\\x83", "\\x84", "\\x85", "\\x86", "\\x87",
        "\\x88", "\\x89", "\\x8a", "\\x8b", "\\x8c", "\\x8d", "\\x8e", "\\x8f",
        // 0x90..0x94 error-message fragment tokens, then operator/keyword tokens from 0x95
        "Cannot ", "No ", "Bad ", "rgument", " missing",
        ")", "(", "&", "+", "<", "=", "<=", ">", "<>", ">=", "^",
        ";", "/", "-", "=<", ",", "><", "=>", "#", "*",
        "TOKEN#A9", "TOKEN#AA",
        "POLIGON", "RECTANGLE", "ELLIPSE", "BORDER", "USING",
        "AT", "ATN", "XOR", "VOLUME", "TO", "THEN", "TAB", "STYLE",
        "STEP", "RATE", "PROMPT", "PITCH", "PAPER", "PALETTE", "PAINT", "OR",
        "ORD", "OFF", "NOT", "MODE", "INK", "INKEY$", "DURATION", "DELAY",
        "CHARACTER", "AND", "TOKEN#CA", "TOKEN#CB",
        "EXCEPTION", "RENUMBER", "FKEY", "AUTO",
        "LPRINT", "EXT", "VERIFY", "TRACE", "STOP", "SOUND", "SET", "SAVE",
        "RUN", "RETURN", "RESTORE", "READ", "RANDOMIZE", "PRINT", "POKE", "PLOT",
        "OUT", "OUTPUT", "OPEN", "ON", "OK", "NEXT", "NEW", "LOMEM",
        "LOAD", "LLIST", "LIST", "LET", "INPUT", "IF", "GRAPHICS", "GOTO",
        "GOSUB", "GET", "FOR", "END", "ELSE", "DIM", "DELETE", "DEF",
        "CONTINUE", "CLS", "CLOSE", "DATA", "REM", ":", "!", "\\xff",
    };

    // Tokenizing lookup built from TokenMap[0x80..0xff], keyed by the raw (upper-case) token string.
    private static readonly Dictionary<string, byte> TokenLookup = BuildTokenLookup();
    private static readonly int LongestToken = TokenLookup.Keys.Max(key => key.Length);

    private static Dictionary<string, byte> BuildTokenLookup()
    {
        var lookup = new Dictionary<string, byte>(StringComparer.Ordinal);
        for (int i = 0x80; i <= 0xff; i++)
        {
            // Only upper-case/symbol tokens are matchable; lower-case fragments and the \xNN
            // placeholders never match an upper-cased input, so they are simply skipped here.
            string token = TokenMap[i];
            string upper = token.ToUpperInvariant();
            if (upper == token && !token.StartsWith("\\", StringComparison.Ordinal))
            {
                lookup.TryAdd(token, (byte)i);
            }
        }

        return lookup;
    }
}
