using System.Runtime.InteropServices;
using Xunit;
using YATE.Core.Emulation;
using YATE.Core.Emulation.States;
using YATE.Expansion.SID;
using YATE.Expansion.TwoDfx;

namespace YATE.Tests;

public class TwoDfxTests
{
    // Where the picture of the TVC starts, in the coordinates of the card and in the frame of the emulator.
    private const int PaperX = 126;
    private const int PaperY = 49;

    private const int Black = unchecked((int)0xff000000);
    private const int White = unchecked((int)0xffffffff);
    private const int Red = unchecked((int)0xffff0000);
    private const int DarkBlue = unchecked((int)0xff000080);

    private readonly TvcTestMachine _machine = new();
    private readonly (int X, int Y) _paper;

    public TwoDfxTests()
    {
        _machine.Core.Expansions.SetInstalledExpansions([new TwoDfxExpansion(2)]);
        _machine.BootToPrompt();
        _paper = FindPaper();
    }

    [Fact]
    public void The_card_sleeps_until_the_engine_is_started()
    {
        Assert.Equal(0xff, Status);
        Send(0x67, 0, High(PaperX, PaperY, 100, 50), Low(PaperX), PaperY, 100, 50);
        _machine.RunFrames(3);

        Send(0x50, 1);
        Assert.Equal(0xbf, Status);
        _machine.RunFrames(3);
        Assert.Empty(FindInRow(0, White)); // what came too early is lost
    }

    [Fact]
    public void Its_picture_is_exactly_over_that_of_the_TVC()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Send(0x61, 0, 0x30); // red
        Send(0x67, 1, High(PaperX, PaperY, 1, 1), Low(PaperX), PaperY, 1, 1);
        Send(0x67, 2, High(PaperX + 511, PaperY + 239, 1, 1), Low(PaperX + 511), Low(PaperY + 239), 1, 1);
        Send(0x67, 3, High(PaperX - 20, PaperY + 100, 10, 1), Low(PaperX - 20), PaperY + 100, 10, 1); // under the border
        Send(0x7f, 4);
        _machine.RunFrames(3);

        int[] picture = GetPicture();
        int first = _paper.Y * PortableTvcVideo.Width + _paper.X;
        Assert.Equal(
            [first, first + 239 * PortableTvcVideo.Width + 511],
            Enumerable.Range(0, picture.Length).Where(i => picture[i] == Red));
    }

    [Fact]
    public void With_fewer_colours_it_has_all_its_pixels_and_otherwise_every_second_one()
    {
        Send(0x50, 1);
        Send(0x67, 0, High(PaperX + 101, PaperY, 1, 1), Low(PaperX + 101), PaperY, 1, 1);
        Send(0x67, 1, High(PaperX + 200, PaperY, 1, 1), Low(PaperX + 200), Low(PaperY), 1, 1);
        Send(0x7f, 2);
        SetGraphicsMode(0);
        _machine.RunFrames(3);
        Assert.Equal([101, 200], FindInRow(0, White));

        SetGraphicsMode(2);
        _machine.RunFrames(3);
        Assert.Equal([200, 201], FindInRow(0, White));
    }

    [Fact]
    public void The_transparent_colour_and_the_forced_mode()
    {
        SetGraphicsMode(0);
        Send(0x48); // blue
        Send(0x50, 1);
        Send(0x48);
        Send(0x61, 0, 0x80);
        Send(0x67, 1, High(PaperX, PaperY, 512, 240), Low(PaperX), PaperY, Low(512), 240);
        Send(0x61, 2, 0x30);
        Send(0x67, 3, High(PaperX, PaperY, 2, 1), Low(PaperX), PaperY, 2, 1);
        Send(0x7f, 4);
        _machine.RunFrames(3);
        Assert.Equal([0, 1], FindInRow(0, Red));
        Assert.Empty(FindInRow(0, DarkBlue));

        Send(0x50, 0xff);
        _machine.RunFrames(2);
        Assert.Equal(510, FindInRow(0, DarkBlue).Length);

        Send(0x50, 0);
        _machine.RunFrames(2);
        Assert.Empty(FindInRow(0, Red));
    }

    [Theory]
    [InlineData(0x80, 0x2f, 0x2f)]
    [InlineData(0x81, 0b10_00_01_00, 0x28)] // left I, right R
    [InlineData(0x82, 0b10_00_01_00, 0x21)]
    [InlineData(0x82, 0b01_10_00_11, 0x9c)] // left G and B, right I and B
    public void Pictures_are_converted(byte command, byte value, byte expected)
    {
        Assert.Equal(expected, TwoDfxChip.ConvertPixels(value, command - 0x80));
    }

    [Fact]
    public void A_bitmap_is_uploaded_and_drawn_whole_cut_and_stretched()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Upload(0x012345, 0x21, 0x43, 0x65, 0x87); // 4 x 2 pixels
        Send(0x5c, 7, 0x45, 0x23, 0x01, 0, 4, 2);
        Send(0x71, 0, High(PaperX, PaperY, 0, 0), Low(PaperX), PaperY, 7);
        Send(0x77, 1, High(1, 1, 2, 1), 1, 1, 2, 1, High(PaperX + 10, PaperY, 0, 0), Low(PaperX + 10), PaperY, 7);
        Send(0x78, 2, High(0, 0, 4, 2), 0, 0, 4, 2, High(PaperX + 20, PaperY, 8, 4), Low(PaperX + 20), PaperY, 8, 4, 7);
        Send(0x7f, 3);
        _machine.RunFrames(3);

        Assert.Equal([1, 2, 3, 4], ReadColours(0, 0, 4));
        Assert.Equal([5, 6, 7, 8], ReadColours(0, 1, 4));
        Assert.Equal([6, 7], ReadColours(10, 0, 2));
        Assert.Equal([1, 1, 2, 2, 3, 3, 4, 4], ReadColours(20, 1, 8));
        Assert.Equal([5, 5, 6, 6, 7, 7, 8, 8], ReadColours(20, 2, 8));
    }

    [Fact]
    public void Sprites_are_flipped_doubled_and_collide_a_frame_later()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Upload(0x000100, 0x21, 0x43);
        WriteSprite(0, PaperX, PaperY, 0x100, 0x00);
        WriteSprite(1, PaperX + 20, PaperY, 0x100, 0xe0); // doubled both ways, left and right exchanged
        _machine.RunFrames(3);
        Assert.Equal([1, 2, 3, 4], ReadColours(0, 0, 4));
        Assert.Equal([4, 4, 3, 3, 2, 2, 1, 1], ReadColours(20, 1, 8));
        Assert.Equal(0xbf, Status);

        WriteSprite(1, PaperX + 3, PaperY, 0x100, 0x00);
        _machine.RunFrames(3);
        Assert.Equal(0x3f, Status);

        WriteSprite(1, PaperX + 5, PaperY, 0x100, 0x00);
        _machine.RunFrames(3);
        Assert.Equal(0xbf, Status);
    }

    [Fact]
    public void Text_patterns_and_tiles()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Upload(0x1000 + 'A' * 8, 0x81, 0x18);          // the first rows of a letter of 8 x 8
        Upload(0x2000, (byte)'A', (byte)'A', 0x80);
        Upload(0x3000 + 64, 0x21, 0x43, 0x65, 0x87, 0x21, 0x43, 0x65, 0x87); // the first row of pattern 1
        Upload(0x4000, 0, 0, 0, 1);                      // a map of 2 x 2 tiles
        Send(0x5b, 3, 0x00, 0x10, 0x00, 0x00);
        Send(0x5d, 4, 0x00, 0x30, 0x00);
        Send(0x5e, 5, 0x00, 0x30, 0x00);
        Send(0x5f, 6, 0x00, 0x40, 0x00, 1, 1, 5);
        Send(0x61, 0, 0x90);
        Send(0x70, 1, High(PaperX, PaperY, 0, 0), Low(PaperX), PaperY, 3, 0x00, 0x20, 0x00);
        Send(0x72, 2, High(PaperX + 40, PaperY, 18, 1), Low(PaperX + 40), PaperY, 18, 1, 4, 1);
        Send(0x73, 3, 6 << 3 | PaperX + 80 >> 8 << 1, Low(PaperX + 80), PaperY, 0, 0, 9, 9);
        Send(0x7f, 4);
        _machine.RunFrames(3);

        Assert.Equal([0, 7, 8, 15], FindInRow(0, 9).Where(x => x < 40));
        Assert.Equal([1, 2, 3, 4, 5, 6, 7, 8, 1, 2, 3, 4, 5, 6, 7, 8, 1, 2], ReadColours(40, 0, 18));
        Assert.Equal([1, 2, 3, 4], ReadColours(80 + 16, 8, 4));
    }

    [Fact]
    public void Shapes_are_drawn_filled_and_cut()
    {
        var raster = new TwoDfxRaster(64, 32);
        raster.Clear(0);
        raster.DrawEllipse(30, 15, 20, 10, 1, 5, null, false);
        Assert.Equal(5, raster.GetRow(15)[10] & 15);
        Assert.Equal(5, raster.GetRow(5)[30] & 15);
        Assert.Equal(0, raster.GetRow(15)[30]);

        raster.Flood(30, 15, 6);
        Assert.Equal(6, raster.GetRow(15)[30] & 15);
        Assert.Equal(0, raster.GetRow(0)[0]);

        raster.Clip(8, 8, 15, 15);
        raster.FillTriangle(-500, -500, 1000, -500, 30, 2000, 7);
        Assert.Equal(64, Count(raster, 7));

        raster.Clear(0);
        raster.DrawArc(30, 15, 20, 10, 0, 64, 1, 3, true); // the quarter at the top right
        Assert.NotEqual(0, raster.GetRow(12)[35]);
        Assert.Equal(0, raster.GetRow(12)[25]);
        Assert.Equal(0, raster.GetRow(18)[35]);

        raster.Clear(0);
        raster.DrawLine(-1000, 10, 1000, 10, 4);
        Assert.Equal(64, Count(raster, 4));

        raster.DrawRoundRectangle(0, 0, 20, 20, 8, 4, 1, 9, 2, false);
        Assert.Equal(0, raster.GetRow(0)[0]);
        Assert.Equal(9, raster.GetRow(0)[10] & 15);
        Assert.Equal(2, raster.GetRow(9)[10] & 15);
    }

    [Fact]
    public void Lists_can_be_skipped_moved_and_drawn_in_front_of_the_sprites()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Upload(0x000100, 0x21, 0x43);
        WriteSprite(0, PaperX, PaperY, 0x100, 0x00);
        Send(0x67, 0, High(PaperX, PaperY, 4, 1), Low(PaperX), PaperY, 4, 1); // behind
        Send(0x6f, 1, 1);
        Send(0x7f, 2); // never seen
        Send(0x6e, 3, 0xf6, 2);
        Send(0x67, 4, High(PaperX + 20, PaperY, 1, 1), Low(PaperX + 20), PaperY, 1, 1);
        Send(0x7f, 5);
        Send(0xe2, 0, High(PaperX + 1, PaperY, 0, 0), Low(PaperX + 1), PaperY); // in front
        Send(0xff, 1);
        _machine.RunFrames(3);

        Assert.Equal([1, 15, 3, 4], ReadColours(0, 0, 4));
        Assert.Equal([10], FindInRow(2, White).Where(x => x < 100));
    }

    [Fact]
    public void A_mesh_is_drawn_in_perspective_without_its_back()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Upload(0x5000,
        [
            .. Words(-100, 100, 0), .. Words(100, 100, 0), .. Words(100, -100, 0), .. Words(-100, -100, 0),
            0, 1, 2, 0x03, 0, 2, 3, 0x03
        ]);
        Send(0x86, 9, 0x00, 0x50, 0x00, 3, 2, 0);
        Send(0x7b, 0, 9, [.. Words(0, 0, 1000), 0, 0, 0, 0]);
        Send(0x7f, 1);
        _machine.RunFrames(3);

        // 365 / 1000 * 100 and 300 / 1000 * 100 around the middle at 382, 168
        Assert.Equal(74, FindInRow(168 - PaperY, Red).Length);
        Assert.Equal(382 - 36 - PaperX, FindInRow(168 - PaperY, Red)[0]);
        Assert.NotEmpty(FindInRow(168 - PaperY - 30, Red));
        Assert.Empty(FindInRow(168 - PaperY - 32, Red));

        Send(0x7b, 0, 9, [.. Words(0, 0, 1000), 0, 0, 0x08, 0]); // turned round
        _machine.RunFrames(3);
        Assert.Empty(FindInRow(168 - PaperY, Red));
    }

    [Fact]
    public void Packed_data_is_unpacked()
    {
        var bits = new Zx1Writer();
        bits.WriteLength(3);
        bits.WriteBytes(1, 2, 3);
        bits.WriteBit(true); // a new distance: 3 back, 7 bytes
        bits.WriteBytes(128 - 3 << 1);
        bits.WriteLength(6);
        bits.WriteBit(false); // literals
        bits.WriteLength(1);
        bits.WriteBytes(9);
        bits.WriteBit(false); // the same distance again
        bits.WriteLength(2);
        bits.WriteBit(true);
        bits.WriteBytes(1, 255);
        byte[] memory = new byte[256];
        bits.ToArray().CopyTo(memory, 20);

        Assert.Equal([1, 2, 3, 1, 2, 3, 1, 2, 3, 1, 9, 3, 1], Zx1.Unpack(memory, 20, value => value));
        Assert.Null(Zx1.Unpack(Enumerable.Repeat((byte)0xff, 256).ToArray(), 0, value => value));
    }

    [Fact]
    public void A_raster_interrupt_comes_at_its_line_and_stays_until_it_is_cleared()
    {
        PortableTvcCore core = _machine.Core;
        Send(0x50, 1);
        Send(0x55, 0, PaperY + 100);
        ulong before = core.Interrupt.TotalRequests;
        while ((Status & 4) != 0)
        {
            core.StepInstruction();
        }

        int line = core.Video.RasterLine;
        Assert.True(core.Interrupt.IsInterruptActive());
        Assert.Equal(0, core.Ports.Read(0x59) & 4);
        Assert.True(core.Interrupt.TotalRequests > before);

        Send(0x58);
        Assert.Equal(0xbf, Status);
        Assert.NotEqual(0, core.Ports.Read(0x59) & 4);
        Assert.Equal(100, line);
    }

    [Fact]
    public void A_reset_puts_the_card_to_sleep_and_its_own_reset_does_not()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Send(0x67, 0, High(PaperX, PaperY, 512, 1), Low(PaperX), PaperY, 0, 1);
        _machine.RunFrames(3);
        Assert.Equal(512, FindInRow(0, White).Length);

        Send(0x8f);
        _machine.RunFrames(2);
        Assert.Empty(FindInRow(0, White));
        Assert.Equal(0xbf, Status);

        _machine.Core.Reset();
        Assert.Equal(0xff, Status);
    }

    [Fact]
    public void The_picture_and_a_command_that_is_not_complete_come_back()
    {
        SetGraphicsMode(0);
        Send(0x50, 1);
        Send(0x67, 0, High(PaperX, PaperY, 512, 1), Low(PaperX), PaperY, 0, 1);
        _machine.RunFrames(3);
        _machine.Core.Ports.Write(0xf8, 0x67);
        _machine.Core.Ports.Write(0xf9, 0);
        var archive = StateArchive.ForSaving();
        _machine.Core.SyncState(archive);
        int[] picture = GetPicture();

        _machine.Core.Ports.Write(0xf8, 0x8f);
        _machine.RunFrames(3);
        Assert.NotEqual(picture, GetPicture());

        _machine.Core.SyncState(StateArchive.ForLoading(archive.ToArray()));
        Assert.Equal(512, FindInRow(0, White).Length);
        foreach (byte value in new byte[] { High(PaperX, PaperY, 2, 1), Low(PaperX), PaperY, 2, 1 })
        {
            _machine.Core.Ports.Write(0xf9, value);
        }

        _machine.RunFrames(3);
        Assert.Equal([0, 1], FindInRow(0, White).Where(x => x < 100));
    }

    [Fact]
    public void It_takes_two_ports_from_the_SID_card_and_leaves_with_them()
    {
        _machine.Core.Expansions.SetInstalledExpansions([new SidCardExpansion(), new TwoDfxExpansion(2)]);
        _machine.Core.ColdReset();
        Send(0x50, 1);
        Assert.Equal(0xbf, Status);
        _machine.Core.Ports.Write(0xe5, 0x42);
        Assert.Equal(0x42, _machine.Core.Ports.Read(0xe5));

        _machine.Core.Expansions.SetInstalledExpansions([new SidCardExpansion()]);
        _machine.Core.Ports.Write(0xf8, 0x0f);
        Assert.Equal(0x0f, Status);
    }

    private byte Status => _machine.Core.Ports.Read(0xf8);

    private void Send(byte command, params byte[] data)
    {
        _machine.Core.Ports.Write(0xf8, command);
        foreach (byte value in data)
        {
            _machine.Core.Ports.Write(0xf9, value);
        }
    }

    private void Send(byte command, byte first, byte second, byte[] others) => Send(command, [first, second, .. others]);

    private void Upload(int address, params byte[] data) =>
        Send(0x80, [(byte)address, (byte)(address >> 8), (byte)(address >> 16), (byte)data.Length, (byte)(data.Length >> 8), .. data]);

    /// <summary>4 x 1 pixels that can collide.</summary>
    private void WriteSprite(byte number, int x, int y, int address, byte flags) =>
        Send(number, (byte)(0xc0 | High(x, y, 4, 1)), Low(x), Low(y), (byte)address, (byte)(address >> 8), 0, flags, 4, 1);

    private static byte High(int x, int y, int w, int h) => (byte)(x >> 8 << 4 | y >> 8 << 3 | w >> 8 << 1 | h >> 8);

    private static byte Low(int value) => (byte)value;

    private static byte[] Words(params short[] values) => MemoryMarshal.AsBytes<short>(values).ToArray();

    private void SetGraphicsMode(byte mode) => _machine.Core.Ports.Write(0x06, mode);

    private int[] GetPicture() => _machine.Core.Video.GetCompletedFrame().Int32Pixels.ToArray();

    /// <summary>The first line and column of the picture in the frame of the emulator.</summary>
    private (int X, int Y) FindPaper()
    {
        _machine.Core.Ports.Write(0x00, 0x00); // black border
        byte[] palette = [.. Enumerable.Range(0, 4).Select(i => _machine.Core.Ports.GetLastWrittenValue((ushort)(0x60 + i)))];
        for (ushort port = 0x60; port < 0x64; port++)
        {
            _machine.Core.Ports.Write(port, 0x55); // everything else white
        }

        _machine.RunFrames(2);
        int first = Array.FindIndex(GetPicture(), pixel => pixel != Black && pixel != 0);
        for (int i = 0; i < 4; i++)
        {
            _machine.Core.Ports.Write((ushort)(0x60 + i), palette[i]);
        }

        _machine.RunFrames(2);

        return (first % PortableTvcVideo.Width, first / PortableTvcVideo.Width);
    }

    private int[] GetRow(int line)
    {
        return GetPicture().AsSpan((_paper.Y + line) * PortableTvcVideo.Width + _paper.X, 512).ToArray();
    }

    private int[] FindInRow(int line, int colour)
    {
        int[] row = GetRow(line);
        int wanted = colour is >= 0 and < 16 ? Colours[colour] : colour;

        return [.. Enumerable.Range(0, row.Length).Where(x => row[x] == wanted)];
    }

    private int[] ReadColours(int x, int line, int count) =>
        [.. GetRow(line).Skip(x).Take(count).Select(pixel => Array.LastIndexOf(Colours, pixel))];

    private static int Count(TwoDfxRaster raster, int colour) =>
        Enumerable.Range(0, raster.Height).Sum(y => raster.GetRow(y).ToArray().Count(pixel => (pixel & 15) == colour));

    /// <summary>Bit 0 is intensity, then red, green and blue.</summary>
    private static readonly int[] Colours = [.. Enumerable.Range(0, 16).Select(i =>
    {
        int level = (i & 1) != 0 ? 0xff : 0x80;
        return Black | ((i & 2) != 0 ? level << 16 : 0) | ((i & 4) != 0 ? level << 8 : 0) | ((i & 8) != 0 ? level : 0);
    })];

    private sealed class Zx1Writer
    {
        private readonly List<byte> _data = [];
        private int _bitByte;
        private int _mask;

        public void WriteBit(bool bit)
        {
            if (_mask == 0)
            {
                _bitByte = _data.Count;
                _data.Add(0);
                _mask = 0x80;
            }

            _data[_bitByte] |= (byte)(bit ? _mask : 0);
            _mask >>= 1;
        }

        public void WriteLength(int value)
        {
            for (int i = 30 - System.Numerics.BitOperations.LeadingZeroCount((uint)value); i >= 0; i--)
            {
                WriteBit(true);
                WriteBit((value >> i & 1) != 0);
            }

            WriteBit(false);
        }

        public void WriteBytes(params byte[] values) => _data.AddRange(values);

        public byte[] ToArray() => [.. _data];
    }
}
