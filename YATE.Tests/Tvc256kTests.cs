using System.Buffers.Binary;
using System.Text;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Files;
using YATE.Expansion.TVC256k;
using Xunit;

namespace YATE.Tests;

/// <summary>The TVC256k++ card behaves like its firmware v0.25, also where programs do something wrong.</summary>
public sealed class Tvc256kTests : IDisposable
{
    private const byte Transparent = 8;
    private const byte ParameterPage = 6;
    private const byte InvalidParameter = 19;
    private const byte Denied = 7;

    private readonly FolderFiles _files = new();
    private readonly PortableTvcCore _core = new();
    private readonly Tvc256kExpansion _card;

    public Tvc256kTests()
    {
        _card = CreateCard(Tvc256kUsbMode.Drive, 0x10);
        _core.Expansions.SetInstalledExpansions([_card]);
        _core.Ports.Write(0x02, 0xb0);
        _core.Ports.Write(0x22, 1); // one register after the other
        Set(0xb0, ParameterPage);
    }

    public void Dispose()
    {
        _core.Expansions.SetInstalledExpansions([]);
        _files.Dispose();
    }

    // --- Sound ---

    [Fact]
    public void The_third_voice_is_read_as_it_is_at_that_moment()
    {
        Set(0xef, 0x40); // 1 kHz
        Set(0xf4, 0xf0);
        Set(0xf2, 0x21); // sawtooth
        var waves = new HashSet<byte>();
        ulong start = _core.TotalTStates;
        while (_core.TotalTStates - start < 3000) // one period, much shorter than a frame
        {
            _core.StepInstruction();
            waves.Add(Get(0xfb));
        }

        Assert.True(waves.Count > 10, $"{waves.Count} values");
    }

    // --- Files ---

    [Theory]
    [InlineData(0x03, "NEW important")] // read and write
    [InlineData(0x02, "NEW important")]
    [InlineData(0x12, "NEW important")]
    [InlineData(0x32, "old importantNEW")]
    [InlineData(0x0a, "NEW")]
    public void An_existing_file_is_only_emptied_on_request(byte mode, string expected)
    {
        File.WriteAllText(_files["NOTE.TXT"], "old important");

        byte[] handle = Open("NOTE.TXT", mode);
        Assert.Equal(0, Call(0x84, [.. handle, 3, 0, .. "NEW"u8]));
        Assert.Equal(0, Call(0x82, handle));

        Assert.Equal(expected, File.ReadAllText(_files["NOTE.TXT"]));
    }

    [Theory]
    [InlineData("NOTE.TXT", 0x06, 1, 8)] // must be new
    [InlineData("MISSING.TXT", 0x02, 1, 4)]
    [InlineData("MISSING.TXT", 0x01, 0, 4)]
    [InlineData("NOTE.TXT", 0x41, 1, InvalidParameter)]
    [InlineData("OTHER.TXT", 0x0a, 0, InvalidParameter)] // the type is missing
    [InlineData("NOFOLDER/A.TXT", 0x0a, 1, 5)]
    [InlineData("BAD.CAS", 0x01, 0, 21)]
    [InlineData("EMPTY.CAS", 0x01, 0, 22)]
    public void Opening_a_file_fails_with_the_error_of_the_card(string name, byte mode, byte type, byte expected)
    {
        File.WriteAllText(_files["NOTE.TXT"], "text");
        File.WriteAllText(_files["BAD.CAS"], "not a cas file");
        File.WriteAllBytes(_files["EMPTY.CAS"], [1, .. new byte[127]]);

        Assert.Equal(expected, Call(0x81, [mode, type, .. Name(name)]));
        Assert.Equal("text", File.ReadAllText(_files["NOTE.TXT"]));
        Assert.Equal(3, _files.Contents.Count);
    }

    [Fact]
    public void A_program_file_gets_a_header_with_its_length()
    {
        byte[] handle = Open("GAME", 0x0a);
        Assert.Equal("GAME.cas", Encoding.ASCII.GetString(Read(0x8009, 8)));
        byte[] data = [.. Enumerable.Range(0, 300).Select(i => (byte)i)];
        Call(0x84, [.. handle, 300 & 0xff, 300 >> 8, .. data]);
        Call(0x82, handle);

        byte[] file = File.ReadAllBytes(_files["GAME.cas"]);
        Assert.Equal([1, 0, 428 / 128, 0, 428 % 128], file[..5]);
        Assert.Equal(data, file[128..]);

        handle = Open("GAME", 0x32); // appending leaves the header alone
        Call(0x84, [.. handle, 1, 0, 0x55]);
        Call(0x82, handle);
        Assert.Equal([.. file, 0x55], File.ReadAllBytes(_files["GAME.cas"]));

        Open("GAME", 0x01);
        Assert.Equal(301u, BinaryPrimitives.ReadUInt32LittleEndian(Read(0x8004, 4)));
    }

    [Fact]
    public void Reads_and_writes_have_the_limits_of_the_card()
    {
        File.WriteAllBytes(_files["BIG.DAT"], new byte[5000]);
        byte[] reader = Open("BIG.DAT", 0x01);
        byte[] writer = Open("OUT.DAT", 0x0a);

        Assert.Equal(0, Call(0x83, [.. reader, 1534 & 0xff, 1534 >> 8]));
        Assert.Equal(1534, BinaryPrimitives.ReadUInt16LittleEndian(Read(0x8004, 2)));
        Assert.Equal(InvalidParameter, Call(0x83, [.. reader, 1535 & 0xff, 1535 >> 8]));
        Assert.Equal(InvalidParameter, Call(0x83, [.. reader, 0, 0]));
        Assert.Equal(0, Call(0x84, [.. writer, 1786 & 0xff, 1786 >> 8]));
        Assert.Equal(InvalidParameter, Call(0x84, [.. writer, 1787 & 0xff, 1787 >> 8]));
        Assert.Equal(Denied, Call(0x84, [.. reader, 1, 0, 1]));
        Assert.Equal(Denied, Call(0x83, [.. writer, 1, 0]));

        Assert.Equal(0, Call(0x8a, [.. reader, 0xff, 0xff, 0, 0])); // stops at the end
        Assert.Equal(0, Call(0x83, [.. reader, 10, 0]));
        Assert.Equal([0, 0], Read(0x8004, 2));
        Assert.Equal(20, Call(0x83, [99, 0, 0, 0, 1, 0]));
    }

    [Fact]
    public void Files_go_straight_to_and_from_the_slow_memory()
    {
        byte[] data = [.. Enumerable.Range(1, 200).Select(i => (byte)i)];
        File.WriteAllBytes(_files["IN.DAT"], data);
        byte[] reader = Open("IN.DAT", 0x01);
        Assert.Equal(0, Call(0x89, [.. reader, 200, 0, 0, 0x00, 0x40, 0x80])); // page 1 of the slow memory
        Assert.Equal([200, 0, 0], Read(0x8004, 3));

        Set(0xb4, 1);
        Assert.Equal(data, Read(0xc000, 200));

        byte[] writer = Open("OUT.DAT", 0x0a);
        Assert.Equal(0, Call(0x88, [.. writer, 100, 0, 0, 0x64, 0x40, 0x80]));
        Assert.Equal(InvalidParameter, Call(0x88, [.. writer, 2, 0, 0, 0xff, 0xff, 0xff]));
        Assert.Equal(InvalidParameter, Call(0x88, [.. writer, 2, 0, 0, 0xff, 0xff, 0x03]));
        Call(0x82, writer);
        Assert.Equal(data[100..], File.ReadAllBytes(_files["OUT.DAT"]));
    }

    [Fact]
    public void Four_files_can_be_open()
    {
        File.WriteAllText(_files["A.TXT"], "text");
        for (int i = 0; i < 4; i++)
        {
            Open("A.TXT", 0x01);
        }

        Assert.Equal(18, Call(0x81, [1, 0, .. Name("A.TXT")]));
        Assert.Equal(0, Call(0x82, new byte[4])); // closes all
        Open("A.TXT", 0x01);
    }

    [Fact]
    public void Nothing_is_deleted_or_replaced_by_mistake()
    {
        Directory.CreateDirectory(_files["GAMES"]);
        File.WriteAllText(_files["GAMES/A.TXT"], "a");
        File.WriteAllText(_files["B.TXT"], "b");

        Assert.Equal(Denied, Call(0x8e, Name("GAMES")));
        Assert.Equal(8, Call(0x8f, [.. Name("B.TXT"), .. Name("GAMES/A.TXT")]));
        Assert.Equal(2, _files.Contents.Count);

        Assert.Equal(0, Call(0x8e, Name("GAMES/A.TXT")));
        Assert.Equal(0, Call(0x8e, Name("GAMES")));
        Assert.False(Directory.Exists(_files["GAMES"]));
    }

    [Fact]
    public void The_drive_in_the_slow_memory_takes_only_its_part()
    {
        Assert.Equal(0, Call(35, [1, 2, 3, 4]));
        Assert.Equal([0, 0, 0, 4], Read(0x8000, 4));
        Assert.Equal(0, Get(0xc8));

        Assert.Equal(0, Call(34, [128, 0]));
        Call(35, [0, 0, 0, 0]);
        Assert.Equal([0, 0, 8], Read(0x8000, 3));
        Assert.Equal(1, Get(0xc8));

        Assert.Equal(0, Call(34, [0, 8]));
        Call(35, [0, 0, 0, 0]);
        Assert.Equal([0xff, 0xff, 0xff], Read(0x8000, 3));

        Assert.Equal(255, Call(34, [1, 8]));
        Call(34, [1, 0]);
        Assert.Equal(0, Call(36, []));
        Assert.Equal(0, Get(0xc8));
        Set(0xc5, 9);
        Assert.Equal(3, Get(0xc5));
    }

    [Fact]
    public void A_directory_is_copied_to_the_slow_memory()
    {
        Directory.CreateDirectory(_files["GAMES"]);
        File.WriteAllText(_files["GAMES/ONE.TXT"], "one");
        File.WriteAllText(_files["GAMES/TWO.TXT"], "two");

        Assert.Equal(133, Call(15, [.. Name("NOTHING"), 0]));
        Set(0xa0, 3);
        Assert.Equal(0, Call(15, [.. Name("GAMES"), 1])); // showing the progress
        Assert.Equal(2, Get8000());
        Assert.Equal(3, Get(0xa0));
        Assert.Equal(1, Get(0xc5));
        Call(35, [0, 0, 0, 0]);
        Assert.Equal([0, 0, 8], Read(0x8000, 3)); // 512 KB
        byte[] handle = Open("TWO.TXT", 0x01);
        Call(0x83, [.. handle, 3, 0]);
        Assert.Equal("two"u8, Read(0x8006, 3));
        Assert.Equal(130, Call(15, [0, 0]));

        Set(0xb0, 0);
        Assert.Equal([3, 0x81, 0x83, 0x88, 0x89, 0x8e, 0x87], Read(0x8400, 7)); // "Caching" in the codes of the screen
    }

    [Fact]
    public void Changes_on_a_disk_image_survive_switching_the_machine_off()
    {
        File.WriteAllBytes(_files["DISK.DSK"], FolderFiles.CreateDisk());
        Assert.Equal(0, Get(0xca));
        Assert.Equal(0, Call(0x92, Name("DISK.DSK")));
        Assert.Equal(3, Call(0x92, Name("DISK.DSK"))); // one at a time
        Assert.Equal(1, Get(0xca));
        Set(0xc5, 3);
        byte[] handle = Open("A.DAT", 0x0a);
        Call(0x84, [.. handle, 3, 0, .. "abc"u8]); // and not closed

        _core.ColdReset();

        DiskImageFileEntry file = Assert.Single(PortableFat12DiskFileSystem.Read(File.ReadAllBytes(_files["DISK.DSK"])).Files);
        Assert.Equal("A.DAT", file.FileName);
        Assert.Equal(3, file.Size);
        Assert.Equal(0, Get(0xca));
    }

    // --- Functions ---

    [Fact]
    public void Unknown_functions_and_missing_parameters_fail()
    {
        Assert.Equal(0xff, Call(99, []));
        Set(0x80, 0);
        Set(0xb0, 0xff);
        Assert.Equal(0xff, Execute(22));
        Set(0xc6, 1);
        Assert.Equal(0xff, Get(0xc2));
    }

    [Fact]
    public void A_chain_knows_the_size_of_every_function()
    {
        Assert.Equal(0, Chain(
        [
            22, 1,
            20, 0, 0, 3, 0, 0x91, 1, 0xee, 0xee, 0xee, 0xee, // unpacks the data below
            37, 0x40, 5, 0x40, 6, 3, 0,
            38, .. new byte[13],
            39, .. new byte[7],
            40, 0, 0, 0,
            41, 0, 0, 3, 0, 0, 3, 1, 0, 1, 0, 1, 0, 0, 0,
            22, 6
        ], 8));
        Assert.Equal(0, Call(21, []));
        Assert.Equal(6, Get8000());

        Assert.Equal(0x82, Chain([22, 1, 99, 22, 6], 3)); // the second function is unknown
        Assert.Equal(2, Chain([22, 1, 24, 0, 250, 22, 6], 3)); // it fails: there is no line 250
        Assert.Equal(1, Get8000());
    }

    [Fact]
    public void Memory_can_be_moved_up_to_its_end()
    {
        Assert.Equal(0, Call(12, [0, 0, 2, 0, 0, 3, 0, 0, 1]));
        Assert.NotEqual(0, Call(12, [1, 0, 3, 0, 0, 2, 0, 0, 1]));
        Assert.Equal(0, Call(11, [7, 0, 0, 0, 0x20, 0, 0x20]));

        Set(0xb4, 3); // in the page of the slow memory that is at C000h
        Write(0xc100, [0x77, 0x78]);
        Assert.Equal(0, Call(11, [17, 0, 2, 0, 1, 2, 0]));
        Assert.Equal([0x77, 0x78], Read(0xc200, 2));
    }

    [Fact]
    public void Blocks_can_be_gathered_and_spread()
    {
        Set(0xb1, 7);
        Write(0xc000, [1, 2, 9, 9, 3, 4, 9, 9, 5, 6]);

        // To 1C100h without gaps, from 1C000h every fourth byte, three times two bytes.
        Assert.Equal(0, Call(41, [0x00, 0xc1, 1, 0x00, 0xc0, 1, 2, 0, 3, 0, 2, 0, 4, 0]));
        Assert.Equal([1, 2, 3, 4, 5, 6, 0], Read(0xc100, 7));
        Assert.Equal(1, Call(41, [0x00, 0xc1, 1, 0x00, 0xc0, 1, 2, 0, 3, 0, 0, 0, 0, 0]));

        // Overlapping, two bytes up.
        Assert.Equal(0, Call(18, [0x02, 0xc1, 1, 0x00, 0xc1, 1, 2, 0, 3, 0, 2, 0]));
        Assert.Equal([1, 2, 1, 2, 3, 4, 5, 6], Read(0xc100, 8));
    }

    [Fact]
    public void Lines_and_boxes_end_at_the_edge_of_the_picture()
    {
        StartDrawing();
        Assert.Equal(0, Call(25, [250, 0, 10, 0, 0x04, 1, 10, 0]));
        Assert.Equal(5, Dot(255, 10));
        Assert.Equal(Transparent, Dot(2, 10));

        Assert.Equal(0, Call(27, [0xfb, 0xff, 30, 0, 10, 5])); // from -5, 10 wide
        Assert.Equal(5, Dot(0, 30));
        Assert.Equal(5, Dot(5, 34));
        Assert.Equal(Transparent, Dot(6, 30));
        Assert.Equal(Transparent, Dot(0, 35));
        Assert.Equal(Transparent, Dot(254, 30));

        Assert.Equal(0, Call(26, [250, 0, 50, 0, 20, 5]));
        Assert.Equal(5, Dot(255, 50));
        Assert.Equal(5, Dot(255, 55));
        Assert.Equal(Transparent, Dot(255, 52));
        Assert.Equal(Transparent, Dot(5, 50));

        Set(0xa9, 100); // the picture gets smaller
        Assert.Equal(1, Call(23, [0, 100]));
        Call(25, [0, 0, 90, 0, 0, 0, 110, 0]);
        Set(0xb0, 2 + (100 * 128 / 0x4000));
        Assert.Equal(0x58, _core.Memory.Read(0x8000 + (99 * 128)));
        Assert.Equal(0x88, _core.Memory.Read(0x8000 + (100 * 128)));
    }

    [Fact]
    public void Two_colours_make_a_chequered_pattern()
    {
        StartDrawing();
        Assert.Equal(0, Call(39, [10, 0, 20, 0, 6, 4, 0x12]));
        Assert.Equal(5, Dot(10, 20)); // the outline
        Assert.Equal(5, Dot(16, 24));
        Assert.Equal(1, Dot(12, 22));
        Assert.Equal(2, Dot(13, 22));
        Assert.Equal(2, Dot(12, 23));
        Assert.Equal(1, Dot(13, 23));

        // A triangle is only visible from one side.
        byte[] corners = [50, 0, 50, 0, 50, 0, 90, 0, 90, 0, 90, 0];
        Assert.Equal(0, Call(38, [50, 0, 50, 0, 90, 0, 90, 0, 50, 0, 90, 0, 0x12]));
        Assert.Equal(Transparent, Dot(52, 80));
        Call(22, [Transparent]); // no outline
        Assert.Equal(0, Call(38, [.. corners, 0x12]));
        Assert.Equal(1, Dot(52, 80));
        Assert.Equal(2, Dot(52, 81));
        Assert.Equal(Transparent, Dot(80, 60));

        Assert.Equal(0, Call(26, [100, 0, 100, 0, 10, 10]));
        Call(22, [5]);
        Assert.Equal(0, Call(26, [100, 0, 100, 0, 10, 10]));
        Assert.Equal(0, Call(40, [105, 105, 0x34]));
        Assert.Equal(3, Dot(104, 104));
        Assert.Equal(4, Dot(105, 104));
        Assert.Equal(4, Dot(104, 105));
        Assert.Equal(5, Dot(100, 104));
        Assert.Equal(Transparent, Dot(111, 104));
    }

    public static TheoryData<byte[], byte[]> Expressions => new()
    {
        { [0x40, 200, 0x40, 100, 1, 0], [0x40, 44] },
        { [0x40, 200, 0x41, 100, 0, 1, 0], [0x41, 300 & 0xff, 300 >> 8] },
        { [0x40, 3, 0x40, 5, 2, 7, 0], [0x40, 2] },
        { [0x42, 0x40, 0x42, 0x0f, 0, 0x41, 0xf9, 0xff, 4, 0], [0x42, .. Int32(1_000_000 / -7)] },
        { [0x88, 9, 0], [0x44, .. Float(10)] },
        { [0x82, 10, 0], [0x44, .. Float(1)] },
        { [0x81, 11, 13, 0], [0x42, .. Int32(-1)] },
        { [0x40, 7, 0x40, 2, 14, 4, 15, 0], [0x42, .. Int32(4)] },
        { [0x41, 0xff, 0xff, 0x40, 1, 5, 0], [0x41, 0xff, 0xff] }, // the card compares without the sign
        { [0x43, 0, 0, 0, 0x50, 0x12, 0xc1, 0], [0x44, .. Float(-12.5f)] }, // a number of BASIC
        { [0x45, 0x00, 0xc0, 0x01, 8, 0], [0x41, 144, 0] }, // a variable in the fast memory
        { [0x45, 0x00, 0x40, 0x80, 8, 0], [0x41, 25, 0] }, // and in the slow memory
    };

    [Theory]
    [MemberData(nameof(Expressions))]
    public void The_card_calculates(byte[] expression, byte[] expected)
    {
        Set(0xb1, 7);
        Write(0xc000, [0x41, 12, 0]);
        Set(0xb4, 1);
        Write(0xc000, [0x41, 5, 0]);
        Set(0xb4, 2); // puts page 1 back

        Assert.Equal(0, Call(37, expression));
        Assert.Equal(expected, Read(0x8000, expected.Length));
    }

    [Theory]
    [InlineData(1, new byte[] { 0x20, 0 })]
    [InlineData(2, new byte[] { 7, 0 })]
    [InlineData(3, new byte[] { 0x40, 1, 10, 0 })]
    [InlineData(5, new byte[] { 0x40, 1, 12, 0 })]
    [InlineData(6, new byte[] { 0x40, 1, 13, 0 })]
    [InlineData(7, new byte[] { 0x86, 14, 0 })]
    [InlineData(9, new byte[] { 0x40, 1, 1, 0 })]
    [InlineData(10, new byte[] { 0x40, 1, 0x40, 0, 4, 0 })]
    public void Impossible_calculations_fail(byte expected, byte[] expression) => Assert.Equal(expected, Call(37, expression));

    // --- Registers and picture ---

    [Fact]
    public void The_registers_are_those_of_the_firmware()
    {
        Assert.Equal((0, 25), (Get(0xc3), Get(0xc4)));
        Assert.Equal([24, 0, 36, 0, 48, 0], GetAll(0x00, 6)); // X
        Assert.Equal([21, 0, 21, 0], GetAll(0x20, 4));
        Assert.Equal((15, 0x40, 1, 1, 0), (Get(0x4f), Get(0x5f), Get(0x6f), Get(0x8f), Get(0x7f)));
        Assert.Equal(0, _core.Ports.Read(0x23));
        _core.Ports.Write(0x28, 0xc4);
        Assert.Equal(25, _core.Ports.Read(0x29)); // the ports are there twice

        foreach ((byte register, byte value, byte expected) in ((byte, byte, byte)[])
                 [(0xa0, 0xff, 3), (0xa1, 0xff, 0x7f), (0xa3, 0xff, 0x3f), (0xa5, 0xff, 0x87), (0x9e, 0xff, 7), (0xc7, 9, 1), (0xd5, 0x90, 0x10),
                  (0xa9, 239, 239), (0xa9, 1, 239), (0xdc, 0x5a, 0x5a), (0xd1, 5, 0), (0xcf, 5, 0)])
        {
            Set(register, value);
            Assert.Equal((register, expected), (register, Get(register)));
        }

        _core.Ports.Write(0x00, 0x08);
        Assert.Equal(4, Get(0xa7)); // red
        Set(0xa7, 1);
        Assert.Equal(1, Get(0xa7));
        _core.Ports.Write(0x00, 0x20);
        Assert.Equal(2, Get(0xa7));
    }

    [Theory]
    [InlineData(0x10, 16)]
    [InlineData(0x20, 32)]
    [InlineData(0x40, 64)]
    [InlineData(0x01, 1)]
    public void The_mouse_speed_is_a_multiplier(byte speed, byte expected)
    {
        var core = new PortableTvcCore();
        Tvc256kExpansion card = CreateCard(Tvc256kUsbMode.Mouse, speed);
        core.Expansions.SetInstalledExpansions([card]);

        card.OnDisplayMouseInput(new PortableTvcDisplayMouseInput { Kind = PortableTvcDisplayMouseEventKind.Move, DeltaX = 32 });
        core.Ports.Write(0x20, 0xd2);

        Assert.Equal(expected, core.Ports.Read(0x21));
    }

    [Fact]
    public void A_reset_keeps_the_data_of_programs()
    {
        Set(0xb1, 9);
        Set(0xa0, 3);
        Set(0xa1, 5);
        Set(0x70, 1);
        Set(0x00, 99);
        Write(0xc000, [0x5a]);
        Call(34, [1, 0]);
        Set(0xc5, 1);

        _core.Reset();
        Assert.Equal((9, 5, 99, 1, 1), (Get(0xb1), Get(0xa1), Get(0x00), Get(0xc8), Get(0xc5)));
        Assert.Equal((0, 0), (Get(0xa0), Get(0x70)));
        _core.Ports.Write(0x02, 0xb0);
        Assert.Equal(0x5a, _core.Memory.Read(0xc000));

        _core.ColdReset();
        Assert.Equal((5, 1, 24, 0, 0), (Get(0xb1), Get(0xa1), Get(0x00), Get(0xc8), Get(0xc5)));
        Set(0xb1, 9);
        _core.Ports.Write(0x02, 0xb0);
        Assert.Equal(0, _core.Memory.Read(0xc000));
    }

    [Fact]
    public void The_overlay_uses_the_registers_of_every_line()
    {
        using var picture = new Picture(_files);
        Array.Fill(picture.Memory.Ram, (byte)0x88);
        picture.Memory.Ram.AsSpan(0x8000, 256 * 240 / 2).Fill(0x11); // blue
        picture.Memory.Ram.AsSpan(0, 63).Fill(0xff);
        picture.Set(0xa0, 3);
        picture.Set(0x80, 0); // sprite 0: two colours, red, in front
        picture.Set(0x50, 0);
        picture.Set(0x40, 4);
        picture.Set(0x70, 1);

        picture.Draw(line =>
        {
            if (line == 40)
            {
                picture.Set(0x20, 21 + 60); // the same sprite once more
            }

            if (line == 100)
            {
                picture.Set(0xa5, 3);
                picture.Set(0xa7, 2);
            }

            if (line == 150)
            {
                picture.Set(0xa5, 0x80);
            }
        });

        Assert.Equal(Picture.Red, picture[0, 0]);
        Assert.Equal(Picture.Blue, picture[24, 0]);
        Assert.Equal(Picture.Blue, picture[0, 21]);
        Assert.Equal(Picture.Red, picture[23, 80]);
        Assert.Equal(0, picture[2, 100]); // scrolled right
        Assert.Equal(Picture.Blue, picture[3, 100]);
        Assert.Equal(Picture.Green, picture[7, 200]); // the border
        Assert.Equal(Picture.Blue, picture[8, 200]);
        Assert.Equal(Picture.Green, picture[248, 200]);
    }

    [Fact]
    public void Scrolling_down_and_a_smaller_picture_leave_lines_empty()
    {
        using var picture = new Picture(_files);
        picture.Memory.Ram.AsSpan(0x8000, 256 * 240 / 2).Fill(0x11);
        picture.Set(0xa0, 3);
        picture.Set(0xa6, 5);
        picture.Set(0xa9, 200);
        picture.Draw();
        Assert.Equal([0, Picture.Blue, Picture.Blue, 0], [picture[9, 4], picture[9, 5], picture[9, 199], picture[9, 200]]);

        picture.Set(0xa6, 0x80);
        picture.Set(0xa7, 4);
        picture.Draw();
        Assert.Equal(
            [Picture.Red, Picture.Red, Picture.Blue, Picture.Blue, Picture.Red, 0],
            [picture[9, 0], picture[9, 7], picture[9, 8], picture[9, 192], picture[9, 193], picture[9, 200]]);
    }

    [Fact]
    public void Collisions_are_reported_at_the_end_of_the_picture()
    {
        using var picture = new Picture(_files);
        Array.Clear(picture.Memory.Ram);
        picture.Memory.Ram.AsSpan(0, 63).Fill(0xff);
        for (byte i = 0; i < 3; i++)
        {
            picture.Set((byte)(0x80 + i), 0);
            picture.Set((byte)(0x50 + i), 0);
            picture.Set((byte)(0x70 + i), 1);
        }

        picture.Set(0x00, 24, 0, 40, 0, 200, 0); // 0 and 1 overlap
        picture.Set(0x9a, 2);
        picture.Draw();
        Assert.Equal(1, picture.Interrupts);
        Assert.Equal(3, picture.Get(0x96));
        Assert.Equal(0, picture.Get(0x98));

        picture.Set(0x02, 100);
        picture.Memory.Ram[0x8000 + (5 * 128) + (180 / 2)] = 0x40; // a red dot under sprite 2
        picture.Set(0xa0, 3);
        picture.Draw();
        Assert.Equal(0, picture.Get(0x96));
        Assert.Equal(4, picture.Get(0x98));
        Assert.Equal(1, picture.Interrupts);
    }

    private static byte[] Int32(int value) => BitConverter.GetBytes(value);
    private static byte[] Float(float value) => BitConverter.GetBytes(value);
    private static byte[] Name(string name) => [(byte)name.Length, .. Encoding.ASCII.GetBytes(name)];

    private Tvc256kExpansion CreateCard(Tvc256kUsbMode mode, byte mouseSpeed) =>
        new(1, new Tvc256kCardConfig { UsbFolder = _files.Folder, FlashFolder = "" }, _files, mode, mouseSpeed);

    private void StartDrawing()
    {
        Assert.Equal(0, Call(1, []));
        Assert.Equal(0, Call(22, [5]));
    }

    private byte Dot(byte x, byte y)
    {
        Assert.Equal(0, Call(23, [x, y]));

        return Get8000();
    }

    private byte[] Open(string name, byte mode)
    {
        Assert.Equal(0, Call(0x81, [mode, 1, .. Name(name)]));

        return Read(0x8000, 4);
    }

    private byte Call(byte function, byte[] parameters)
    {
        Write(0x8000, parameters);

        return Execute(function);
    }

    private byte Execute(byte function)
    {
        Set(0xc0, function);

        return Get(0xc2);
    }

    private byte Chain(byte[] functions, byte count)
    {
        Write(0x9100, [0x41, 0x80, 0x00, 0x40, 0]); // packed data: one byte and the end
        Write(0x8000, functions);
        Set(0xc6, count);

        return Get(0xc2);
    }

    private byte Get8000() => _core.Memory.Read(0x8000);

    private byte[] Read(int address, int length) => [.. Enumerable.Range(address, length).Select(i => _core.Memory.Read((ushort)i))];

    private void Write(int address, byte[] values)
    {
        foreach (byte value in values)
        {
            _core.Memory.Write((ushort)address++, value);
        }
    }

    private void Set(byte register, byte value)
    {
        _core.Ports.Write(0x20, register);
        _core.Ports.Write(0x21, value);
    }

    private byte Get(byte register) => GetAll(register, 1)[0];

    private byte[] GetAll(byte register, int count)
    {
        _core.Ports.Write(0x20, register);

        return [.. Enumerable.Range(0, count).Select(_ => _core.Ports.Read(0x21))];
    }

    /// <summary>The overlay of the card without a machine.</summary>
    private sealed class Picture : IDisposable
    {
        public const int Blue = unchecked((int)0xff000080);
        public const int Red = unchecked((int)0xff800000);
        public const int Green = unchecked((int)0xff008000);

        private readonly Tvc256kRegisterFile _registers = new();
        private readonly Tvc256kVideo _video;

        public Picture(FolderFiles files)
        {
            _video = new Tvc256kVideo(Memory, Tvc256kLogger.Create(files));
            _video.RegisterInto(_registers);
            _video.AttachInterrupt(isActive => Interrupts += isActive ? 1 : 0);
        }

        public Tvc256kMemory Memory { get; } = new();
        public int Interrupts { get; private set; }
        public int this[int x, int y] => _video.Pixels[(y * _video.Width) + x];

        public void Set(byte register, params byte[] values)
        {
            foreach (byte value in values)
            {
                _registers.PortWrite(0, register++);
                _registers.PortWrite(1, value);
            }
        }

        public byte Get(byte register)
        {
            _registers.PortWrite(0, register);

            return _registers.PortRead(1);
        }

        public void Draw(Action<int>? beforeLine = null)
        {
            for (int line = 0; line < _video.Height; line++)
            {
                beforeLine?.Invoke(line);
                _video.RenderScanline(line);
            }

            _video.Refresh();
        }

        public void Dispose() => _video.DetachInterrupt();
    }
}
