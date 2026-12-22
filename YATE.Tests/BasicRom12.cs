using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Ide.Contracts;

namespace YATE.Tests;

/// <summary>
/// A TVC with BASIC 1.2 that runs small pieces of machine code against the ROM, for the BASIC compiler's ROM contract
/// (BASIC_COMPILER_PLAN.md). A piece is started from BASIC like <c>PRINT USR(6656)</c>, so IY, IX and HL' are set up as
/// the interpreter leaves them for machine code, and it ends with RET back into BASIC.
/// </summary>
internal sealed class BasicRom12 : IDisposable
{
    public const ushort CodeAddress = 0x1a00;
    public const ushort DataAddress = 0x5000;
    public const ushort ResultAddress = 0x6000;

    /// <summary>Where <see cref="Z80Code.SaveState"/> keeps IY, then AF, HL, DE, BC, IX.</summary>
    public const ushort StateAddress = 0x6f00;

    public BasicRom12()
    {
        Machine = new TvcMachine(PortableTvcRomVersion.Basic12);
    }

    public TvcMachine Machine { get; }

    /// <summary>Loads code at 1A00h and data at 5000h, calls the code from BASIC and runs until BASIC has taken over again.</summary>
    public void Run(Z80Code code, byte[]? data = null, int frames = 60)
    {
        var segments = new List<LoadSegment> { new(CodeAddress, code.Build(CodeAddress)) };
        if (data is { Length: > 0 })
        {
            segments.Add(new LoadSegment(DataAddress, data));
        }

        Machine.LoadProgram(segments, null);
        Machine.StartProgram(CodeAddress);
        Machine.Session.RunFrames(frames);
    }

    public byte Peek(int address) => Machine.Core.Memory.Peek(new TvcAddress((ushort)address));

    public ushort PeekWord(int address) => (ushort)(Peek(address) | Peek(address + 1) << 8);

    public byte[] Read(int address, int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < length; i++)
        {
            bytes[i] = Peek(address + i);
        }

        return bytes;
    }

    public void Poke(int address, params byte[] bytes)
    {
        for (int i = 0; i < bytes.Length; i++)
        {
            Machine.Core.Memory.Poke(new TvcAddress((ushort)(address + i)), bytes[i]);
        }
    }

    public ushort SavedIy => PeekWord(StateAddress);
    public byte SavedA => Peek(StateAddress + 3);
    public byte SavedF => Peek(StateAddress + 2);
    public ushort SavedHl => PeekWord(StateAddress + 4);
    public ushort SavedDe => PeekWord(StateAddress + 6);
    public ushort SavedBc => PeekWord(StateAddress + 8);
    public ushort SavedIx => PeekWord(StateAddress + 10);

    public string[] Screen => Machine.ReadTextScreen();

    public void Dispose() => Machine.Dispose();
}

/// <summary>Just enough of a Z80 assembler for the contract tests: bytes, absolute jumps to labels.</summary>
internal sealed class Z80Code
{
    private readonly List<byte> _bytes = new();
    private readonly Dictionary<string, int> _labels = new();
    private readonly List<(int Offset, string Label)> _fixups = new();

    public Z80Code Db(params byte[] bytes)
    {
        _bytes.AddRange(bytes);
        return this;
    }

    public Z80Code Label(string name)
    {
        _labels[name] = _bytes.Count;
        return this;
    }

    private Z80Code Word(int value) => Db((byte)value, (byte)(value >> 8));

    private Z80Code Ref(string label)
    {
        _fixups.Add((_bytes.Count, label));
        return Db(0, 0);
    }

    public Z80Code LdHl(int value) => Db(0x21).Word(value);
    public Z80Code LdDe(int value) => Db(0x11).Word(value);
    public Z80Code LdBc(int value) => Db(0x01).Word(value);
    public Z80Code LdA(int value) => Db(0x3e, (byte)value);
    public Z80Code LdIy(int value) => Db(0xfd, 0x21).Word(value);
    public Z80Code LdIyFrom(int address) => Db(0xfd, 0x2a).Word(address);
    public Z80Code StoreIy(int address) => Db(0xfd, 0x22).Word(address);
    public Z80Code StoreHl(int address) => Db(0x22).Word(address);
    public Z80Code StoreA(int address) => Db(0x32).Word(address);
    public Z80Code Call(int address) => Db(0xcd).Word(address);
    public Z80Code Jp(int address) => Db(0xc3).Word(address);
    public Z80Code Jp(string label) => Db(0xc3).Ref(label);
    public Z80Code JpZ(string label) => Db(0xca).Ref(label);
    public Z80Code JpNz(string label) => Db(0xc2).Ref(label);
    public Z80Code LdHlLabel(string label) => Db(0x21).Ref(label);
    public Z80Code PushLabel(string label) => LdHlLabel(label).Db(0xe5);
    public Z80Code Ret() => Db(0xc9);

    /// <summary>RST 18h with operation bytes; bit 7 is set on the last one here.</summary>
    public Z80Code Rst18(params byte[] operations)
    {
        Db(0xdf);
        for (int i = 0; i < operations.Length; i++)
        {
            Db(i == operations.Length - 1 ? (byte)(operations[i] | 0x80) : operations[i]);
        }

        return this;
    }

    /// <summary>Pushes the 7-byte number at <paramref name="address"/> (constant layout) on the BASIC stack, through EAA2h.</summary>
    public Z80Code PushConstant(int address) => LdHl(address).Call(0xeaa2);

    /// <summary>Copies <paramref name="length"/> bytes from the top of the BASIC stack to <paramref name="address"/>.</summary>
    public Z80Code CopyStack(int address, int length) =>
        Db(0xfd, 0xe5, 0xe1).LdDe(address).LdBc(length).Db(0xed, 0xb0); // PUSH IY / POP HL / LD DE / LD BC / LDIR

    /// <summary>Stores IY, AF, HL, DE, BC and IX at <see cref="BasicRom12.StateAddress"/>; changes no register but SP's memory.</summary>
    public Z80Code SaveState()
    {
        const int at = BasicRom12.StateAddress;
        StoreIy(at);
        Db(0xf5, 0xe5); // PUSH AF / PUSH HL
        Db(0xf5, 0xe1).StoreHl(at + 2); // AF
        Db(0xe1, 0xe5).StoreHl(at + 4); // HL (kept on the stack)
        Db(0xed, 0x53).Word(at + 6); // LD (nn),DE
        Db(0xed, 0x43).Word(at + 8); // LD (nn),BC
        Db(0xdd, 0x22).Word(at + 10); // LD (nn),IX
        return Db(0xe1, 0xf1); // POP HL / POP AF
    }

    public byte[] Build(int origin)
    {
        byte[] code = _bytes.ToArray();
        foreach ((int offset, string label) in _fixups)
        {
            int target = origin + _labels[label];
            code[offset] = (byte)target;
            code[offset + 1] = (byte)(target >> 8);
        }

        return code;
    }
}
