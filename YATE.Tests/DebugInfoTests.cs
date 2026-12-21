using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using Xunit;

namespace YATE.Tests;

/// <summary>Addresses, expressions, symbols and disassembly.</summary>
public sealed class DebugInfoTests
{
    [Theory]
    [InlineData("1720", "1720")]
    [InlineData("0xC000", "C000")]
    [InlineData("$ffff", "FFFF")]
    [InlineData("0B23h", "0B23")]
    [InlineData("U2:1000", "U2:1000")]
    [InlineData("vid:3fff", "VID0:3FFF")]
    [InlineData("card3:10", "CARD3:0010")]
    public void Addresses_are_read(string text, string expected)
    {
        Assert.True(TvcAddress.TryParse(text, out TvcAddress address));
        Assert.Equal(expected, address.ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("10000")]
    [InlineData("U2:4000")]
    [InlineData("U9:0")]
    [InlineData("5:0")]
    [InlineData(":0")]
    [InlineData("a:b:c")]
    [InlineData("-1")]
    [InlineData("xyz")]
    public void Bad_addresses_are_refused(string text) => Assert.False(TvcAddress.TryParse(text, out _));

    /// <summary>What the CPU sees at an address is what the bank holds there, with any paging.</summary>
    [Theory]
    [InlineData(PortableTvcHardwareVersion.Tvc32k)]
    [InlineData(PortableTvcHardwareVersion.Tvc64k)]
    [InlineData(PortableTvcHardwareVersion.Tvc64kPaging)]
    [InlineData(PortableTvcHardwareVersion.Tvc64kPlus)]
    public void Bank_and_CPU_address_show_the_same_byte(PortableTvcHardwareVersion version)
    {
        var core = new PortableTvcCore();
        PortableTvcMemory memory = core.Memory;
        memory.HardwareVersion = version;
        var random = new Random(1);
        foreach (TvcBank bank in Enum.GetValues<TvcBank>())
        {
            for (int offset = 0; offset < 0x4000; offset += 0x111)
            {
                memory.Poke(new TvcAddress((ushort)offset, bank), (byte)random.Next(256));
            }
        }

        var seen = new HashSet<TvcBank>();
        for (int paging = 0; paging < 0x10000; paging += 7)
        {
            core.Cpu.m_ports.Write(0x02, (byte)paging);
            core.Cpu.m_ports.Write(0x03, (byte)(paging >> 2));
            core.Cpu.m_ports.Write(0x0f, (byte)(paging >> 8));
            for (int address = 0; address < 0x10000; address += 0x1110)
            {
                TvcAddress location = memory.Locate((ushort)address);
                seen.Add(location.Bank!.Value);
                Assert.True(memory.Peek((ushort)address) == memory.Peek(location), $"{address:X4} is not {location}");
            }
        }

        Assert.Superset(new HashSet<TvcBank> { TvcBank.Sys, TvcBank.Ext, TvcBank.Cart, TvcBank.U0, TvcBank.U1, TvcBank.U2, TvcBank.Vid0, TvcBank.Card0 }, seen);
        if (version == PortableTvcHardwareVersion.Tvc64kPlus)
        {
            Assert.Superset(new HashSet<TvcBank> { TvcBank.U3, TvcBank.Vid1, TvcBank.Vid2, TvcBank.Vid3 }, seen);
        }
    }

    [Fact]
    public void Poke_changes_ram_only()
    {
        var core = new PortableTvcCore();
        Assert.True(core.Memory.Poke(new TvcAddress(0x4010), 0x5a));
        Assert.Equal(0x5a, core.Memory.Peek(new TvcAddress(0x10, TvcBank.U1)));
        byte rom = core.Memory.Peek(new TvcAddress(0x10, TvcBank.Sys));
        Assert.False(core.Memory.Poke(new TvcAddress(0x10, TvcBank.Sys), (byte)~rom));
        Assert.Equal(rom, core.Memory.Peek(new TvcAddress(0x10, TvcBank.Sys)));
    }

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("10 - 3 - 2", 5)]
    [InlineData("0x10 + $10 + 10h + 10", 58)]
    [InlineData("1 << 4 | 3", 19)]
    [InlineData("7 & 3 == 3", 1)] // as in C: == binds tighter than &
    [InlineData("1 || 0 && 0", 1)]
    [InlineData("!0 + ~0 + -1", -1)]
    [InlineData("5 / 0 + 5 % 0", 0)]
    [InlineData("A == 0x12 && f == 0x81", 1)]
    [InlineData("sf + zf * 2 + cf * 4", 5)]
    [InlineData("hl'", 0xbeef)]
    [InlineData("[HL]", 0x34)]
    [InlineData("w[HL]", 0x5634)]
    [InlineData("w[hl] != 0 && A!=0", 1)]
    [InlineData("[U1:1]", 0x56)]
    [InlineData("[start + 1]", 0x56)]
    [InlineData("START >= 0x4000 && start <= 4000h", 1)]
    public void Expressions_are_evaluated(string text, long expected)
    {
        var core = new PortableTvcCore();
        core.Memory.Load([0x34, 0x56], 0x4000);
        core.Cpu.Registers.AF = 0x1281;
        core.Cpu.Registers.HL = 0x4000;
        core.Cpu.Registers._HL_ = 0xbeef;
        var symbols = new SymbolTable();
        Assert.Empty(symbols.Load("start = 0x4000", "test"));

        Assert.Equal(expected, DebugExpression.Parse(text, symbols).Evaluate(new DebugContext(core)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("1 +")]
    [InlineData("(1")]
    [InlineData("[HL")]
    [InlineData("A = 1")]
    [InlineData("1 2")]
    [InlineData("12xy")]
    [InlineData("unknown")]
    public void Bad_expressions_are_refused(string text) =>
        Assert.Contains("at position", Assert.Throws<FormatException>(() => DebugExpression.Parse(text)).Message);

    [Fact]
    public void Deep_nesting_is_refused_instead_of_crashing() =>
        Assert.Throws<FormatException>(() => DebugExpression.Parse(new string('(', 100_000)));

    [Theory]
    [InlineData(PortableTvcRomVersion.Basic22, "print_inline", "FB78")]
    [InlineData(PortableTvcRomVersion.Basic12, "print_inline", "FE79")]
    public void Rom_symbols_fit_the_rom(PortableTvcRomVersion rom, string name, string address)
    {
        var core = new PortableTvcCore();
        core.Memory.LoadRom(PortableRomSet.Load(rom));
        var symbols = new SymbolTable();
        int count = symbols.LoadRomSymbols(core.Memory);

        Assert.True(count > 200, count.ToString());
        Assert.Equal(count, symbols.Symbols.Count);
        Assert.Equal(address, symbols.Find(name)!.Address.ToString("X4"));
        Assert.Equal(new TvcAddress(0x0b19, TvcBank.U0), symbols.Find("HI_MEM")!.Location);
        symbols.LoadRomSymbols(core.Memory);
        Assert.Equal(count, symbols.Symbols.Count);
    }

    [Fact]
    public void An_unknown_rom_has_no_symbols()
    {
        var core = new PortableTvcCore();
        core.Memory.LoadRom(new PortableRomSet(new byte[0x4000], new byte[0x2000]));
        Assert.Equal(0, new SymbolTable().LoadRomSymbols(core.Memory));
    }

    [Fact]
    public void Symbol_files_are_read_and_errors_reported()
    {
        var symbols = new SymbolTable();
        IReadOnlyList<string> errors = symbols.Load(
            "main: EQU 0x00001720 ; entry\r\n; only a comment\n.loop = 1730h\n5x = 1\nbad value\nbig EQU 0x12345\nworse = zz\n", "a");

        Assert.Equal(["line 4: expected a name", "line 5: expected '=' or EQU", "line 7: bad value 'zz'"], errors);
        Assert.Equal(["main", ".loop"], symbols.Symbols.Select(s => s.Name));
        Assert.Equal("entry", symbols.Find("MAIN")!.Comment);
        symbols.Load("main = 0x2000", "a");
        Assert.Equal(0x2000, symbols.Find("main")!.Address);
        Assert.Single(symbols.Symbols);
    }

    [Fact]
    public void Disassembly_knows_the_data_after_rom_calls()
    {
        var core = new PortableTvcCore();
        core.Memory.LoadRom(PortableRomSet.Load(PortableTvcRomVersion.Basic22));
        core.Memory.Load(
            [
                0xf7, 0xa1,                         // system call
                0xdf, 0x11, 0x05, 0x07, 0x92,       // BASIC operations; the 05h has an operand
                0xcf, 0x03,                         // error
                0xcd, 0x78, 0xfb, 0x02, 0x48, 0x69, // CALL print_inline, "Hi"
                0x2a, 0x19, 0x0b,                   // LD HL,(HI_MEM)
                0xdd, 0x36, 0x05, 0x10,             // LD (IX+5),10h
                0xc9
            ],
            0x4000);
        core.Cpu.m_ports.Write(0x02, 0x70); // SYS in page 3, U0 in page 0
        var debugger = new TvcDebugger(core);
        debugger.Symbols.LoadRomSymbols(core.Memory);
        debugger.Symbols.Load("main = 0x4000", "program");

        IReadOnlyList<DisassemblyLine> lines = debugger.Disassembler.Disassemble(0x4000, 7);

        Assert.Equal([2, 5, 2, 6, 3, 4, 1], lines.Select(l => l.Bytes.Length));
        Assert.Equal("main", lines[0].Label);
        Assert.StartsWith("ED_CHIN", lines[0].Comment);
        Assert.Equal("RST 0x18 : DB $11,$05,$07,$92", lines[1].Text);
        Assert.Equal("BASIC error 3", lines[2].Comment);
        Assert.Equal("prints \"Hi\"", lines[3].Comment);
        Assert.Equal("HI_MEM", lines[4].Comment);
        Assert.Equal("RET", lines[6].Text);
        Assert.Equal(new TvcAddress(0, TvcBank.U1), lines[0].Location);
    }

    [Fact]
    public void Every_opcode_can_be_disassembled()
    {
        var core = new PortableTvcCore();
        var disassembler = new TvcDisassembler(core.Memory, new SymbolTable());
        byte[][] prefixes = [[], [0xcb], [0xdd], [0xed], [0xfd], [0xdd, 0xcb, 0x01], [0xfd, 0xcb, 0x01], [0xdd, 0xdd]];
        foreach (byte[] prefix in prefixes)
        {
            for (int opcode = 0; opcode < 256; opcode++)
            {
                core.Memory.Load([.. prefix, (byte)opcode, 0x81, 0x82, 0x83], 0x4000);
                DisassemblyLine line = disassembler.Disassemble(0x4000);
                Assert.True(line.Bytes.Length > 0 && line.Text.Length > 0, $"{Convert.ToHexString(prefix)} {opcode:X2}");
            }
        }
    }
}
