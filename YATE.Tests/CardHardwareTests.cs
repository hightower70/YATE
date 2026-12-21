using System.Text;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Platform;
using YATE.Expansion.GameCard;
using YATE.Expansion.HBF;
using YATE.Expansion.MultiCart;
using YATE.Expansion.NanoSD;
using YATE.Expansion.SoundMagic;
using Xunit;

namespace YATE.Tests;

/// <summary>The expansion cards do what a program expects from the real ones.</summary>
public sealed class CardHardwareTests : IDisposable
{
    private const int Slot = 1; // ports 20h to 2Fh
    private const int SampleRate = 44_100;
    private const int YmClock = 3_579_545;
    private const byte NotFound = 0x10;

    private readonly FolderFiles _files = new();
    private readonly PortableTvcCore _core = new();

    public void Dispose()
    {
        _core.Expansions.SetInstalledExpansions([]);
        _files.Dispose();
    }

    // --- Floppy disks ---

    [Theory]
    [InlineData(80, 2, 7, 7, 1)]
    [InlineData(40, 2, 14, 7, 1)] // the drive has 80 tracks, so the program steps twice for each
    [InlineData(40, 2, 78, 39, 0)]
    [InlineData(40, 1, 14, 7, 0)]
    public void A_sector_is_written_where_it_is_read(int tracks, int sides, byte physicalTrack, byte track, int side)
    {
        const int sector = 3;
        InsertDisk(tracks, sides);

        SeekTrack(physicalTrack, track, side);
        Assert.Equal(0, TransferSector(0xa0, sector, i => WritePort(3, (byte)(i * 3))));
        byte[] read = new byte[512];
        Assert.False(_core.IsLoading);
        bool isLoading = false;
        Assert.Equal(0, TransferSector(0x80, sector, i => (read[i], isLoading) = (ReadPort(3), _core.IsLoading)));
        Assert.True(isLoading);

        byte[] expected = [.. Enumerable.Range(0, 512).Select(i => (byte)(i * 3))];
        int position = ((track * sides + side) * 9 + sector - 1) * 512;
        byte[] disk = _files.Contents["disk.img"];
        Assert.Equal(expected, read);
        Assert.Equal(expected, disk[position..(position + 512)]);
        Assert.Equal(disk.Length - 512, disk.Where((_, i) => i < position || i >= position + 512).Count(value => value == 0xe5) + DiskHeader);
    }

    [Theory]
    [InlineData(0x80)]
    [InlineData(0xa0)]
    public void A_disk_with_one_side_has_no_sectors_on_the_other(byte command)
    {
        byte[] disk = InsertDisk(40, 1);

        SeekTrack(0, 0, side: 0);
        TransferSector(0x80, 2, _ => ReadPort(3));
        SeekTrack(0, 0, side: 1);
        Assert.Equal(NotFound, TransferSector(command, 3, _ => throw new InvalidOperationException("There is no data.")));

        Assert.Equal(disk, _files.Contents["disk.img"]);
    }

    [Theory]
    [InlineData(0, 1, true)]
    [InlineData(1, 1, false)]
    [InlineData(0, 12, false)]
    public void Formatting_writes_only_sectors_that_the_disk_has(int side, byte sector, bool isWritten)
    {
        byte[] disk = InsertDisk(40, 1);

        SeekTrack(0, 0, side: 0);
        TransferSector(0x80, 2, _ => ReadPort(3)); // the last sector that was used
        SeekTrack(14, 7, side);
        byte[] track = [.. Fill(80, 0x4e), .. Fill(3, 0xf5), 0xfe, 7, (byte)side, sector, 2, 0xf7, .. Fill(22, 0x4e), .. Fill(3, 0xf5), 0xfb, .. Fill(512, 0x77), 0xf7];
        WritePort(0, 0xf0);
        int count = 0;
        Transfer(() => WritePort(3, count < track.Length ? track[count++] : (byte)0x4e));

        byte[] formatted = _files.Contents["disk.img"];
        Assert.Equal(isWritten, formatted.Count(value => value == 0x77) == 512);
        Assert.Equal(isWritten, !formatted.SequenceEqual(disk));
    }

    // --- Gamepads ---

    [Theory]
    [InlineData(HostJoystickChannel.Button1, 0xfe)]
    [InlineData(HostJoystickChannel.Button2, 0xfd)]
    [InlineData(HostJoystickChannel.Button3, 0xfb)]
    [InlineData(HostJoystickChannel.Button4, 0xf7)]
    [InlineData(HostJoystickChannel.Button5, 0xef)]
    [InlineData(HostJoystickChannel.Undefined, 0xff)]
    public void The_GameCard_has_its_own_bits_for_a_gamepad(HostJoystickChannel pressed, byte expected)
    {
        var settings = new PortableTvcJoystickSettings
        {
            DeviceIndex = 0,
            UpChannel = HostJoystickChannel.Button1,
            DownChannel = HostJoystickChannel.Button2,
            LeftChannel = HostJoystickChannel.Button3,
            RightChannel = HostJoystickChannel.Button4,
            FireChannel = HostJoystickChannel.Button5
        };
        Install(new GameCardExpansion(
            "", Slot, settings, settings, GameCardJoystickInputMode.Joystick, GameCardJoystickInputMode.Joystick, 1, 1,
            new FakeJoystick { PressedChannel = pressed }, _files));

        Run(TimeSpan.FromMilliseconds(100));

        Assert.Equal(expected, ReadPort(2));
        Assert.Equal(expected, ReadPort(3));
    }

    // --- YM3812 ---

    [Theory]
    [InlineData(SampleRate)]
    [InlineData(48_000)]
    [InlineData(96_000)]
    public void The_YM3812_plays_the_right_note(int sampleRate)
    {
        YM3812 chip = CreateYm(sampleRate);
        SetYm(chip, (0x23, 0x21), (0x43, 0x00), (0x63, 0xf0), (0x83, 0x0f), (0x40, 0x3f), (0xa0, 580 & 0xff), (0xb0, 0x20 | 4 << 2 | 580 >> 8));

        // 580 * 2^4 / 2^20 of the chip's 49716 samples a second
        Assert.Equal(440.0, GetFrequency(Render(chip, sampleRate), sampleRate), tolerance: 1.0);
    }

    [Fact]
    public void The_bass_drum_of_the_YM3812_sounds_and_ends()
    {
        YM3812 chip = CreateYm(SampleRate);
        SetYm(chip, (0x30, 0x01), (0x50, 0x3f), (0x33, 0x01), (0x53, 0x00), (0x73, 0xf0), (0x93, 0x0f), (0xa6, 0x44), (0xb6, 0x0a));

        SetYm(chip, (0xbd, 0x20));
        Assert.All(Render(chip, 1000), sample => Assert.Equal(0, sample));
        SetYm(chip, (0xbd, 0x30));
        Assert.True(Render(chip, 5000).Max() > 1000);
        SetYm(chip, (0xbd, 0x20));
        Render(chip, 5000);
        Assert.All(Render(chip, 1000), sample => Assert.InRange(sample, -8, 8));
    }

    [Theory]
    [InlineData(0x02, 256 - 100, 0x21, 0xc6, 8.04)] // 100 * 4 samples of the chip
    [InlineData(0x03, 256 - 25, 0x42, 0xa6, 8.04)] // 25 * 16
    public void The_timers_of_the_YM3812_run_out_in_time(byte register, byte count, byte control, byte expected, double milliseconds)
    {
        const byte none = 0x06;
        Install(new SoundMagicExpansion("", Slot, _files));
        SetYm((4, 0x60), (4, 0x80));
        Assert.Equal(none, ReadPort(4));

        SetYm((register, count), (4, control));
        for (int round = 0; round < 3; round++) // the timer goes on by itself
        {
            Run(TimeSpan.FromMilliseconds(milliseconds - 0.1));
            Assert.Equal(none, ReadPort(4));
            Assert.Equal(0xff, ReadPort(5));
            Assert.Equal(0x0f, _core.Ports.Read(0x59) & 0x0f);
            Run(TimeSpan.FromMilliseconds(0.2));
            Assert.Equal(expected, ReadPort(4));
            Assert.Equal(0x0f & ~(1 << Slot), _core.Ports.Read(0x59) & 0x0f);
            Assert.True(_core.Interrupt.IsInterruptActive());
            SetYm((4, 0x80));
            Assert.Equal(none, ReadPort(4));
            Assert.False(_core.Interrupt.IsInterruptActive());
            Run(TimeSpan.FromMilliseconds(-0.1));
        }

        SetYm((4, 0x60));
        Run(TimeSpan.FromMilliseconds(2 * milliseconds));
        Assert.Equal(none, ReadPort(4));
    }

    [Fact]
    public void A_masked_timer_of_the_YM3812_neither_shows_nor_interrupts()
    {
        Install(new SoundMagicExpansion("", Slot, _files));
        SetYm((2, 0xff), (4, 0x41));

        Run(TimeSpan.FromMilliseconds(5));

        Assert.Equal(0x06, ReadPort(4));
        Assert.False(_core.Interrupt.IsInterruptActive());
    }

    // --- SID ---

    [Theory]
    [InlineData(0x01)]
    [InlineData(0x77)]
    [InlineData(0xff)]
    public void A_note_of_the_SID_ends_after_a_slow_attack(byte attackDecay)
    {
        var chip = new Sid();
        chip.Initialize(SampleRate);
        SetVoice3(attackDecay, 0xf0, 0x11);
        Clock(8000);
        SetVoice3(attackDecay, 0xf0, 0x10); // the fastest release
        Clock(SampleRate / 10);
        Assert.Equal(0, chip.ReadRegister(0x1c));

        SetVoice3(0xf0, 0xf0, 0x11);
        Clock(500);
        SetVoice3(0x00, 0xf0, 0x11); // a faster attack while it runs
        Clock(SampleRate / 10);
        Assert.Equal(0xff, chip.ReadRegister(0x1c));
        SetVoice3(0x00, 0x40, 0x11);
        Clock(SampleRate / 10);
        Assert.Equal(0x44, chip.ReadRegister(0x1c));
        SetVoice3(0x00, 0x80, 0x11); // a higher level does not start the note again
        Clock(SampleRate / 10);
        Assert.Equal(0x44, chip.ReadRegister(0x1c));

        void SetVoice3(byte attackDecay, byte sustainRelease, byte control)
        {
            chip.WriteRegister(19, attackDecay);
            chip.WriteRegister(20, sustainRelease);
            chip.WriteRegister(18, control);
        }

        void Clock(int samples)
        {
            int left = 0;
            int right = 0;
            for (int i = 0; i < samples; i++)
            {
                chip.RenderAudioStream(ref left, ref right);
            }
        }
    }

    // --- NanoSD ---

    [Fact]
    public void NanoSD_opens_long_names_by_the_short_ones_it_lists()
    {
        const byte openOk = 0x01;
        Directory.CreateDirectory(_files["Long directory name/Inside it"]);
        File.WriteAllText(_files["LONGFI~2.DAT"], "short");
        File.WriteAllText(_files["Long file number one.dat"], "first");
        File.WriteAllText(_files["Long file number two.dat"], "second one");
        File.WriteAllText(_files["Long directory name/Inside it/Another long name.dat"], "deep");
        File.WriteAllBytes(_files["Big program.cas"], new byte[70_000]);
        InstallNanoSd();

        Assert.Equal(
            ["BIGPRO~1.CAS 69872", "LONGDI~1 0", "LONGFI~1.DAT 5", "LONGFI~2.DAT 5", "LONGFI~3.DAT 10"], ListNanoSd().Order(StringComparer.Ordinal));
        Assert.Equal("first", OpenFile("LONGFI~1.DAT"));
        Assert.Equal("short", OpenFile("longfi~2.dat"));
        Assert.Equal("second one", OpenFile("LONGFI~3.DAT"));
        Assert.Equal("second one", OpenFile("Long file number two.dat"));
        Assert.Equal("deep", OpenFile("/LONGDI~1/INSIDE~1/ANOTHE~1.DAT"));
        Send(0, "BIGPRO~1\0"); // finds the .CAS
        Assert.Equal(openOk, ReadPort(0));

        Send(2, "LONGDI~1\0");
        ReadPort(0);
        Send(2, "INSIDE~1\0");
        ReadPort(0);
        Assert.Equal(["ANOTHE~1.DAT 4"], ListNanoSd());
        Assert.Equal("deep", OpenFile("ANOTHE~1.DAT"));
        Send(7);
        Assert.Equal("\0\x12/LONGDI~1/INSIDE~1", ReadText(20));
        Send(1);
        Send(0x11, "ANOTHE~1.DAT\0");
        ReadPort(0);
        Assert.False(File.Exists(_files["Long directory name/Inside it/Another long name.dat"]));

        string OpenFile(string name)
        {
            Send(0, name + "\0");
            Assert.Equal(openOk, ReadPort(0));
            Send(5);
            ReadPort(0);

            return ReadText(ReadPort(0));
        }
    }

    [Theory]
    [InlineData(12, "")] // closes a file whose creation has failed
    [InlineData(6, "A.DAT\0")]
    [InlineData(6, "MISSING\0")]
    [InlineData(18, "")]
    public void No_command_locks_the_NanoSD(byte command, string parameter)
    {
        File.WriteAllText(_files["A.DAT"], "text");
        InstallNanoSd();

        Send(10, "\x03?:/\0");
        Send(command, parameter);

        Assert.Equal(["A.DAT 4"], ListNanoSd());
    }

    [Fact]
    public void NanoSD_tells_the_directory_entry_of_a_file()
    {
        File.WriteAllText(_files["A long name.dat"], "text");
        InstallNanoSd();

        Send(6, "ALONGN~1.DAT\0");

        Assert.Equal("\0\0ALONGN~1.DAT\x01\x04\0\0\0", ReadText(19));
    }

    [Fact]
    public void Switching_off_restarts_the_NanoSD()
    {
        Directory.CreateDirectory(_files["SUB"]);
        InstallNanoSd();
        Send(2, "SUB\0");
        Send(0, "UNFINI"); // the rest of the name never comes

        _core.ColdReset();

        Assert.Equal(["SUB 0"], ListNanoSd());
    }

    // --- MultiCart ---

    [Fact]
    public void Removing_the_MultiCart_saves_its_flash_memory()
    {
        File.WriteAllBytes(_files["rom1.bin"], [.. Enumerable.Repeat((byte)0xff, 512 * 1024)]);
        Install(new MultiCartExpansion(_files["rom1.bin"], "", 0, true, _files));
        _core.Ports.Write(0x02, 0x30); // the cartridge at C000h
        Program(1, 0xd555, 0xaa);
        Program(0, 0xeaaa, 0x55);
        Program(1, 0xd555, 0xa0);
        Program(2, 0xc010, 0x5a);

        _core.Expansions.SetInstalledExpansions([]);

        Assert.Equal(0x5a, File.ReadAllBytes(_files["rom1.bin"])[0x8010]);

        void Program(byte page, ushort address, byte value)
        {
            _core.Memory.Write(0xc000, page);
            _core.Memory.Write(address, value);
        }
    }

    // --- Helpers ---

    private const int DiskHeader = 512;

    private void Install(IPortableTvcExpansion expansion)
    {
        _core.Expansions.SetInstalledExpansions([expansion]);
        _core.Memory.Load([0xf3, 0x18, 0xfe], 0x4000); // DI / JR to itself
        _core.Cpu.Registers.PC = 0x4000;
    }

    /// <summary>Lets the machine run while the test uses the card's ports. What ran too long is taken from the next time.</summary>
    private void Run(TimeSpan time)
    {
        _runUntil = (_runUntil == 0 ? _core.TotalTStates : _runUntil) + (ulong)(long)(time.TotalSeconds * PortableTvcCore.CpuClock);
        while (_core.TotalTStates < _runUntil)
        {
            _core.StepInstruction();
        }
    }

    private ulong _runUntil;

    private byte ReadPort(int register) => _core.Ports.Read((ushort)(0x20 + register));
    private void WritePort(int register, byte value) => _core.Ports.Write((ushort)(0x20 + register), value);

    /// <summary>Puts a disk full of E5h, with a VT-DOS boot sector, into the first drive.</summary>
    private byte[] InsertDisk(int tracks, int sides)
    {
        byte[] disk = Fill(tracks * sides * 9 * 512, 0xe5);
        FolderFiles.CreateDisk().AsSpan(0, DiskHeader).CopyTo(disk);
        int sectors = disk.Length / 512;
        disk[19] = (byte)sectors;
        disk[20] = (byte)(sectors >> 8);
        disk[21] = (byte)((tracks == 80 ? 0xf8 : 0xfc) + sides - 1);
        disk[26] = (byte)sides;
        File.WriteAllBytes(_files["disk.img"], disk);

        var settings = new HbfCardSettings();
        settings.Drive1Settings.EmulationMode = 1;
        settings.Drive1Settings.DiskImageFile = _files["disk.img"];
        Install(new HbfExpansion(Slot, settings, _files));
        WritePort(8, 0);

        return disk;
    }

    private void SeekTrack(byte physicalTrack, byte track, int side)
    {
        WritePort(4, (byte)(0x71 | side << 7));
        WritePort(3, physicalTrack);
        WritePort(0, 0x18);
        Transfer(() => { });
        WritePort(1, track);
    }

    private int TransferSector(byte command, byte sector, Action<int> transferByte)
    {
        int count = 0;
        WritePort(2, sector);
        WritePort(0, command);

        return Transfer(() => transferByte(count++));
    }

    /// <summary>Moves a byte whenever the controller asks for it, until the command ends.</summary>
    private int Transfer(Action transferByte)
    {
        for (int i = 0; i < 500_000; i++)
        {
            byte status = ReadPort(4);
            if ((status & 0x80) != 0)
            {
                transferByte();
            }
            else if ((status & 0x01) != 0)
            {
                return ReadPort(0);
            }

            _core.StepInstruction();
        }

        throw new TimeoutException("The disk controller does not end the command.");
    }

    private static byte[] Fill(int count, byte value) => [.. Enumerable.Repeat(value, count)];

    private void InstallNanoSd() =>
        Install(new NanoSDExpansion(Slot, new NanoSDCardConfig { FilesystemFolder = _files.Folder, MenuStatus = true }, _files));

    private void Send(byte command, string parameter = "")
    {
        WritePort(0, command);
        foreach (byte value in Encoding.Latin1.GetBytes(parameter))
        {
            WritePort(0, value);
        }
    }

    private string ReadText(int count) => Encoding.Latin1.GetString([.. Enumerable.Range(0, count).Select(_ => ReadPort(0))]);

    /// <summary>The names and lengths of the current directory.</summary>
    private List<string> ListNanoSd()
    {
        const byte endOfList = 0x84;
        var entries = new List<string>();
        for (Send(3); ReadPort(0) != endOfList; Send(4))
        {
            Assert.True(entries.Count < 20);
            Assert.Equal(0, ReadPort(0));
            string name = ReadText(12).TrimEnd();
            ReadPort(0);
            int length = ReadPort(0) | ReadPort(0) << 8 | ReadPort(0) << 16 | ReadPort(0) << 24;
            entries.Add($"{name} {length}");
        }

        return entries;
    }

    private void SetYm(params (byte Register, byte Value)[] values)
    {
        foreach ((byte register, byte value) in values)
        {
            WritePort(4, register);
            WritePort(5, value);
        }
    }

    private static YM3812 CreateYm(int sampleRate)
    {
        var chip = new YM3812();
        chip.Initialize(YmClock, (uint)sampleRate);

        return chip;
    }

    private static void SetYm(YM3812 chip, params (byte Register, byte Value)[] values)
    {
        foreach ((byte register, byte value) in values)
        {
            chip.WriteControlRegister(register);
            chip.WriteDataRegister(value);
        }
    }

    private static int[] Render(YM3812 chip, int samples)
    {
        var result = new int[samples];
        for (int i = 0; i < samples; i++)
        {
            int right = 0;
            chip.RenderAudioStream(ref result[i], ref right);
        }

        return result;
    }

    /// <summary>Counts the waves in a second of sound.</summary>
    private static double GetFrequency(int[] samples, int sampleRate) =>
        samples.Zip(samples.Skip(1)).Count(pair => pair.First < 0 && pair.Second >= 0) * (double)sampleRate / samples.Length;
}
