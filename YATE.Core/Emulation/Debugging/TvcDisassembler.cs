#nullable enable

using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation.Debugging;

/// <param name="Bytes">The instruction and the data that belongs to it, such as the function byte after RST 30h.</param>
/// <param name="Comment">Names of system calls and of the addresses used.</param>
public sealed record DisassemblyLine(
    ushort Address,
    TvcAddress Location,
    byte[] Bytes,
    string Text,
    string Label,
    string Comment)
{
    public ushort NextAddress => (ushort)(Address + Bytes.Length);

    public override string ToString()
    {
        string text = $"{Address:X4} {Location,-10} {Convert.ToHexString(Bytes.AsSpan(0, Math.Min(Bytes.Length, 4))),-8}  {Text}";
        string withComment = Comment.Length > 0 ? $"{text,-52} ; {Comment}" : text;

        return Label.Length > 0 ? $"{Label}:\n{withComment}" : withComment;
    }
}

/// <summary>
/// Disassembles without side effects and knows the data the TVC's ROM places after some calls: RST 08h (error number),
/// RST 18h (BASIC operations), RST 30h (system function) and the ROM's inline text output. The call names and formats
/// come from FreeTVC (GPL-3.0-or-later).
/// </summary>
public sealed class TvcDisassembler
{
    private const byte CallOpcode = 0xcd;
    private const byte Rst08 = 0xcf;
    private const byte Rst18 = 0xdf;
    private const byte Rst30 = 0xf7;
    private const int MaxBasicOperations = 32;

    private static readonly Dictionary<byte, string> SystemCalls = new()
    {
        [0x01] = "VID_CHOUT", [0x02] = "VID_BKOUT", [0x03] = "BTEXT", [0x04] = "VMODE", [0x05] = "CLS", [0x06] = "BABS",
        [0x07] = "BREL", [0x08] = "BON", [0x09] = "BOFF", [0x0a] = "FILL", [0x0b] = "DEFC", [0x0c] = "PAL",
        [0x0d] = "polygon", [0x0e] = "ellipse", [0x91] = "KBD_CHIN", [0x93] = "KBD_STATUS", [0xa1] = "ED_CHIN",
        [0x21] = "ED_CHOUT", [0xa2] = "ED_BKIN", [0x22] = "ED_BKOUT", [0x23] = "CPOS", [0xa3] = "CPOS", [0x24] = "CFIX",
        [0xa4] = "CFIX", [0x33] = "TONE_SET", [0x41] = "PAR_CHOUT", [0x42] = "PAR_BKOUT", [0xd1] = "CAS_CHIN",
        [0x51] = "CAS_CHOUT", [0xd2] = "CAS_BKIN", [0x52] = "CAS_BKOUT", [0xd3] = "CAS_OPEN", [0x53] = "CAS_CRTE",
        [0xd4] = "CAS_CLOSE", [0x54] = "CAS_CLOSE", [0xd5] = "CAS_VERIFY", [0xe1] = "SER_CHIN", [0x61] = "SER_CHOUT",
        [0xe2] = "SER_BKIN", [0x62] = "SER_BKOUT", [0xe3] = "RS232_SET", [0x63] = "RS232_SET", [0xe4] = "RS232_CLOSE",
        [0x64] = "RS232_CLOSE", [0x71] = "HI_MEM_SET", [0xf1] = "HI_MEM_SET", [0x72] = "EXP_DIRECT", [0xf2] = "EXP_DIRECT",
        [0x73] = "IO_DIRECT", [0xf3] = "IO_DIRECT", [0x74] = "SLOT_NUM", [0xf4] = "SLOT_NUM",
    };

    private readonly PortableTvcMemory _memory;
    private readonly SymbolTable _symbols;
    private readonly Z80Disassembler _disassembler;

    public TvcDisassembler(PortableTvcMemory memory, SymbolTable symbols)
    {
        _memory = memory;
        _symbols = symbols;
        _disassembler = new Z80Disassembler
        {
            HexConstDisplayMode = Z80Disassembler.HexConstDisplay.Prefix,
            ReadByte = memory.Peek
        };
    }

    public static string? SystemCallName(byte function) => SystemCalls.GetValueOrDefault(function);

    public IReadOnlyList<DisassemblyLine> Disassemble(ushort address, int count)
    {
        var lines = new List<DisassemblyLine>(count);
        for (int i = 0; i < count; i++)
        {
            lines.Add(Disassemble(address));
            address = lines[^1].NextAddress;
        }

        return lines;
    }

    public DisassemblyLine Disassemble(ushort address)
    {
        Z80DisassemblerInstruction instruction = _disassembler.Disassemble(address);
        int length = instruction.Length;
        string text = instruction.Asm;
        string comment = string.Empty;
        ushort next = (ushort)(address + length);
        switch (_memory.Peek(address))
        {
            case Rst30:
                byte function = _memory.Peek((ushort)(address + 1));
                length = 2;
                text = $"RST 0x30 : DB ${function:X2}";
                comment = $"{SystemCallName(function) ?? "unknown"} (class {(function >> 4) & 7}, function {function & 15})";
                break;

            case Rst08:
                length = 2;
                text = $"RST 0x08 : DB ${_memory.Peek(next):X2}";
                comment = $"BASIC error {_memory.Peek(next)}";
                break;

            case Rst18 when BasicOperationsLength(next) is var operations and > 0:
                length += operations;
                text = "RST 0x18 : DB " + string.Join(',', ReadBytes(next, operations).Select(b => $"${b:X2}"));
                comment = "BASIC operations";
                break;

            case CallOpcode when IsInlineText(instruction.WordVal):
                int textLength = _memory.Peek(next);
                string shown = string.Concat(ReadBytes((ushort)(next + 1), textLength).Select(b => b is >= 0x20 and < 0x7f ? (char)b : '.'));
                length += 1 + textLength;
                text += $" : DB {textLength},...";
                comment = $"prints \"{shown}\"";
                break;

            default:
                if (instruction.WordVal is { } value && NameOf(value) is { } name)
                {
                    comment = name;
                }

                break;
        }

        TvcAddress location = _memory.Locate(address);

        return new DisassemblyLine(
            address, location, ReadBytes(address, length), text, _symbols.At(address, location)?.Name ?? string.Empty, comment);
    }

    private string? NameOf(ushort address) => _symbols.At(address, _memory.Locate(address))?.Name;

    private bool IsInlineText(ushort? target) =>
        target is { } address && _symbols.Find("print_inline") is { } symbol && _memory.Locate(address) == symbol.Location;

    /// <summary>Operations up to the first with bit 7 set; operation 05h has an operand. 0 if no end is found.</summary>
    private int BasicOperationsLength(ushort address)
    {
        int length = 0;
        while (length < MaxBasicOperations)
        {
            byte operation = _memory.Peek((ushort)(address + length));
            length += (operation & 0x7f) == 0x05 ? 2 : 1;
            if ((operation & 0x80) != 0)
            {
                return length;
            }
        }

        return 0;
    }

    private byte[] ReadBytes(ushort address, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
        {
            bytes[i] = _memory.Peek((ushort)(address + i));
        }

        return bytes;
    }
}
