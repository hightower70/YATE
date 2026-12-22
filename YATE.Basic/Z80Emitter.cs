using System.Globalization;
using System.Text;

namespace YATE.Basic;

/// <summary>
/// A small Z80 code writer: instructions as bytes with their assembler text, labels, absolute and relative fix-ups, and
/// a listing in the layout of sjasmplus <c>--lst</c>, so <c>ListingFile</c> can read it back.
/// </summary>
internal sealed class Z80Emitter
{
    private readonly List<byte> _bytes = new();
    private readonly Dictionary<string, int> _labels = new(StringComparer.Ordinal);
    private readonly List<Fixup> _fixups = new();
    private readonly List<ListingEntry> _listing = new();

    public Z80Emitter(int origin) => Origin = origin;

    public int Origin { get; }

    /// <summary>The address of the next byte.</summary>
    public int Address => Origin + _bytes.Count;

    public int Length => _bytes.Count;

    public IReadOnlyDictionary<string, int> Labels => _labels;

    /// <summary>A comment written before the next instruction in the listing, such as the BASIC line.</summary>
    public void Comment(string text) => _listing.Add(new ListingEntry(Address, 0, "; " + text, IsComment: true));

    public void Label(string name) => Label(name, Address);

    public void Label(string name, int address)
    {
        if (!_labels.TryAdd(name, address))
        {
            throw new InvalidOperationException($"The label {name} is defined twice.");
        }

        _listing.Add(new ListingEntry(address, 0, name + ":", IsComment: true));
    }

    public bool HasLabel(string name) => _labels.ContainsKey(name);

    /// <summary>Writes an instruction or data. <paramref name="label"/> is written as a 16-bit address at <paramref name="labelOffset"/>.</summary>
    public void Emit(string text, byte[] bytes, string? label = null, int labelOffset = -1, int addend = 0)
    {
        if (label is not null)
        {
            _fixups.Add(new Fixup(_bytes.Count + labelOffset, label, Relative: false, Address + bytes.Length, addend));
        }

        _listing.Add(new ListingEntry(Address, bytes.Length, text, IsComment: false));
        _bytes.AddRange(bytes);
    }

    private void EmitRelative(string text, byte opcode, string label)
    {
        _fixups.Add(new Fixup(_bytes.Count + 1, label, Relative: true, Address + 2, 0));
        _listing.Add(new ListingEntry(Address, 2, text, IsComment: false));
        _bytes.Add(opcode);
        _bytes.Add(0);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Instructions
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Writes instructions given as assembler text (see <see cref="Z80Assembler"/>); a line <c>name:</c> defines a label.
    /// Text after <c>;</c> stays in the listing as a note.
    /// </summary>
    public void A(params string[] lines)
    {
        foreach (string line in lines)
        {
            string trimmed = line.Trim();
            if (trimmed.EndsWith(':'))
            {
                Label(trimmed[..^1]);
                continue;
            }

            Z80Assembler.Instruction instruction = Z80Assembler.Assemble(trimmed);
            string text = string.Join(" ", trimmed.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries));
            if (instruction.Relative)
            {
                _fixups.Add(new Fixup(_bytes.Count + instruction.LabelAt, instruction.Label!, Relative: true, Address + instruction.Bytes.Length, instruction.Addend));
                _listing.Add(new ListingEntry(Address, instruction.Bytes.Length, text, IsComment: false));
                _bytes.AddRange(instruction.Bytes);
            }
            else
            {
                Emit(text, instruction.Bytes, instruction.Label, instruction.LabelAt, instruction.Addend);
            }
        }
    }

    public void LdHl(int value, string? note = null) => Emit($"LD HL,{Hex(value)}{Note(note)}", [0x21, Lo(value), Hi(value)]);

    public void LdHl(string label, string? note = null) => Emit($"LD HL,{label}{Note(note)}", [0x21, 0, 0], label, 1);

    public void LdDe(int value) => Emit($"LD DE,{Hex(value)}", [0x11, Lo(value), Hi(value)]);

    public void LdDe(string label) => Emit($"LD DE,{label}", [0x11, 0, 0], label, 1);

    public void LdBc(int value) => Emit($"LD BC,{Hex(value)}", [0x01, Lo(value), Hi(value)]);

    public void LdA(int value) => Emit($"LD A,{Hex8(value)}", [0x3e, (byte)value]);

    public void LdB(int value) => Emit($"LD B,{Hex8(value)}", [0x06, (byte)value]);

    public void StoreHl(int address, string? note = null) =>
        Emit($"LD ({Hex(address)}),HL{Note(note)}", [0x22, Lo(address), Hi(address)]);

    public void LdHlFrom(int address, string? note = null) =>
        Emit($"LD HL,({Hex(address)}){Note(note)}", [0x2a, Lo(address), Hi(address)]);

    public void Call(int address, string? note = null) => Emit($"CALL {Hex(address)}{Note(note)}", [0xcd, Lo(address), Hi(address)]);

    public void Call(string label) => Emit($"CALL {label}", [0xcd, 0, 0], label, 1);

    public void Jp(int address, string? note = null) => Emit($"JP {Hex(address)}{Note(note)}", [0xc3, Lo(address), Hi(address)]);

    public void Jp(string label) => Emit($"JP {label}", [0xc3, 0, 0], label, 1);

    public void Jp(Condition condition, string label) =>
        Emit($"JP {ConditionText(condition)},{label}", [(byte)(0xc2 | (int)condition << 3), 0, 0], label, 1);

    public void Jr(string label) => EmitRelative($"JR {label}", 0x18, label);

    public void Jr(Condition condition, string label)
    {
        if (condition > Condition.C)
        {
            throw new ArgumentException("JR takes only NZ, Z, NC and C.", nameof(condition));
        }

        EmitRelative($"JR {ConditionText(condition)},{label}", (byte)(0x20 | (int)condition << 3), label);
    }

    public void Djnz(string label) => EmitRelative($"DJNZ {label}", 0x10, label);

    public void Ret() => Emit("RET", [0xc9]);

    public void Rst18(params byte[] operations)
    {
        byte[] bytes = [0xdf, .. operations];
        bytes[^1] |= 0x80;
        string ops = string.Join(",", bytes.Skip(1).Select(b => Hex8(b)));
        Emit($"RST 18h : DB {ops}", bytes);
    }

    public void Rst30(byte function, string? note = null) => Emit($"RST 30h : DB {Hex8(function)}{Note(note)}", [0xf7, function]);

    public void Op(string text, params byte[] bytes) => Emit(text, bytes);

    // ----------------------------------------------------------------------------------------------------------------
    // Data
    // ----------------------------------------------------------------------------------------------------------------

    public void Db(byte[] bytes, string? note = null)
    {
        for (int i = 0; i < bytes.Length; i += 8)
        {
            byte[] part = bytes[i..Math.Min(bytes.Length, i + 8)];
            Emit($"DB {string.Join(",", part.Select(b => Hex8(b)))}{(i == 0 ? Note(note) : string.Empty)}", part);
        }
    }

    public void Dw(int value) => Emit($"DW {Hex(value)}", [Lo(value), Hi(value)]);

    public void Dw(string label) => Emit($"DW {label}", [0, 0], label, 0);

    // ----------------------------------------------------------------------------------------------------------------
    // Linking
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Resolves the fix-ups. <paramref name="extraLabels"/> are labels outside the code, such as variables.</summary>
    /// <exception cref="InvalidOperationException">A label is missing or a relative jump is too far.</exception>
    public byte[] Link()
    {
        byte[] image = _bytes.ToArray();
        foreach (Fixup fixup in _fixups)
        {
            if (!_labels.TryGetValue(fixup.Label, out int target))
            {
                throw new InvalidOperationException($"The label {fixup.Label} is missing.");
            }

            target += fixup.Addend;
            if (fixup.Relative)
            {
                int distance = target - fixup.NextAddress;
                if (distance is < -128 or > 127)
                {
                    throw new InvalidOperationException($"A relative jump to {fixup.Label} is too far.");
                }

                image[fixup.Offset] = (byte)distance;
            }
            else
            {
                image[fixup.Offset] = Lo(target);
                image[fixup.Offset + 1] = Hi(target);
            }
        }

        return image;
    }

    /// <summary>The listing of the linked image, in the layout of sjasmplus <c>--lst</c>.</summary>
    public string Listing(byte[] image)
    {
        var text = new StringBuilder();
        int row = 1;
        foreach (ListingEntry entry in _listing)
        {
            if (entry.IsComment)
            {
                text.Append(CultureInfo.InvariantCulture, $"{row,5}  {entry.Address:X4}              {entry.Text}\n");
                row++;
                continue;
            }

            int offset = entry.Address - Origin;
            for (int i = 0; i < Math.Max(1, entry.Length); i += 4)
            {
                int count = Math.Min(4, entry.Length - i);
                string bytes = string.Join(" ", image.Skip(offset + i).Take(count).Select(b => b.ToString("X2", CultureInfo.InvariantCulture)));
                string source = i == 0 ? entry.Text : string.Empty;
                string row5 = string.Create(CultureInfo.InvariantCulture, $"{row,5}{(i == 0 ? " " : "+")} {entry.Address + i:X4} {bytes,-12}    {source}");
                text.Append(row5.TrimEnd()).Append('\n');
            }

            row++;
        }

        text.Append("\nValue    Label\n------ - -----------------------------------------------------------\n");
        foreach ((string name, int value) in _labels.OrderBy(pair => pair.Value))
        {
            text.Append(CultureInfo.InvariantCulture, $"0x{value:X4}   {name}\n");
        }

        return text.ToString();
    }

    // ----------------------------------------------------------------------------------------------------------------

    public static string Hex(int value) => $"{value & 0xffff:X4}h";

    public static string Hex8(int value) => $"{value & 0xff:X2}h";

    private static string Note(string? note) => note is null ? string.Empty : $"    ; {note}";

    private static byte Lo(int value) => (byte)value;

    private static byte Hi(int value) => (byte)(value >> 8);

    private static string ConditionText(Condition condition) => condition switch
    {
        Condition.NZ => "NZ",
        Condition.Z => "Z",
        Condition.NC => "NC",
        Condition.C => "C",
        Condition.PO => "PO",
        Condition.PE => "PE",
        Condition.P => "P",
        _ => "M",
    };

    private sealed record Fixup(int Offset, string Label, bool Relative, int NextAddress, int Addend);

    private sealed record ListingEntry(int Address, int Length, string Text, bool IsComment);
}

/// <summary>Z80 condition codes, numbered as in the opcodes.</summary>
internal enum Condition
{
    NZ = 0,
    Z = 1,
    NC = 2,
    C = 3,
    PO = 4,
    PE = 5,
    P = 6,
    M = 7,
}
