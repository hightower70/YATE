using System.Text;

namespace YATE.Expansion.MultiCart;

/// <summary>A program for a new image: a CAS file or a cartridge (a ROM that starts with MOPS).</summary>
public sealed record MultiCartProgram(string Name, byte[] Bytes, bool IsCas)
{
    public static MultiCartProgram FromFile(string path) =>
        new(Path.GetFileNameWithoutExtension(path), File.ReadAllBytes(path),
            string.Equals(Path.GetExtension(path), ".cas", StringComparison.OrdinalIgnoreCase));
}

/// <summary>A program in an image's directory.</summary>
public sealed record MultiCartEntry(MultiCartEntryType Type, int Bank, int Block, int Blocks, string Name);

public enum MultiCartEntryType : byte
{
    Basic = 1,
    Cart = 2,
    Cas = 3,
    Bin = 4,
    Dat = 5
}

/// <summary>
/// Builds a 1 MB image of both flash chips with the menu firmware 2.1.14 and programs, laid out as the author's ROM builder
/// (MC21RM) does and the firmware reads it; the layout is the one FreeTVC describes (GPL-3).
/// </summary>
/// <remarks>
/// Bank 0 holds the firmware, the block allocation map at F000h (one bit for each 256-byte block, set when used) and the
/// directory at F200h: entries of 20 bytes (type, bank, first block, size in blocks, 16 characters). A cartridge takes a
/// whole 16 KB bank. A CAS file's program goes into a chain of blocks: the next block's bank and block, then 254 bytes;
/// the last block has FFh and the number of bytes in it.
/// </remarks>
public static class MultiCartImageBuilder
{
    public const int ImageSize = 2 * PortableSst39Sf040.FlashSize;

    public static readonly IReadOnlyList<(string Code, string Name)> Languages = [("en", "English"), ("hu", "Magyar"), ("es", "Español")];

    private const int BankSize = 0x4000;
    private const int BlockSize = 0x100;
    private const int BlockData = 254;
    private const int BlockCount = ImageSize / BlockSize;
    private const int BlocksPerBank = BankSize / BlockSize;
    private const int EntrySize = 20;
    private const int NameLength = 16;
    private const int FirmwareCopy = 0x3000; // MC21RM copies three 4 KB blocks of it

    // The TVC's codes for Hungarian letters: 80h-88h capitals, 90h-98h small ones
    private const string Accents = "ÁÉÍÓÖŐÚÜŰáéíóöőúüű";

    /// <param name="language">en, hu or es.</param>
    public static byte[] LoadFirmware(string language)
    {
        string name = $"YATE.Expansion.MultiCart.Resources.multicart_v2.1.14{language}.bin";
        using Stream stream = typeof(MultiCartImageBuilder).Assembly.GetManifestResourceStream(name)
            ?? throw new ArgumentException($"There is no firmware in the language {language}.", nameof(language));
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);

        return bytes.ToArray();
    }

    /// <exception cref="InvalidDataException">A program is not a CAS file or a cartridge, or it does not fit.</exception>
    public static byte[] Build(byte[] firmware, IReadOnlyList<MultiCartProgram> programs)
    {
        int map = MapOffset(firmware);
        byte[] image = new byte[ImageSize]; // MC21RM starts from zeroes; the firmware erases a sector before writing it
        firmware.AsSpan(0, FirmwareCopy).CopyTo(image);
        int firstEntry = map + 0x200;
        firmware.AsSpan(firstEntry, EntrySize).CopyTo(image.AsSpan(firstEntry)); // "EXIT to BASIC"
        image[firstEntry] = (byte)MultiCartEntryType.Basic;

        bool[] used = new bool[BlockCount];
        Array.Fill(used, true, 0, BlocksPerBank); // the firmware's bank

        int entry = firstEntry + EntrySize;
        foreach (MultiCartProgram program in programs)
        {
            if (entry + EntrySize > BankSize)
            {
                throw new InvalidDataException($"{program.Name}: the directory is full.");
            }

            Span<byte> fields = image.AsSpan(entry, EntrySize);
            if (program.Bytes.AsSpan().StartsWith("MOPS"u8))
            {
                AddCartridge(program, image, used, fields);
            }
            else if (program.IsCas)
            {
                AddCas(program, image, used, fields);
            }
            else
            {
                throw new InvalidDataException($"{program.Name}: neither a CAS file nor a cartridge that starts with MOPS.");
            }

            ToTvcName(program.Name).CopyTo(fields[4..]);
            entry += EntrySize;
        }

        for (int i = 0; i < used.Length; i++)
        {
            if (used[i])
            {
                image[map + i / 8] |= (byte)(1 << (i % 8));
            }
        }

        return image;
    }

    /// <summary>The programs of an image, after "EXIT to BASIC".</summary>
    public static IReadOnlyList<MultiCartEntry> ReadDirectory(byte[] image)
    {
        var entries = new List<MultiCartEntry>();
        for (int at = MapOffset(image) + 0x200 + EntrySize; at + EntrySize <= BankSize && image[at] != 0; at += EntrySize)
        {
            entries.Add(new MultiCartEntry((MultiCartEntryType)image[at], image[at + 1], image[at + 2], image[at + 3],
                FromTvcName(image.AsSpan(at + 4, NameLength))));
        }

        return entries;
    }

    private static int MapOffset(byte[] firmware)
    {
        if (firmware.Length < 10 || !firmware.AsSpan().StartsWith("MOPS"u8) || firmware[4] != 0x18 || firmware[6] < 0x21)
        {
            throw new InvalidDataException("This is not a MultiCart firmware 2.1 or later.");
        }

        int map = (firmware[8] | firmware[9] << 8) - 0xc000;
        if (map < FirmwareCopy || map + 0x200 + 2 * EntrySize > Math.Min(BankSize, firmware.Length))
        {
            throw new InvalidDataException("The firmware's directory is not where it can be.");
        }

        return map;
    }

    // The first bank whose blocks are all free, chip 0 first
    private static void AddCartridge(MultiCartProgram program, byte[] image, bool[] used, Span<byte> fields)
    {
        int size = Math.Min(program.Bytes.Length, BankSize);
        int blocks = (size + BlockSize - 1) / BlockSize;
        for (int bank = 0; bank < BlockCount / BlocksPerBank; bank++)
        {
            Span<bool> bankBlocks = used.AsSpan(bank * BlocksPerBank, blocks);
            if (!bankBlocks.Contains(true))
            {
                bankBlocks.Fill(true);
                program.Bytes.AsSpan(0, size).CopyTo(image.AsSpan(bank * BankSize));
                fields[0] = (byte)MultiCartEntryType.Cart;
                fields[1] = (byte)bank;
                fields[3] = (byte)blocks;

                return;
            }
        }

        throw new InvalidDataException($"{program.Name}: there is no free 16 KB bank for it.");
    }

    // The program after the CAS file's header, as long as the header says, or else the rest of the file as BIN
    private static void AddCas(MultiCartProgram program, byte[] image, bool[] used, Span<byte> fields)
    {
        byte[] bytes = program.Bytes;
        if (bytes.Length <= 0x90)
        {
            throw new InvalidDataException($"{program.Name}: too short for a CAS file.");
        }

        int length = bytes[0x82] | bytes[0x83] << 8;
        bool isBin = length == 0 || bytes.Length < length;
        int count = Math.Min(isBin ? bytes.Length : length, bytes.Length - 0x90);
        int blocks = (count + BlockData - 1) / BlockData;
        if (count == 0)
        {
            throw new InvalidDataException($"{program.Name}: there is no program in the CAS file.");
        }

        if (blocks > 255 || blocks > used.Count(isUsed => !isUsed))
        {
            throw new InvalidDataException($"{program.Name}: it does not fit.");
        }

        int previous = -1;
        for (int done = 0; done < count;)
        {
            int block = Array.IndexOf(used, false);
            used[block] = true;
            byte bank = (byte)(block / BlocksPerBank), inBank = (byte)(block % BlocksPerBank);
            if (previous < 0)
            {
                fields[1] = bank;
                fields[2] = inBank;
            }
            else
            {
                image[previous * BlockSize] = bank;
                image[previous * BlockSize + 1] = inBank;
            }

            int n = Math.Min(BlockData, count - done);
            bytes.AsSpan(0x90 + done, n).CopyTo(image.AsSpan(block * BlockSize + 2));
            done += n;
            previous = block;
        }

        image[previous * BlockSize] = 0xff;
        image[previous * BlockSize + 1] = (byte)((count - 1) % BlockData + 1);
        fields[0] = (byte)(isBin ? MultiCartEntryType.Bin : MultiCartEntryType.Cas);
        fields[3] = (byte)blocks;
    }

    private static byte[] ToTvcName(string name)
    {
        byte[] tvc = Enumerable.Repeat((byte)' ', NameLength).ToArray();
        int n = 0;
        foreach (Rune rune in name.EnumerateRunes())
        {
            if (n == NameLength)
            {
                break;
            }

            int accent = Accents.IndexOf(rune.ToString(), StringComparison.Ordinal);
            tvc[n++] = rune.Value is >= 0x20 and < 0x7f ? (byte)rune.Value
                : accent >= 0 ? (byte)(accent < 9 ? 0x80 + accent : 0x90 + accent - 9)
                : (byte)'?';
        }

        return tvc;
    }

    private static string FromTvcName(ReadOnlySpan<byte> tvc)
    {
        var name = new StringBuilder();
        foreach (byte c in tvc)
        {
            name.Append(c switch
            {
                >= 0x80 and <= 0x88 => Accents[c - 0x80],
                >= 0x90 and <= 0x98 => Accents[9 + c - 0x90],
                >= 0x20 and < 0x7f => (char)c,
                _ => '?'
            });
        }

        return name.ToString().TrimEnd(' ');
    }
}
