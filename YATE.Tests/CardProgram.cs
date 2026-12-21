namespace YATE.Tests;

/// <summary>
/// Writes a Z80 program that uses a card. Everything it gets from the card goes into a running checksum in HL and, for the
/// last round, into memory from <see cref="Results"/> on.
/// </summary>
internal sealed class CardProgram
{
    public const ushort Start = 0x4000;
    public const ushort Results = 0x7000;

    private const ushort Round = 0x6fff;

    private readonly List<byte> _code = new();
    private readonly byte _portBase;
    private ushort _result = Results;
    private ushort _loop;

    /// <param name="slot">The slot of the card whose ports are used.</param>
    /// <param name="memoryMap">The value for port 02h.</param>
    public CardProgram(int slot, byte memoryMap)
    {
        _portBase = (byte)((slot + 1) * 16);
        Add(0xf3, 0x21, 0x00, 0x00, 0x3e, 0x00, 0x32, Low(Round), High(Round)); // DI / LD HL,0 / LD A,0 / LD (Round),A
        Add(0x3e, (byte)(slot << 6), 0xd3, 0x03); // LD A,slot / OUT (3),A
        Add(0x3e, memoryMap, 0xd3, 0x02); // LD A,map / OUT (2),A
    }

    private ushort Here => (ushort)(Start + _code.Count);

    /// <summary>What has been written up to here runs once, the rest again and again.</summary>
    public CardProgram Loop()
    {
        _loop = Here;
        _result = Results;

        return this;
    }

    public CardProgram Out(int register, params byte[] values)
    {
        foreach (byte value in values)
        {
            Add(0x3e, value, 0xd3, Port(register)); // LD A,value / OUT (n),A
        }

        return this;
    }

    /// <summary>Writes the number of the round.</summary>
    public CardProgram OutRound(int register) => Add(0x3a, Low(Round), High(Round), 0xd3, Port(register));

    public CardProgram In(int register, int count = 1)
    {
        for (int i = 0; i < count; i++)
        {
            Add(0xdb, Port(register)); // IN A,(n)
            Keep();
        }

        return this;
    }

    /// <summary>Reads consecutive addresses.</summary>
    public CardProgram Read(int address, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Touch(address + i);
            Keep();
        }

        return this;
    }

    /// <summary>Reads the same address again and again.</summary>
    public CardProgram ReadPort(int address, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Touch(address);
            Keep();
        }

        return this;
    }

    /// <summary>Reads an address for its effect only.</summary>
    public CardProgram Touch(int address) => Add(0x3a, Low(address), High(address)); // LD A,(nn)

    /// <summary>Reads the address whose low byte is the number of the round, for its effect only.</summary>
    public CardProgram TouchRound(int page) =>
        Add(0x3a, Low(Round), High(Round), 0x4f, 0x06, High(page), 0x0a); // LD A,(Round) / LD C,A / LD B,n / LD A,(BC)

    public CardProgram Write(int address, params byte[] values)
    {
        foreach (byte value in values)
        {
            Add(0x3e, value, 0x32, Low(address), High(address)); // LD A,value / LD (nn),A
            address++;
        }

        return this;
    }

    public CardProgram WriteRound(int address) => Copy(Round, address, 1);

    /// <summary>Copies bytes in memory.</summary>
    public CardProgram Copy(int from, int to, int count)
    {
        for (int i = 0; i < count; i++)
        {
            Add(0x3a, Low(from + i), High(from + i), 0x32, Low(to + i), High(to + i)); // LD A,(nn) / LD (nn),A
        }

        return this;
    }

    public CardProgram WaitFor(int register, byte mask) =>
        Add(0xdb, Port(register), 0xe6, mask, 0x28, 0xfa); // IN A,(n) / AND mask / JR Z,-6

    /// <summary>Gets blocks of 256 bytes from a register into memory, each byte when the status says so.</summary>
    public CardProgram ReadBlocks(int status, byte mask, int data, ushort address, byte blocks)
    {
        Add(0x11, Low(address), High(address), 0x01, 0x00, blocks); // LD DE,address / LD BC,blocks*256
        ushort next = Here;
        WaitFor(status, mask);
        Add(0xdb, Port(data), 0x12, 0x13); // IN A,(n) / LD (DE),A / INC DE

        return Repeat(next);
    }

    /// <summary>Puts blocks of 256 bytes, which differ in every round, into a register.</summary>
    public CardProgram WriteBlocks(int status, byte mask, int data, byte blocks)
    {
        Add(0x01, 0x00, blocks); // LD BC,blocks*256
        ushort next = Here;
        WaitFor(status, mask);
        Add(0x3a, Low(Round), High(Round), 0x81, 0xd3, Port(data)); // LD A,(Round) / ADD A,C / OUT (n),A

        return Repeat(next);
    }

    /// <summary>About 3300 T-states each.</summary>
    public CardProgram Wait(byte times) =>
        Add(0x0e, times, 0x06, 0x00, 0x10, 0xfe, 0x0d, 0x20, 0xf9); // LD C,n / LD B,0 / DJNZ $ / DEC C / JR NZ,-7

    /// <summary>The program, which starts again at <see cref="Loop"/> or stays where it is.</summary>
    public byte[] End()
    {
        if (_loop != 0)
        {
            Add(0x3a, Low(Round), High(Round), 0x3c, 0x32, Low(Round), High(Round), 0xc3, Low(_loop), High(_loop)); // INC (Round) / JP Loop
        }
        else
        {
            Add(0x18, 0xfe); // JR $
        }

        return [.. _code];
    }

    // LD (nn),A / LD E,A / LD D,0 / LD B,H / LD C,L / ADD HL,HL / ADD HL,BC / ADD HL,DE
    private void Keep()
    {
        Add(0x32, Low(_result), High(_result), 0x5f, 0x16, 0x00, 0x44, 0x4d, 0x29, 0x09, 0x19);
        _result++;
    }

    // DEC C / JP NZ,next / DEC B / JP NZ,next
    private CardProgram Repeat(ushort next) => Add(0x0d, 0xc2, Low(next), High(next), 0x05, 0xc2, Low(next), High(next));

    private CardProgram Add(params byte[] code)
    {
        _code.AddRange(code);

        return this;
    }

    private byte Port(int register) => (byte)(_portBase + register);
    private static byte Low(int address) => (byte)address;
    private static byte High(int address) => (byte)(address >> 8);
}
