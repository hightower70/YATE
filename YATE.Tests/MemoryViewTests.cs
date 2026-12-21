using YATE.Automation.Debugging;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Expansions;
using YATE.Expansion.KiloCart;
using YATE.Expansion.MultiCart;
using Xunit;

namespace YATE.Tests;

public sealed class MemoryViewTests
{
    /// <summary>A card whose memory holds the number of the page.</summary>
    private sealed class PagedCard : IPortableTvcCard, IPortableTvcPagedMemory
    {
        public int PageCount => 4;
        public int PageIndex { get; set; }
        public byte PeekPage(int page, ushort pageAddress) => (byte)page;
        public byte MemoryRead(ushort pageAddress) => PeekPage(PageIndex, pageAddress);
        public void MemoryWrite(ushort pageAddress, byte data) => PageIndex = data;
        public void PortRead(ushort address, ref byte data) { }
        public void PortWrite(ushort address, byte data) { }
        public void PeriodicCallback(ulong cpuTStates) { }
        public void Reset() { }
        public byte GetId() => 0;
    }

    [Theory]
    [InlineData("KiloCart", 4)]
    [InlineData("MultiCart", 68)]
    public void Pages_of_a_cartridge_can_be_read_without_paging_them_in(string name, int pageCount)
    {
        var core = new PortableTvcCore();
        core.Expansions.SetInstalledExpansions([name == "KiloCart"
            ? new KiloCartExpansion("rom", new PatternFiles())
            : new MultiCartExpansion("rom", "rom", 0, false, new PatternFiles())]);
        core.ColdReset();
        core.Ports.Write(0x02, 0x00);
        IPortableTvcPagedMemory pages = core.Memory.GetPages(TvcBank.Cart);

        Assert.Equal(pageCount, pages.PageCount);
        Assert.Equal(pageCount, Enumerable.Range(0, pageCount).Select(pages.GetPageName).Distinct().Count());
        for (int page = 0; page < 4; page++)
        {
            int before = pages.PageIndex;
            byte[] seen = Read(new MemoryView(core.Memory, TvcBank.Cart, page));
            Assert.Equal(before, pages.PageIndex);

            if (name == "KiloCart")
            {
                core.Memory.Read((ushort)(0xfffc + page));
            }
            else
            {
                core.Memory.Write(0xc000, (byte)page);
            }

            Assert.Equal(page, pages.PageIndex);
            Assert.Equal(Read(new MemoryView(core.Memory, TvcBank.Cart)), seen);
        }
    }

    [Fact]
    public void Ram_pages_of_the_multicart_follow_its_roms()
    {
        var core = new PortableTvcCore();
        core.Expansions.SetInstalledExpansions([new MultiCartExpansion("rom", "rom", 0, false, new PatternFiles())]);
        core.ColdReset();
        core.Ports.Write(0x02, 0x00);
        core.Memory.Write(0xc000, 0x42); // RAM, page 2
        core.Memory.Write(0xc100, 0x99);
        IPortableTvcPagedMemory pages = core.Memory.GetPages(TvcBank.Cart);

        Assert.Equal(66, pages.PageIndex);
        Assert.Equal(0x99, pages.PeekPage(66, 0x100));
    }

    [Fact]
    public void A_breakpoint_on_a_card_page_waits_for_that_page()
    {
        var core = new PortableTvcCore();
        var card = new PagedCard();
        core.CardSlots.InsertCard(1, card);
        var debugger = new TvcDebugger(core);
        Assert.True(debugger.TryParseAddress("CARD1#2:0100", out TvcAddress address));
        Assert.Equal(new TvcAddress(0x100, TvcBank.Card1, 2), address);
        Assert.Equal("CARD1#2:0100", address.ToString());

        Assert.Equal(2, core.Memory.Peek(address));
        Assert.Equal(0xff, core.Memory.Peek(address with { Page = 9 }));
        Assert.Null(new MemoryView(core.Memory, TvcBank.Card1, 2).Find(0x1a00));
    }

    [Fact]
    public void A_bank_is_shown_where_it_is_paged_in()
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        var extension = new MemoryView(core.Memory, TvcBank.Ext);
        core.Memory.Poke(new TvcAddress(0x1234, TvcBank.U2), 0x5a);

        Assert.Equal((0xe000, 0x2000), (extension.BaseAddress, extension.Length));
        Assert.Equal(new TvcAddress(0x2010, TvcBank.Ext), extension.GetPlace(0xe010));
        Assert.Equal(0x5a, new MemoryView(core.Memory, TvcBank.U2).Peek(0x9234));
    }

    [Fact]
    public void A_view_finds_what_the_cpu_sees()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcMemory memory = machine.Core.Memory;

        Assert.Equal((ushort)0x1a00, new MemoryView(memory).Find(0x1a00));
        Assert.Equal((ushort)0x1a00, new MemoryView(memory, TvcBank.U0).Find(0x1a00));
        Assert.Null(new MemoryView(memory, TvcBank.U1).Find(0x1a00));
    }

    [Fact]
    public void A_listing_covers_the_memory_once()
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        core.Memory.Load([0x3e, 0x05, 0x21, 0x34, 0x12, 0xc9], 0x4000);
        var view = new MemoryView(core.Memory);

        DisassemblyListing listing = DisassemblyListing.Create(view, new SymbolTable(), [0x4003]);

        int next = 0;
        foreach (DisassemblyLine line in listing.Lines)
        {
            Assert.Equal(next, line.Address);
            next += line.Bytes.Length;
        }

        Assert.Equal(0x10000, next);
        DisassemblyLine cut = listing.Lines[listing.FindIndex(0x4002)];
        Assert.Equal("DB   $21", cut.Text);
        Assert.Equal(0x4003, listing.Lines[listing.FindIndex(0x4003)].Address);
        Assert.Equal(listing.FindIndex(0x4000), listing.FindIndex(0x4001));
        Assert.Equal(-1, listing.FindIndex(0x10000));
        Assert.Equal(7, listing.Lines[listing.FindIndex(0x4000)].TStates);
    }

    [Fact]
    public void A_listing_made_from_an_older_one_is_the_same_as_a_new_one()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcMemory memory = machine.Core.Memory;
        var symbols = new SymbolTable();
        symbols.LoadRomSymbols(memory);
        DisassemblyListing old = DisassemblyListing.Create(new MemoryView(memory), symbols, [0x1a00, 0x4001]);
        machine.RunFrames(5);
        memory.Write(0x4003, 0x21);
        machine.Core.Ports.Write(0x02, 0x50);
        ushort[] starts = [0x4001, 0x4005, 0xe000];

        string[] reused = Describe(DisassemblyListing.Create(new MemoryView(memory), symbols, starts, old));

        Assert.Equal(Describe(DisassemblyListing.Create(new MemoryView(memory), symbols, starts)), reused);

        static string[] Describe(DisassemblyListing listing) =>
            listing.Lines.Select(line => $"{line.Address:X4} {line.Location} {Convert.ToHexString(line.Bytes)} {line.Label} {line.Text} {line.Comment}").ToArray();
    }

    [Theory]
    [InlineData(new byte[] { 0xcd, 0x34, 0x12 }, 0x1234)]
    [InlineData(new byte[] { 0xca, 0x34, 0x12 }, 0x1234)]
    [InlineData(new byte[] { 0x18, 0xfe }, 0x4000)]
    [InlineData(new byte[] { 0x38, 0x02 }, 0x4004)]
    [InlineData(new byte[] { 0xf7 }, 0x0030)]
    [InlineData(new byte[] { 0x3a, 0x34, 0x12 }, 0x1234)]
    [InlineData(new byte[] { 0xdd, 0x21, 0x34, 0x12 }, 0x1234)]
    [InlineData(new byte[] { 0xdd, 0x36, 0x34, 0x12 }, null)]
    [InlineData(new byte[] { 0xed, 0x5b, 0x34, 0x12 }, 0x1234)]
    [InlineData(new byte[] { 0xed, 0xb0 }, null)]
    [InlineData(new byte[] { 0x3e, 0x05 }, null)]
    [InlineData(new byte[] { 0xdd, 0x7e, 0x05 }, null)]
    public void An_instruction_knows_the_address_in_it(byte[] code, int? target)
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        core.Memory.Load(code, 0x4000);

        Assert.Equal((ushort?)target, new TvcDisassembler(core.Memory, new SymbolTable()).Disassemble(0x4000).Target);
    }

    [Fact]
    public void A_view_finds_a_place_in_a_bank()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        PortableTvcMemory memory = machine.Core.Memory;
        var place = new TvcAddress(0x1a00, TvcBank.U0);

        Assert.Equal((ushort)0x1a00, new MemoryView(memory).Find(place));
        Assert.Equal((ushort)0x1a00, new MemoryView(memory, TvcBank.U0).Find(place));
        Assert.Null(new MemoryView(memory, TvcBank.U1).Find(place));
        Assert.Equal((ushort)0xe010, new MemoryView(memory, TvcBank.Ext).Find(new TvcAddress(0x2010, TvcBank.Ext)));
    }

    [Fact]
    public void The_hex_buffer_edits_ram_and_marks_what_the_program_changed()
    {
        using var session = new EmulatorSession();
        session.Core.ColdReset();
        session.Core.Memory.Load([0x34, 0x18, 0xfe], 0x4000); // INC (HL)
        session.Core.Cpu.Registers.PC = 0x4000;
        session.Core.Cpu.Registers.HL = 0x4100;
        var buffer = new MemoryViewBuffer(session, new MemoryView(session.Core.Memory, TvcBank.U1));

        Assert.True(buffer.WriteBytes(0x100, [0x10, 0x20]));
        Assert.Equal(0x20, session.Core.Memory.Read(0x4101));
        session.StepInto();
        buffer.Refresh();
        buffer.Refresh(); // looking twice does not clear the marks
        Assert.Equal(0x11, buffer.ReadByte(0x100));
        Assert.True(buffer.IsByteChanged(0x100));
        Assert.False(buffer.IsByteChanged(0x101));

        Assert.True(buffer.Undo());
        Assert.Equal(0, session.Core.Memory.Read(0x4101));
        Assert.True(buffer.Redo());
        Assert.Equal(0x20, session.Core.Memory.Read(0x4101));
        Assert.False(new MemoryViewBuffer(session, new MemoryView(session.Core.Memory, TvcBank.Sys)).WriteByte(0, 1));
    }

    [Fact]
    public void The_call_stack_shows_calls_and_skips_pushed_numbers()
    {
        var core = new PortableTvcCore();
        core.ColdReset();
        core.Memory.Load([0xcd, 0x10, 0x40, 0x00], 0x4000);          // 4000 CALL 4010
        core.Memory.Load([0xc5, 0xdc, 0x20, 0x40], 0x4010);          // 4010 PUSH BC, CALL C,4020
        core.Memory.Load([0x00], 0x4020);
        Z80State(core, pc: 0x4000, sp: 0x5000);
        core.Cpu.Registers.BC = 0x1234;
        core.Cpu.Registers.F = 1;

        core.StepInstruction();
        core.StepInstruction();
        core.StepInstruction();

        Assert.Equal(0x4020, core.Cpu.Registers.PC);
        Assert.Equal(
            [new CallStackEntry(0x4ffa, 0x4014, 0x4011, 0x4020), new CallStackEntry(0x4ffe, 0x4003, 0x4000, 0x4010)],
            CallStack.Read(core).Take(2));
    }

    private static void Z80State(PortableTvcCore core, ushort pc, ushort sp)
    {
        core.Cpu.Registers.PC = pc;
        core.Cpu.Registers.SP = sp;
    }

    private static byte[] Read(MemoryView view) =>
        Enumerable.Range(view.BaseAddress, view.Length).Select(address => view.Peek((ushort)address)).ToArray();
}
