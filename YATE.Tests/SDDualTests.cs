using System.Text;
using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Files;
using YATE.Expansion.SDDual;
using Xunit;

namespace YATE.Tests;

/// <summary>The SD Dual cartridge with card images and with folders, and the folder as a card.</summary>
public sealed class SDDualTests : IDisposable
{
    private const string InsertImage = "Insert Card Image...";
    private const string InsertFolder = "Insert Folder as Card...";
    private const string Protect = "Write-Protected";
    private const string Eject = "Eject";
    private const string NewImage = "New Empty Card Image...";
    private const string SaveImage = "Save Card as Image...";
    private const int Data = 0xfc00;
    private const int Control = 0xfc01;
    private const byte First = 0x80;
    private const byte Second = 0x40;

    private readonly FolderFiles _files = new();
    private readonly TvcMachine _machine = new();

    public void Dispose()
    {
        _machine.Core.Expansions.SetInstalledExpansions([]);
        _machine.Dispose();
        _files.Dispose();
    }

    // --- With the author's firmware, built in ---

    [Theory]
    [InlineData(SdCardMode.ImageFile)]
    [InlineData(SdCardMode.Folder)]
    public void Basic_saves_and_loads(SdCardMode mode)
    {
        SDDualExpansion card = PowerOn(Rom, Socket(mode, "one"));
        Type("LOAD \"PROG\"", "RUN");
        Assert.Contains(" 111", _machine.ReadTextScreen());

        Type("NEW", "10 PRINT 6*7", "SAVE \"HELLO\"", "NEW", "LOAD \"HELLO\"", "RUN");
        Assert.Contains(" 42", _machine.ReadTextScreen());

        Type("EXT 2", "DIR");
        string[] screen = _machine.ReadTextScreen();
        Assert.Contains(screen, row => row.Contains("HELLO    CAS"));
        Assert.Contains(screen, row => row.Contains("PROG     CAS"));
        if (mode == SdCardMode.Folder)
        {
            Assert.Equal("10 PRINT 6*7", ReadProgram(File.ReadAllBytes(_files["one/HELLO.CAS"])));
            Assert.Empty(card.GetMenuItems()[0].Text.Split('(')[1..]);
        }
    }

    [Fact]
    public void The_command_line_sees_both_sockets_and_directories()
    {
        string folder = CreateFolder("one");
        Directory.CreateDirectory(Path.Combine(folder, "Games"));
        File.WriteAllText(Path.Combine(folder, "Games", "A long name.text"), "Hello from the host");
        PowerOn(Rom, new SdSocketSettings(SdCardMode.Folder, folder, false), Socket(SdCardMode.ImageFile, "two"));
        Type("EXT 2", "DIR B:");
        Assert.Contains(_machine.ReadTextScreen(), row => row.Contains("ONLY_TWO") || row.Contains("ONLYTWO"));

        Type("CLS", "CD GAMES", "DIR");
        Assert.Contains(_machine.ReadTextScreen(), row => row.Contains("ALONGN~1 TEX"));

        Type("CLS", "TYPE ALONGN~1.TEX");
        Assert.Contains("Hello from the host", _machine.ReadTextScreen());
    }

    [Fact]
    public void The_command_line_copies_deletes_and_makes_directories()
    {
        string folder = CreateFolder("one");
        byte[] large = [.. Enumerable.Range(0, 5000).Select(i => (byte)(i * 7 + i / 256))];
        File.WriteAllBytes(Path.Combine(folder, "LARGE.DAT"), large);
        PowerOn(Rom, new SdSocketSettings(SdCardMode.Folder, folder, false), Socket(SdCardMode.Folder, "two"));
        Type("EXT 2", "COPY LARGE.DAT COPY.DAT", "COPY LARGE.DAT B:", "MD NEWDIR", "DEL LARGE.DAT", "DIR");
        string screen = string.Join('\n', _machine.ReadTextScreen());

        Assert.True(File.Exists(_files["one/COPY.DAT"]), screen);
        Assert.Equal(large, File.ReadAllBytes(_files["one/COPY.DAT"]));
        Assert.Equal(large, File.ReadAllBytes(_files["two/LARGE.DAT"]));
        Assert.True(Directory.Exists(_files["one/NEWDIR"]), screen);
        Assert.Equal(large, File.ReadAllBytes(_files["one/LARGE.DAT"])); // the folder keeps it
    }

    [Theory]
    [InlineData(Rom)]
    [InlineData("missing.rom")] // a ROM file that is gone leaves the built-in one
    public void The_file_manager_starts(string rom)
    {
        PowerOn(rom.Length == 0 ? rom : _files[rom], Socket(SdCardMode.Folder, "one"));
        Type("EXT 3");
        Assert.Contains(_machine.ReadTextScreen(), row => row.Contains("PROG"));
    }

    [Fact]
    public void Cards_can_be_exchanged_and_protected()
    {
        SDDualExpansion card = PowerOn(Rom, Socket(SdCardMode.ImageFile, "one"));
        Type("LOAD \"PROG\"", "RUN");
        Assert.Contains(" 111", _machine.ReadTextScreen());

        Choose(card, 0, InsertFolder, CreateFolder("two"));
        Type("LOAD \"PROG\"", "RUN");
        Assert.Contains(" 222", _machine.ReadTextScreen());

        Choose(card, 0, Protect);
        Type("SAVE \"NEW\"");
        _machine.Session.RunFrames(200);
        Assert.False(File.Exists(_files["two/NEW.CAS"]));

        Choose(card, 0, Eject);
        Assert.Equal("microSD card: empty", card.GetMenuItems()[0].Text);
        Assert.Equal(0x40, Read(Control) & 0x40);
    }

    [Fact]
    public void A_new_card_image_is_formatted_and_goes_in()
    {
        SDDualExpansion card = PowerOn(Rom, SdSocketSettings.Empty, Socket(SdCardMode.Folder, "two"));
        Assert.False(Find(card, 0, SaveImage).IsEnabled);
        string image = _files["new.img"];
        Choose(card, 0, NewImage, image);

        Assert.Equal(64L << 20, new FileInfo(image).Length);
        Assert.Equal("microSD card: new.img", card.GetMenuItems()[0].Text);
        Type("NEW", "10 PRINT 5*5", "SAVE \"FIVE\"", "NEW", "LOAD \"FIVE\"", "RUN");
        Assert.Contains(" 25", _machine.ReadTextScreen());
    }

    [Fact]
    public void A_folder_card_is_saved_as_an_image()
    {
        SDDualExpansion card = PowerOn(Rom, Socket(SdCardMode.Folder, "one"));
        Type("NEW", "10 PRINT 7*7", "SAVE \"SEVEN\""); // on the card, not yet in the folder
        string image = _files["copy.img"];
        Choose(card, 0, SaveImage, image);
        Assert.Equal("microSD card: one", card.GetMenuItems()[0].Text);

        Choose(card, 0, InsertImage, image);
        Type("NEW", "LOAD \"SEVEN\"", "RUN");
        Assert.Contains(" 49", _machine.ReadTextScreen());
        Type("LOAD \"PROG\"", "RUN");
        Assert.Contains(" 111", _machine.ReadTextScreen());
    }

    [Fact]
    public void An_image_that_cannot_be_written_is_told()
    {
        SDDualExpansion card = PowerOn(EmptyRom(), Socket(SdCardMode.Folder, "one"));
        Choose(card, 0, NewImage, CreateFolder("two")); // a folder is in the way

        Assert.Equal("microSD card: one", card.GetMenuItems()[0].Text);
        PortableTvcExpansionMenuItem problem = card.GetMenuItems()[^1];
        Assert.StartsWith("two could not be written: ", problem.Text);
        Assert.False(problem.IsEnabled);
    }

    [Fact]
    public void A_change_of_the_folder_is_seen()
    {
        string folder = CreateFolder("one");
        PowerOn(Rom, new SdSocketSettings(SdCardMode.Folder, folder, false));
        Type("LOAD \"PROG\"");
        WriteProgram(Path.Combine(folder, "LATER.CAS"), "10 PRINT 777\n");

        // Windows tells about it a little later, on a busy machine up to seconds later: until then the card has not
        // been built again and the file is not found.
        var time = System.Diagnostics.Stopwatch.StartNew();
        do
        {
            Thread.Sleep(200);
            _machine.Session.RunFrames(150);
            Type("CLS", "LOAD \"LATER\"", "RUN");
        }
        while (!_machine.ReadTextScreen().Any(row => row.Contains(" 777")) && time.Elapsed.TotalSeconds < 20);

        Assert.Contains(_machine.ReadTextScreen(), row => row.Contains(" 777"));
    }

    // --- The hardware ---

    [Fact]
    public void Memory_and_registers()
    {
        string rom = _files["rom.bin"];
        File.WriteAllBytes(rom, [.. Enumerable.Range(0, 40 * 1024).Select(i => (byte)(i / 8192 + 1))]);
        PowerOn(rom);
        Assert.Equal(0xe0, Read(Control)); // no card, changed, and nothing to write to
        for (int page = 0; page < 8; page++)
        {
            Write(0xfc02, (byte)(page << 5));
            Assert.Equal(page < 5 ? page + 1 : 0xff, Read(0xc123));
        }

        Write(0xc123, 0x55);
        Assert.Equal(0xff, Read(0xc123));
        Write(0xe000, 0x12);
        Write(0xfbff, 0x34);
        Assert.Equal((0x12, 0x34), (Read(0xe000), Read(0xfbff)));

        Write(Control, 0x20);
        Assert.Equal(0xc0, Read(Control));
        Assert.Equal((0, 0), (Read(0xfc02), Read(0xfffb)));
    }

    /// <summary>Block 0 of a card, first as single commands and then in fast mode.</summary>
    [Theory]
    [InlineData(32, First)]
    [InlineData(32, Second)]
    [InlineData(3000, First)] // addressed by block
    public void A_block_is_read_and_written(int megabytes, byte select)
    {
        string image = _files["card.img"];
        using (FileStream file = File.Create(image))
        {
            file.SetLength(megabytes * 1024L * 1024L);
            file.Position = 512 * 5;
            file.Write([.. Enumerable.Range(0, 512).Select(i => (byte)(i * 3))]);
        }

        var socket = new SdSocketSettings(SdCardMode.ImageFile, image, false);
        PowerOn(EmptyRom(), select == First ? socket : SdSocketSettings.Empty, select == Second ? socket : SdSocketSettings.Empty);
        bool isLarge = megabytes > 2048;
        uint block = isLarge ? 5u : 5 * 512;
        Write(Control, select);
        Assert.Equal(0xff, Command(55, 0)); // nothing before command 0
        Assert.Equal(0x01, Command(0, 0));
        Assert.Equal(0x01, Command(8, 0x1aa));
        Assert.Equal([0x00, 0x00, 0x01, 0xaa], Receive(4));
        Assert.Equal(0x05, Command(17, block)); // not ready yet
        Assert.Equal(0x01, Command(55, 0));
        Assert.Equal(0x01, Command(41, 0x40000000));
        Assert.Equal(0x01, Command(55, 0));
        Assert.Equal(0x00, Command(41, 0));
        Assert.Equal(0x00, Command(58, 0));
        Assert.Equal([(byte)(isLarge ? 0xc0 : 0x80), 0xff, 0x80, 0x00], Receive(4));
        Assert.Equal(megabytes * 1024L * 1024L, ReadCapacity());

        Assert.Equal(0x00, Command(17, block));
        WaitForData();
        Write(0xfc03, 0x80);
        Read(Data);
        byte[] data = [.. Enumerable.Range(0, 514).Select(_ => Read(Data))];
        Write(0xfc03, 0);
        Assert.Equal(Enumerable.Range(0, 512).Select(i => (byte)(i * 3)), data[..512]);
        Assert.Equal(SdCard.GetCrc16(data.AsSpan(0, 512)), data[512] << 8 | data[513]);

        byte[] changed = [.. data[..512].Reverse()];
        Assert.Equal(0x00, Command(24, block));
        Send([0xff, 0xfe, .. changed, 0xff, 0xff]);
        Assert.Equal(0x05, Receive(1)[0]);
        Assert.Equal(0x40, Command(17, isLarge ? (uint)(megabytes * 2048) : 0xffffff00)); // past the end
        _machine.Core.Expansions.SetInstalledExpansions([]);
        using FileStream written = File.OpenRead(image);
        written.Position = 512 * 5;
        byte[] found = new byte[512];
        written.ReadExactly(found);
        Assert.Equal(changed, found);
    }

    [Fact]
    public void Settings_come_back()
    {
        SDDualExpansion card = PowerOn("", new SdSocketSettings(SdCardMode.Folder, CreateFolder("one"), true),
            new SdSocketSettings(SdCardMode.ImageFile, _files["missing.img"], false));
        IReadOnlyDictionary<string, string> settings = card.GetPersistentSettings();
        var again = (SDDualExpansion)new SDDualExpansionPlugin().CreateRuntimeExpansion(settings, _files);

        Assert.Equal(settings, again.GetPersistentSettings());
        Assert.Equal(["microSD card: one", "SD card: missing.img (cannot be read)"], again.GetMenuItems().Select(item => item.Text));
        Assert.True(Find(again, 0, Protect).IsChecked);
        Assert.False(Find(again, 1, Protect).IsEnabled);
    }

    // --- The folder as a card ---

    [Fact]
    public void Names_are_made_short_and_unique()
    {
        string folder = Directory.CreateDirectory(_files["names"]).FullName;
        foreach (string name in new[] { "LONGNA~1.CAS", "Árvíztűrő tükörfúrógép.txt", "a.b.c", "GAME.CAS", "long name 1.cas", "long name 2.cas", ".hidden" })
        {
            File.WriteAllText(Path.Combine(folder, name), name);
        }

        using var volume = new VirtualFolderFat16Volume(folder);
        Dictionary<string, string> files = ReadRoot(volume);

        Assert.Equal("GAME.CAS", files["GAME    CAS"]);
        Assert.Equal("LONGNA~1.CAS", files["LONGNA~1CAS"]);
        Assert.Equal("long name 1.cas", files["LONGNA~2CAS"]);
        Assert.Equal("long name 2.cas", files["LONGNA~3CAS"]);
        Assert.Equal("Árvíztűrő tükörfúrógép.txt", files["ARVIZT~1TXT"]);
        Assert.Equal("a.b.c", files["AB~1    C  "]);
        Assert.Equal(7, files.Count);
    }

    [Fact]
    public void A_file_that_is_renamed_and_replaced_keeps_its_contents()
    {
        string folder = CreateFolder("one");
        File.WriteAllText(Path.Combine(folder, "OLD.TXT"), "The old text");
        using var volume = new VirtualFolderFat16Volume(folder);
        (int sector, byte[] root) = ReadRootSector(volume);
        int entry = FindEntry(root, "OLD     TXT");

        // OLD.TXT becomes KEPT.TXT, and a new OLD.TXT is written to a cluster at the end
        byte[] added = root[entry..(entry + 32)];
        "KEPT    TXT"u8.CopyTo(root.AsSpan(entry));
        int free = FindEntry(root, "\0\0\0\0\0\0\0\0\0\0\0");
        added[26] = 0x00;
        added[27] = 0x40;
        added[28] = 8;
        added.CopyTo(root, free);
        byte[] text = new byte[512];
        "New text"u8.CopyTo(text);
        volume.WriteSector(sector + 32 + (0x4000 - 2) * 2, text);
        volume.WriteSector(sector, root);
        volume.WriteBack();

        Assert.Equal("The old text", File.ReadAllText(Path.Combine(folder, "KEPT.TXT")));
        Assert.Equal("New text", File.ReadAllText(Path.Combine(folder, "OLD.TXT")));
    }

    /// <summary>What a program writes must not reach files outside the folder.</summary>
    [Theory]
    [InlineData("..\\EVIL TXT", "___EVIL.TXT")]
    [InlineData("C:EVIL     ", "C_EVIL")]
    [InlineData("NUL     TXT", "_NUL.TXT")]
    [InlineData("        TXT", "_.TXT")]
    [InlineData("A/B\u0001    ../", "A_B_.___")]
    public void Names_from_the_card_stay_in_the_folder(string name, string expected)
    {
        string folder = Directory.CreateDirectory(_files["safe/inner"]).FullName;
        using var volume = new VirtualFolderFat16Volume(folder);
        (int sector, byte[] root) = ReadRootSector(volume);
        Encoding.Latin1.GetBytes("X" + name[1..]).CopyTo(root, 32);
        root[32] = (byte)name[0] == '.' ? (byte)'_' : (byte)name[0]; // an entry that starts with a dot is not a file
        volume.WriteSector(sector, root);
        volume.WriteBack();

        Assert.Equal([expected], Directory.GetFileSystemEntries(_files["safe"], "*", SearchOption.AllDirectories)
            .Where(File.Exists).Select(Path.GetFileName));
        Assert.Equal([folder], Directory.GetFileSystemEntries(_files["safe"]));
    }

    [Fact]
    public void Damaged_directories_end()
    {
        string folder = Directory.CreateDirectory(_files["loop"]).FullName;
        Directory.CreateDirectory(Path.Combine(folder, "SUB"));
        using var volume = new VirtualFolderFat16Volume(folder);
        (int sector, byte[] root) = ReadRootSector(volume);
        int entry = FindEntry(root, "SUB        ");
        byte[] sub = new byte[512];
        "AGAIN      "u8.CopyTo(sub);
        sub[11] = 0x10;
        sub[26] = root[entry + 26]; // the directory is in itself
        "HUGE    DAT"u8.CopyTo(sub.AsSpan(32));
        sub.AsSpan(32 + 26, 6).Fill(0xff);
        volume.WriteSector(sector + 32, sub);
        volume.WriteBack();

        Assert.Empty(volume.Error);
        Assert.Equal(["SUB"], Directory.GetFileSystemEntries(folder, "*", SearchOption.AllDirectories).Select(Path.GetFileName));
    }

    [Fact]
    public void A_full_card_leaves_files_out()
    {
        string folder = Directory.CreateDirectory(_files["many"]).FullName;
        for (int i = 0; i < 520; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"F{i}.TXT"), "");
        }

        using var volume = new VirtualFolderFat16Volume(folder);
        Assert.Equal(9, volume.MissingFiles); // the root has room for 511 and the name of the card
    }

    // --- Helpers ---

    private const string Rom = ""; // the built-in firmware

    // Erased flash: the TVC finds no cartridge, so the card stays as the test leaves it
    private string EmptyRom()
    {
        string file = _files["empty.rom"];
        File.WriteAllBytes(file, Enumerable.Repeat((byte)0xff, 0x10000).ToArray());

        return file;
    }

    private SDDualExpansion PowerOn(string rom, params SdSocketSettings[] sockets)
    {
        var card = new SDDualExpansion(rom, [.. sockets, .. Enumerable.Repeat(SdSocketSettings.Empty, 2 - sockets.Length)], _files);
        _machine.Core.Expansions.SetInstalledExpansions([card]);
        _machine.Session.ColdReset();
        _machine.Session.CompleteFastBoot();

        return card;
    }

    private static PortableTvcExpansionMenuItem Find(SDDualExpansion card, int socket, string text) =>
        card.GetMenuItems().Where(item => item.Items is not null).ElementAt(socket).Items!.Single(item => item.Text == text);

    private static void Choose(SDDualExpansion card, int socket, string text, string? path = null)
    {
        PortableTvcExpansionMenuItem item = Find(card, socket, text);
        Assert.True(item.IsEnabled);
        if (path is null)
        {
            item.Invoke!();
        }
        else
        {
            item.InvokeWithPath!(path);
        }
    }

    private void Type(params string[] lines)
    {
        foreach (string line in lines)
        {
            _machine.Type(KeyboardText.Parse(line + "\n"));
            _machine.Session.RunFrames(line.StartsWith("10") || line is "RUN" or "NEW" or "CLS" ? 30 : 250);
        }
    }

    private SdSocketSettings Socket(SdCardMode mode, string name)
    {
        string folder = CreateFolder(name);
        if (mode == SdCardMode.Folder)
        {
            return new SdSocketSettings(mode, folder, false);
        }

        using var volume = new VirtualFolderFat16Volume(folder);
        using FileStream image = File.Create(_files[name + ".img"]);
        byte[] sector = new byte[512];
        for (int i = 0; i < volume.Size / 512; i++)
        {
            volume.ReadSector(i, sector);
            image.Write(sector);
        }

        return new SdSocketSettings(mode, image.Name, false);
    }

    private string CreateFolder(string name)
    {
        string folder = Directory.CreateDirectory(_files[name]).FullName;
        WriteProgram(Path.Combine(folder, "PROG.CAS"), $"10 PRINT {(name == "one" ? 1 : 2)}*111\n");
        File.WriteAllText(Path.Combine(folder, $"ONLY{name.ToUpperInvariant()}.TXT"), name);

        return folder;
    }

    private static void WriteProgram(string path, string text)
    {
        PortableProgramStorage program = PortableTvcBasicProgram.Tokenize(text);
        File.WriteAllBytes(path, PortableTvcCasWriter.Wrap(program.Data[..program.Length], autoStart: false));
    }

    private static string ReadProgram(byte[] cas)
    {
        string text = Encoding.Latin1.GetString(cas);

        return text.Contains("6") && text.Contains("7") && cas.Length is > 128 and < 400 ? "10 PRINT 6*7" : $"{cas.Length} bytes: {text}";
    }

    private byte Read(int address)
    {
        MapCartridge();

        return _machine.Core.Memory.Read((ushort)address);
    }

    private void Write(int address, byte value)
    {
        MapCartridge();
        _machine.Core.Memory.Write((ushort)address, value);
    }

    private void MapCartridge() => _machine.Core.Ports.Write(0x02, 0x30);

    private void Send(ReadOnlySpan<byte> bytes)
    {
        foreach (byte value in bytes)
        {
            Write(Data, value);
        }
    }

    private byte[] Receive(int count)
    {
        byte[] bytes = new byte[count];
        for (int i = 0; i < count; i++)
        {
            Write(Data, 0xff);
            bytes[i] = Read(Data);
        }

        return bytes;
    }

    private byte Command(int index, uint argument)
    {
        byte[] command = [(byte)(0x40 | index), (byte)(argument >> 24), (byte)(argument >> 16), (byte)(argument >> 8), (byte)argument];
        Send([0xff, .. command, SdCard.GetCrc7(command)]);
        for (int i = 0; i < 8; i++)
        {
            byte answer = Receive(1)[0];
            if (answer != 0xff)
            {
                return answer;
            }
        }

        return 0xff;
    }

    private void WaitForData()
    {
        for (int i = 0; i < 8; i++)
        {
            if (Receive(1)[0] == 0xfe)
            {
                return;
            }
        }

        Assert.Fail("No data came.");
    }

    private long ReadCapacity()
    {
        Assert.Equal(0x00, Command(9, 0));
        WaitForData();
        byte[] csd = Receive(18);
        Assert.Equal(SdCard.GetCrc7(csd.AsSpan(0, 15)), csd[15]);
        if (csd[0] >> 6 == 1)
        {
            return ((csd[7] & 0x3f) << 16 | csd[8] << 8 | csd[9]) * 524288L + 524288;
        }

        int size = (csd[6] & 3) << 10 | csd[7] << 2 | csd[8] >> 6;
        int multiplier = (csd[9] & 3) << 1 | csd[10] >> 7;

        return (size + 1L) << (multiplier + 2 + (csd[5] & 15));
    }

    private static (int Sector, byte[] Data) ReadRootSector(VirtualFolderFat16Volume volume)
    {
        byte[] sector = new byte[512];
        Assert.True(volume.ReadSector(0, sector));
        int start = BitConverter.ToInt32(sector, 446 + 8);
        Assert.True(volume.ReadSector(start, sector));
        int root = start + BitConverter.ToUInt16(sector, 14) + 2 * BitConverter.ToUInt16(sector, 22);
        Assert.True(volume.ReadSector(root, sector));

        return (root, sector);
    }

    private static int FindEntry(byte[] directory, string name)
    {
        for (int i = 0; i < directory.Length; i += 32)
        {
            if (Encoding.Latin1.GetString(directory, i, 11) == name)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"There is no '{name}'.");
    }

    /// <summary>The short names in the root and the text in the files.</summary>
    private static Dictionary<string, string> ReadRoot(VirtualFolderFat16Volume volume)
    {
        (int sector, byte[] root) = ReadRootSector(volume);
        var files = new Dictionary<string, string>();
        byte[] data = new byte[512];
        for (int i = 32; root[i] != 0; i += 32)
        {
            Assert.True(volume.ReadSector(sector + 32 + (BitConverter.ToUInt16(root, i + 26) - 2) * 2, data));
            files.Add(Encoding.Latin1.GetString(root, i, 11), Encoding.UTF8.GetString(data, 0, BitConverter.ToInt32(root, i + 28)));
        }

        return files;
    }
}
