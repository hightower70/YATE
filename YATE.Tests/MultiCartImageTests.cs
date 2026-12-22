using YATE.Automation;
using YATE.Core.Emulation.Files;
using YATE.Expansion.MultiCart;
using Xunit;

namespace YATE.Tests;

/// <summary>New MultiCart images, and a 1 MB image that holds both flash chips.</summary>
public sealed class MultiCartImageTests : IDisposable
{
    private const int Chip = 512 * 1024;
    private const int Bank = 0x4000;
    private const int Map = 0x3000; // F000h in bank 0
    private const int Directory = Map + 0x200 + 20; // after "EXIT to BASIC"

    private readonly FolderFiles _files = new();

    public void Dispose() => _files.Dispose();

    [Theory]
    [InlineData("en", 0x7c275018u)]
    [InlineData("hu", 0x50b96903u)]
    [InlineData("es", 0xffb77d45u)]
    public void The_firmware_is_built_in(string language, uint crc)
    {
        byte[] firmware = MultiCartImageBuilder.LoadFirmware(language);

        Assert.Equal(12940, firmware.Length);
        Assert.Equal(crc, Crc32(firmware));
    }

    [Fact]
    public void Programs_go_into_the_directory_the_map_and_their_blocks()
    {
        byte[] cas = Cas("10 PRINT 6*7\n");
        byte[] cart = [.. "MOPS"u8, .. Enumerable.Repeat((byte)0x42, 0x1000 - 4)];
        byte[] image = Build(new MultiCartProgram("Árvíztűrő tükörfúrógép", cas, true), new MultiCartProgram("Cart", cart, false));

        Assert.Equal(MultiCartImageBuilder.ImageSize, image.Length);
        Assert.Equal(MultiCartImageBuilder.LoadFirmware("en")[..0x3000], image[..0x3000]);
        Assert.Equal(1, image[Map + 0x200]); // EXIT to BASIC

        int payload = cas.Length - 0x90;
        Assert.Equal(
            [new MultiCartEntry(MultiCartEntryType.Cas, 1, 0, 1, "Árvíztűrő tükörf"), new MultiCartEntry(MultiCartEntryType.Cart, 2, 0, 16, "Cart")],
            MultiCartImageBuilder.ReadDirectory(image));
        Assert.Equal([0xff, (byte)payload, .. cas[0x90..]], image[Bank..(Bank + 2 + payload)]);
        Assert.Equal(cart, image[(2 * Bank)..(2 * Bank + cart.Length)]);

        // Bank 0's 64 blocks, the CAS file's one block, the cartridge's 16
        Assert.Equal(Enumerable.Repeat((byte)0xff, 8), image[Map..(Map + 8)]);
        Assert.Equal([0x01, 0, 0, 0, 0, 0, 0, 0, 0xff, 0xff, 0], image[(Map + 8)..(Map + 19)]);
    }

    [Fact]
    public void A_long_program_takes_a_chain_of_blocks()
    {
        string text = string.Concat(Enumerable.Range(1, 60).Select(line => $"{line * 10} PRINT \"LINE {line}\"\n"));
        byte[] cas = Cas(text);
        int payload = cas.Length - 0x90;
        byte[] image = Build(new MultiCartProgram("Long", cas, true));

        MultiCartEntry entry = Assert.Single(MultiCartImageBuilder.ReadDirectory(image));
        Assert.Equal((payload + 253) / 254, entry.Blocks);
        var read = new List<byte>();
        int at = Bank;
        while (image[at] != 0xff)
        {
            read.AddRange(image[(at + 2)..(at + 256)]);
            at = image[at] * Bank + image[at + 1] * 256;
        }

        read.AddRange(image[(at + 2)..(at + 2 + image[at + 1])]);
        Assert.Equal(cas[0x90..], read);
    }

    [Fact]
    public void What_is_neither_a_CAS_file_nor_a_cartridge_is_refused()
    {
        Assert.Contains("neither", Assert.Throws<InvalidDataException>(() => Build(new MultiCartProgram("Picture", new byte[300], false))).Message);
        Assert.Contains("too short", Assert.Throws<InvalidDataException>(() => Build(new MultiCartProgram("Tiny", new byte[0x90], true))).Message);
        byte[] cart = [.. "MOPS"u8, .. new byte[Bank - 4]];
        Assert.Contains("no free 16 KB bank",
            Assert.Throws<InvalidDataException>(() => Build([.. Enumerable.Range(0, 64).Select(i => new MultiCartProgram($"C{i}", cart, false))])).Message);
    }

    [Fact]
    public void The_menu_lists_the_programs()
    {
        File.WriteAllBytes(_files["multicart.bin"], Build(new MultiCartProgram("Hello", Cas("10 PRINT 6*7\n"), true)));
        using var machine = new TvcMachine();
        machine.Core.Expansions.SetInstalledExpansions([new MultiCartExpansion(_files["multicart.bin"], "", 1, false, _files)]);
        machine.Session.ColdReset();
        machine.Session.RunFrames(250);

        string screen = string.Join('\n', machine.ReadTextScreen());
        Assert.Contains("EXIT to BASIC", screen);
        Assert.Contains("Hello", screen);
        machine.Core.Expansions.SetInstalledExpansions([]);
    }

    [Fact]
    public void One_file_of_1_MB_holds_both_chips()
    {
        byte[] image = [.. Enumerable.Range(0, 2 * Chip).Select(i => (byte)(i / Bank * 7 + i))];
        File.WriteAllBytes(_files["both.bin"], image);
        var card = new MultiCartExpansion(_files["both.bin"], "", 0, true, _files);

        Assert.Equal(image[0x10], card.PeekPage(0, 0x10));
        Assert.Equal(image[Chip + 3 * Bank + 0x123], card.PeekPage(32 + 3, 0x123));

        var core = new YATE.Core.Emulation.PortableTvcCore();
        core.Expansions.SetInstalledExpansions([card]);
        core.Ports.Write(0x02, 0x30); // the cartridge at C000h
        const byte SecondChip = 0x20;
        Program(SecondChip | 1, 0xd555, 0xaa);
        Program(SecondChip | 0, 0xeaaa, 0x55);
        Program(SecondChip | 1, 0xd555, 0xa0);
        Program(SecondChip | 2, 0xc010, 0x00);
        core.Expansions.SetInstalledExpansions([]);

        image[Chip + 2 * Bank + 0x10] = 0;
        Assert.Equal(image, File.ReadAllBytes(_files["both.bin"]));

        void Program(int page, ushort address, byte value)
        {
            core.Memory.Write(0xc000, (byte)page);
            core.Memory.Write(address, value);
        }
    }

    private static uint Crc32(byte[] data)
    {
        uint crc = 0xffffffff;
        foreach (byte b in data)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0 ? crc >> 1 ^ 0xedb88320 : crc >> 1;
            }
        }

        return ~crc;
    }

    private static byte[] Build(params MultiCartProgram[] programs) =>
        MultiCartImageBuilder.Build(MultiCartImageBuilder.LoadFirmware("en"), programs);

    private static byte[] Cas(string text)
    {
        PortableProgramStorage program = PortableTvcBasicProgram.Tokenize(text);

        return PortableTvcCasWriter.Wrap(program.Data[..program.Length], autoStart: false);
    }
}
