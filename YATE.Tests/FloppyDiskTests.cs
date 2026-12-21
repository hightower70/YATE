using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Files;
using YATE.Expansion.HBF;
using Xunit;

namespace YATE.Tests;

/// <summary>Disks that are exchanged or protected while the TVC is running.</summary>
public sealed class FloppyDiskTests : IDisposable
{
    private const string Insert = "Insert Disk Image...";
    private const string InsertFolder = "Insert Folder as VT-DOS Disk...";
    private const string Protect = "Write-Protected";
    private const string Eject = "Eject";

    private const byte Finished = 0x01;
    private const byte NotReady = 0x80;
    private const byte WriteProtected = 0x40;
    private const byte NotFound = 0x10;

    private readonly FolderFiles _files = new();
    private readonly TvcMachine _machine = new();

    public void Dispose()
    {
        _machine.Core.Expansions.SetInstalledExpansions([]);
        _machine.Dispose();
        File.SetAttributes(CreateDisk("d1"), FileAttributes.Normal);
        _files.Dispose();
    }

    // --- With the ROM of the card ---

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void VtDos_sees_the_new_disk(int rom)
    {
        HbfExpansion card = PowerOn(CreateDisk("d1"), rom);
        Type("LOAD \"PROG\"", "RUN");
        Assert.Contains(" 111", _machine.ReadTextScreen());

        Choose(card, 1, Insert, CreateDisk("d2"));
        Type("LOAD \"PROG\"", "RUN", "EXT 2", "DIR");
        Assert.Contains(" 222", _machine.ReadTextScreen());
        Assert.Contains(_machine.ReadTextScreen(), row => row.StartsWith("ONLY-D2"));

        Choose(card, 1, InsertFolder, CreateFolder("d3"));
        Type("CLS", "DIR");
        Assert.Contains(_machine.ReadTextScreen(), row => row.StartsWith("ONLY-D3"));
        Assert.DoesNotContain(_machine.ReadTextScreen(), row => row.StartsWith("ONLY-D2"));
    }

    [Theory]
    [InlineData("menu")]
    [InlineData("setting")]
    [InlineData("file")]
    public void VtDos_cannot_write_to_a_protected_disk(string how)
    {
        string disk = CreateDisk("d1");
        byte[] before = File.ReadAllBytes(disk);
        if (how == "file")
        {
            File.SetAttributes(disk, FileAttributes.ReadOnly);
        }

        HbfExpansion card = PowerOn(disk, isProtected: how == "setting");
        if (how == "menu")
        {
            Choose(card, 1, Protect);
        }

        Type("10 PRINT 5", "SAVE \"NEW\"");
        Assert.Contains("Write protected disk -- drive A:", _machine.ReadTextScreen());
        Answer("A");
        Assert.Equal(before, _files.Contents["d1.dsk"]);
        Assert.True(Find(card, 1, Protect).IsChecked);
        Assert.Equal(how != "file", Find(card, 1, Protect).IsEnabled);

        Type("LOAD \"PROG\"", "RUN");
        Assert.Contains(" 111", _machine.ReadTextScreen());

        if (how != "file")
        {
            Choose(card, 1, Protect);
            Type("10 PRINT 5", "SAVE \"NEW\"", "NEW", "LOAD \"NEW\"", "RUN");
            Assert.Contains(" 5", _machine.ReadTextScreen());
            Assert.NotEqual(before, _files.Contents["d1.dsk"]);
        }
    }

    [Fact]
    public void VtDos_goes_on_when_the_disk_is_put_in()
    {
        HbfExpansion card = PowerOn(CreateDisk("d1"));
        Type("LOAD \"PROG\"");
        Choose(card, 1, Eject);
        Type("LOAD \"PROG\"");
        Assert.Contains("Not ready -- drive A:", _machine.ReadTextScreen());

        Choose(card, 1, Insert, CreateDisk("d2"));
        Answer("R");
        Type("RUN");
        Assert.Contains(" 222", _machine.ReadTextScreen());
    }

    // --- The controller ---

    [Theory]
    [InlineData(0x80)]
    [InlineData(0xb0)]
    public void A_transfer_ends_when_the_disk_is_taken_out(byte command)
    {
        HbfExpansion card = PowerOn(CreateDisk("d1"));
        byte[] other = File.ReadAllBytes(CreateDisk("d2"));
        Start(command);
        for (int i = 0; i < 100; i++)
        {
            WaitFor(0x80);
            _ = ReadPort(3);
            WritePort(3, 0x55);
        }

        Choose(card, 1, Insert, _files["d2.dsk"]);
        WaitFor(Finished);
        Assert.Equal(NotFound, ReadPort(0));
        Assert.Equal(other, _files.Contents["d2.dsk"]);

        Choose(card, 1, Eject);
        Start(command);
        WaitFor(Finished);
        Assert.Equal(NotReady, ReadPort(0));
    }

    [Theory]
    [InlineData(0x08)] // restore
    [InlineData(0x18)] // seek
    [InlineData(0x58)] // step in
    [InlineData(0x80)]
    [InlineData(0xa0)]
    [InlineData(0xc0)]
    [InlineData(0xf0)]
    public void Every_command_ends_without_a_disk(byte command)
    {
        PowerOn("");
        foreach (byte drive in new byte[] { 0x71, 0x70 }) // the first drive, and none
        {
            WritePort(4, 0x71);
            WritePort(3, 5);
            WritePort(0, 0x18); // so that the head is not on track 0
            WaitFor(Finished);
            WritePort(4, drive);
            WritePort(0, command);
            WaitFor(Finished);
            Assert.Equal(NotReady, ReadPort(0) & NotReady);
            Assert.Equal(0, ReadPort(0) & Finished);
        }
    }

    [Theory]
    [InlineData(0xa0)]
    [InlineData(0xf0)]
    public void The_controller_reports_the_protection(byte command)
    {
        HbfExpansion card = PowerOn(CreateDisk("d1"));
        Choose(card, 1, Protect);

        Start(command);
        WaitFor(Finished);
        Assert.Equal(WriteProtected, ReadPort(0));

        WritePort(0, 0xd0);
        Assert.Equal(WriteProtected, ReadPort(0) & WriteProtected);
        Choose(card, 1, Protect);
        Assert.Equal(0, ReadPort(0) & WriteProtected);
    }

    // --- The menu ---

    [Fact]
    public void The_menu_keeps_the_disks_for_the_next_start()
    {
        HbfExpansion card = PowerOn(CreateDisk("d1"));
        int changes = 0;
        card.ConfigurationChanged += (_, _) => changes++;
        Assert.Equal(["Drive 1: d1.dsk", "Drive 2: empty", "Drive 3: empty", "Drive 4: empty"], card.GetMenuItems().Select(item => item.Text));
        Assert.False(Find(card, 2, Eject).IsEnabled);
        Assert.False(Find(card, 2, Protect).IsEnabled);

        Choose(card, 1, Protect);
        Choose(card, 2, InsertFolder, CreateFolder("d3"));
        Choose(card, 3, Insert, _files.Folder); // not a file

        Assert.Equal(3, changes);
        Assert.Equal(["Drive 1: d1.dsk", "Drive 2: d3", $"Drive 3: {Path.GetFileName(_files.Folder)} (cannot be read)", "Drive 4: empty"], card.GetMenuItems().Select(item => item.Text));
        Assert.True(Find(card, 2, Protect) is { IsChecked: true, IsEnabled: false });
        var settings = new HbfExpansionPlugin().CreateRuntimeExpansion(card.GetPersistentSettings(), _files) as HbfExpansion;
        Assert.Equal(card.GetPersistentSettings(), settings!.GetPersistentSettings());
        Assert.True(Find(settings, 1, Protect).IsChecked);

        Choose(card, 1, Insert, CreateDisk("d2"));
        Assert.False(Find(card, 1, Protect).IsChecked);
    }

    // --- The past ---

    [Fact]
    public void Going_back_stops_at_the_exchange_but_passes_the_protection()
    {
        HbfExpansion card = PowerOn(CreateDisk("d1"));
        _machine.Session.History.IsEnabled = true;
        _machine.Session.RunFrames(20);
        ulong start = _machine.Session.History.Start;
        Choose(card, 1, Protect);
        Type("LOAD \"PROG\"");
        string[] screen = _machine.ReadTextScreen();
        ulong end = _machine.Session.History.End;
        _machine.Session.GoTo(start);
        _machine.Session.GoTo(end);
        Assert.Equal(screen, _machine.ReadTextScreen());

        Choose(card, 1, Eject);
        Assert.True(_machine.Session.History.IsEmpty);
        Type("RUN");
        _machine.Session.GoTo(_machine.Session.History.Start);
        Assert.Equal(screen, _machine.ReadTextScreen());
    }

    // --- Helpers ---

    private HbfExpansion PowerOn(string disk, int rom = 3, bool isProtected = false)
    {
        HbfCardSettings settings = new HbfSetupViewModel
        {
            ROMType = rom, Drive1Mode = disk.Length > 0 ? 1 : 0, Drive1ImageFile = disk, Drive1Protected = isProtected
        }.ToCardSettings();
        var card = new HbfExpansion(0, settings, _files);
        _machine.Core.Expansions.SetInstalledExpansions([card]);
        _machine.Session.ColdReset();
        _machine.Session.CompleteFastBoot();
        WritePort(8, 0);

        return card;
    }

    private static PortableTvcExpansionMenuItem Find(HbfExpansion card, int drive, string text) =>
        card.GetMenuItems()[drive - 1].Items!.Single(item => item.Text == text);

    private static void Choose(HbfExpansion card, int drive, string text, string? path = null)
    {
        PortableTvcExpansionMenuItem item = Find(card, drive, text);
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

    /// <summary>Waits after every line until the disk is done.</summary>
    private void Type(params string[] lines)
    {
        foreach (string line in lines)
        {
            _machine.Type(KeyboardText.Parse(line + "\n"));
            _machine.Session.RunFrames(line.Contains('"') || line == "DIR" || line.StartsWith("EXT") ? 200 : 30);
        }
    }

    /// <summary>Abort or retry.</summary>
    private void Answer(string key)
    {
        _machine.Type(KeyboardText.Parse(key));
        _machine.Session.RunFrames(200);
    }

    private string CreateFolder(string name)
    {
        Directory.CreateDirectory(_files[name]);
        PortableProgramStorage program = PortableTvcBasicProgram.Tokenize($"10 PRINT {name[1]}*111\n");
        File.WriteAllBytes(_files[$"{name}/PROG.CAS"], PortableTvcCasWriter.Wrap(program.Data[..program.Length], autoStart: false));
        File.WriteAllText(_files[$"{name}/ONLY-{name}.TXT"], "");

        return _files[name];
    }

    private string CreateDisk(string name)
    {
        string file = _files[name + ".dsk"];
        if (!File.Exists(file))
        {
            using var folder = new VirtualFolderFloppyDiskImageProvider(CreateFolder(name), VirtualDiskImageFormat.Fat12);
            using FileStream disk = File.Create(file);
            byte[] sector = new byte[folder.SectorSize];
            for (int i = 0; i < folder.TotalSectorCount; i++)
            {
                folder.ReadSector(i, sector);
                disk.Write(sector);
            }
        }

        return file;
    }

    private byte ReadPort(int register) => _machine.Core.Ports.Read((ushort)(0x10 + register));
    private void WritePort(int register, byte value) => _machine.Core.Ports.Write((ushort)(0x10 + register), value);

    /// <summary>Starts a command for sector 1 of the track where the head is.</summary>
    private void Start(byte command)
    {
        WritePort(4, 0x71);
        WritePort(0, 0x08);
        WaitFor(Finished);
        WritePort(1, 0);
        WritePort(2, 1);
        WritePort(0, command);
    }

    private void WaitFor(byte flag)
    {
        for (int i = 0; i < 2_000_000; i++)
        {
            if ((ReadPort(4) & flag) != 0)
            {
                return;
            }

            _machine.Core.StepInstruction();
        }

        throw new TimeoutException("The disk controller does not answer.");
    }
}
