using YATE.Automation;
using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using Xunit;

namespace YATE.Tests;

public sealed class ListingFileTests
{
    private const string Text = """
        # file opened: a.asm
         1    0000                  ORG 1A00h
         2    1A00              CONST EQU 5
         3    1A00 3E 05        start:	LD A,CONST	; comment
         5    1A02 ~                INC A
         8    1A02 3C          >    INC A
        10    1A03                  INCLUDE "b.inc"
        # file opened: b.inc
         1+   1A03 32 34 12     sub: LD (0x1234),A
         2+   1A06 C9            RET
        # file closed: b.inc
        11    1A07 48 65 6C 6C  text: DB "Hello long"
        11    1A0B 6F 20 6C 6F
        11    1A0F 6E 67
        12    1A11              ADD
        20    4000 21 00 40     there: LD HL,there
        # file closed: a.asm

        Value    Label
        ------ - -----------------------------------------------------------
        0x0005   CONST
        0x1A00 X start
        0x1A04   start.loop
        """;

    private static readonly ListingFile Listing = ListingFile.Parse("a.lst", Text.ReplaceLineEndings("\n").Split('\n'));

    [Fact]
    public void Lines_keep_their_text_and_have_address_and_bytes()
    {
        Assert.Equal(Text.ReplaceLineEndings("\n").Split('\n').Length, Listing.Lines.Count);
        ListingLine line = Listing.Lines[3];
        Assert.Equal((ushort)0x1a00, line.Address);
        Assert.Equal([0x3e, 0x05], line.Bytes);
        Assert.EndsWith("start:  LD A,CONST      ; comment", line.Text);
        Assert.Empty(Listing.Lines[4].Bytes);
        Assert.Empty(Listing.Lines[14].Bytes); // the source ADD is not a byte
        Assert.Equal([0x32, 0x34, 0x12], Listing.Lines[8].Bytes);
    }

    [Fact]
    public void Rows_and_addresses_find_each_other()
    {
        Assert.Equal(3, Listing.FindRow(0x1a01));
        Assert.Equal(12, Listing.FindRow(0x1a0c));
        Assert.Equal(-1, Listing.FindRow(0x2000));
        Assert.True(Listing.TryGetAddress("a.lst", 9, out int address));
        Assert.Equal(0x1a03, address);
        Assert.False(Listing.TryGetAddress("a.lst", 3, out _));
    }

    [Fact]
    public void Labels_are_read()
    {
        Assert.Equal(3, Listing.Symbols.Count);
        Assert.Equal(0x1a04, Listing.Symbols["start.loop"]);
    }

    [Fact]
    public void Compare_counts_the_bytes_that_match()
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        byte[] code = [0x3e, 0x05, 0x3c, 0x32, 0x34, 0x12, 0xc9];
        for (int i = 0; i < code.Length; i++)
        {
            core.Memory.Poke(new TvcAddress((ushort)(0x1a00 + i), TvcBank.U0), code[i]);
        }

        (int matching, int total) = Listing.Compare(new MemoryView(core.Memory, TvcBank.U0));

        Assert.Equal(20, total);
        Assert.InRange(matching, 7, 10);
    }

    [Fact]
    public void Another_text_is_refused() =>
        Assert.Throws<FormatException>(() => ListingFile.Parse("a.lst", ["Hello", "12 monkeys"]));

    [Fact]
    public void The_rom_of_the_nanosd_card_is_read()
    {
        ListingFile listing = ListingFile.Load(Path.Combine(FindRepository(), "Expansions", "NanoSD", "ROMSource", "NanoSDROM.lst"));

        Assert.True(listing.Lines.Count(line => line.Bytes.Length > 0) > 2000);
        Assert.NotEqual(-1, listing.FindRow(0xc040));
    }

    private static string FindRepository()
    {
        string? folder = AppContext.BaseDirectory;
        while (folder is not null && !File.Exists(Path.Combine(folder, "YATE.sln")))
        {
            folder = Path.GetDirectoryName(folder);
        }

        return folder ?? throw new DirectoryNotFoundException("YATE.sln was not found.");
    }
}
