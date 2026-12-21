using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using Xunit;

namespace YATE.Tests;

public sealed class MemoryPictureTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Video_memory_looks_like_the_screen(int mode)
    {
        using var session = new EmulatorSession();
        PortableTvcCore core = session.Core;
        FillVideoMemory(core);
        core.Ports.Write(0x06, (byte)mode);
        for (int i = 0; i < 4; i++)
        {
            core.Ports.Write((ushort)(0x60 + i), (byte)(new[] { 0x00, 0x41, 0x14, 0x55 }[i]));
        }

        core.Ports.Write(0x70, 12);
        core.Ports.Write(0x71, 0x01); // four times 256 bytes further
        int[] screen = core.Video.RenderStill().Int32Pixels.ToArray();
        var view = new MemoryView(core.Memory, TvcBank.Vid0);
        MemoryPicture picture = MemoryPicture.Take(core, view, (ushort)(view.BaseAddress + core.Video.StartOffset));

        Assert.Equal((512, 256, mode), (picture.Width, picture.Lines, picture.Mode));
        Assert.Equal(0x400, core.Video.StartOffset);
        int first = FindPicture(screen, picture);
        for (int line = 0; line < 240; line++)
        {
            Assert.True(
                screen.AsSpan(first + line * PortableTvcVideo.Width, 512).SequenceEqual(picture.Pixels.AsSpan(line * 512, 512)),
                $"line {line}");
        }
    }

    [Fact]
    public void Other_pages_widths_and_colours()
    {
        using var session = new EmulatorSession();
        PortableTvcCore core = session.Core;
        core.Memory.HardwareVersion = PortableTvcHardwareVersion.Tvc64kPlus;
        core.Memory.Poke(new TvcAddress(0x3fff, TvcBank.Vid2), 0x80);
        core.Memory.Poke(new TvcAddress(0, TvcBank.Vid2), 0x03);
        var view = new MemoryView(core.Memory, TvcBank.Vid2);

        MemoryPicture picture = MemoryPicture.Take(core, view, 0xbfff, 2, 10, mode: 0, inGrey: true);
        Assert.Equal((16, 10), (picture.Width, picture.Lines));
        Assert.Equal((0xbfff, 0x8000), (picture.GetAddress(0), picture.GetAddress(1))); // goes on at the start
        Assert.Equal("#.............##", string.Concat(picture.Pixels[..16].Select(pixel => pixel == -1 ? '#' : '.')));
        Assert.Equal(0x03, picture.GetByte(1));

        Assert.Equal(1024, MemoryPicture.Take(core, new MemoryView(core.Memory), 0, 1).Lines);
        Assert.Equal(6, MemoryPicture.Take(core, new MemoryView(core.Memory, TvcBank.Vid0), 0x8000, 128, 6).Lines);
        Assert.False(picture.LooksLike(MemoryPicture.Take(core, view, 0xbfff, 2, 10, mode: 1, inGrey: true)));
    }

    private static void FillVideoMemory(PortableTvcCore core)
    {
        var random = new Random(1);
        for (int i = 0; i < 0x4000; i++)
        {
            core.Memory.Poke(new TvcAddress((ushort)i, TvcBank.Vid0), (byte)random.Next(256));
        }
    }

    private static int FindPicture(int[] screen, MemoryPicture picture)
    {
        int first = screen.AsSpan().IndexOf(picture.Pixels.AsSpan(0, 512));
        Assert.True(first >= 0, "The screen does not show the first line.");

        return first;
    }
}
