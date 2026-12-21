using System.Text;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Expansion.NanoSD;
using YATE.Expansion.SDCart;
using YATE.Expansion.TVC256k;
using Xunit;

namespace YATE.Tests;

/// <summary>What cards do with strange file names and damaged data from a program.</summary>
public sealed class CardFileTests : IDisposable
{
    private const int Slot = 1;
    private const byte FileExists = 0x9b; // also any other reason why a file cannot be created
    private const byte NoPath = 0xa0;
    private const byte FileNotFound = 0xa1;
    private const byte Result = 0x12;

    // Two folders below the one that is cleaned up, so that even a wrong ".." stays within it.
    private readonly FolderFiles _files = new();
    private readonly string _folder;
    private readonly string _secret;

    public CardFileTests()
    {
        _folder = _files["outside/card"];
        Directory.CreateDirectory(Path.Combine(_folder, "SUB"));
        _secret = _files["outside/SECRET.DAT"];
        File.WriteAllText(_secret, "secret");
        File.WriteAllText(Path.Combine(_folder, "A.DAT"), "inside");
    }

    public void Dispose() => _files.Dispose();

    [Theory]
    [InlineData("../SECRET.DAT")]
    [InlineData("SUB/../../SECRET.DAT")]
    [InlineData("..\\SECRET.DAT")]
    [InlineData("SUB\\..\\..\\SECRET.DAT")]
    [InlineData("absolute")]
    [InlineData("A\0B")]
    public void Nothing_outside_the_folder_exists(string name)
    {
        var card = new RecordedFileSystem(_files, _folder);
        string path = Path.Combine(_folder, name == "absolute" ? _secret : name);
        string inside = Path.Combine(_folder, "A.DAT");

        Assert.False(card.FileExists(path));
        Assert.False(card.DirectoryExists(Path.Combine(_folder, "..")));
        Assert.Throws<IOException>(() => card.OpenFile(path, FileMode.Open, FileAccess.Read, FileShare.Read));
        Assert.Throws<IOException>(() => card.ReadAllBytes(path));
        Assert.Throws<IOException>(() => card.EnumerateEntries(Path.Combine(_folder, "..")));
        if (OperatingSystem.IsWindows() || !name.Contains('\\')) // elsewhere this is an ordinary character
        {
            Assert.Throws<IOException>(() => card.OpenFile(path + "2", FileMode.Create, FileAccess.Write, FileShare.Read));
            Assert.Throws<IOException>(() => card.WriteAllBytes(path, [1]));
            Assert.Throws<IOException>(() => card.CreateDirectory(path + "3"));
            Assert.ThrowsAny<IOException>(() => card.Move(inside, path + "4"));
            Assert.ThrowsAny<IOException>(() => card.DeleteFile(path));
        }

        AssertNothingChanged();
        Assert.True(card.FileExists(inside));
        Assert.True(card.FileExists(Path.Combine(_folder, "SUB/../A.DAT")));
        Assert.True(card.DirectoryExists(_folder));
    }

    [Fact]
    public void Without_a_folder_there_are_no_files()
    {
        var card = new RecordedFileSystem(_files, "");

        Assert.False(card.FileExists(_secret));
        Assert.False(card.DirectoryExists(""));
    }

    [Theory]
    [InlineData("../EVIL.DAT", NoPath)]
    [InlineData("..\\EVIL.DAT", NoPath)]
    [InlineData("A\0B", FileExists)]
    public void SDCart_creates_no_file_outside_its_folder(string name, byte expected)
    {
        if (!OperatingSystem.IsWindows() && name.Contains('\\'))
        {
            return;
        }

        Assert.Equal([expected], RunSdCart(0x05, name, 1));
        AssertNothingChanged();
    }

    [Theory]
    [InlineData("../SECRET.DAT")]
    [InlineData("A\0B")]
    public void SDCart_opens_no_file_outside_its_folder(string name) =>
        Assert.Equal([FileNotFound], RunSdCart(0x01, name, 1));

    [Theory]
    [InlineData("OUT.DAT")]
    [InlineData("OUT")]
    public void SDCart_returns_the_name_of_a_new_file_with_its_real_length(string name)
    {
        byte[] answer = RunSdCart(0x05, name, 6);

        Assert.Equal([Result, 3, (byte)'O', (byte)'U', (byte)'T', 0], answer); // and then the status
    }

    [Fact]
    public void SDCart_closes_a_file_being_written_when_it_is_taken_out()
    {
        PortableTvcCore core = StartSdCartFunction(0x05, "OUT.DAT"); // create
        for (int i = 0; i < 6; i++)
        {
            core.Memory.Read(0xe000);
        }

        core.Memory.Read(0xf800);
        core.Memory.Read(0xe800 | 0x06); // write a byte
        core.Memory.Read(0xe800 | 0x42);
        core.Expansions.SetInstalledExpansions([]);

        using var file = new FileStream(Path.Combine(_folder, "OUT.DAT"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        Assert.Equal(0x42, file.ReadByte());
        Assert.Equal(1, file.Length);
    }

    [Fact]
    public void NanoSD_opens_no_file_outside_its_folder()
    {
        PortableTvcPorts ports = Install(new NanoSDExpansion(
            Slot, new NanoSDCardConfig { FilesystemFolder = _folder, MenuStatus = true }, _files)).Ports;

        byte inside = Open("A.DAT");
        Assert.NotEqual(inside, Open("MISSING.DAT"));
        Assert.Equal(Open("MISSING.DAT"), Open("../SECRET.DAT"));

        byte Open(string name)
        {
            ports.Write(0x20, 0);
            foreach (byte value in (byte[])[.. Encoding.ASCII.GetBytes(name), 0])
            {
                ports.Write(0x20, value);
            }

            return ports.Read(0x20);
        }
    }

    [Fact]
    public void NanoSD_creates_no_file_outside_its_folder()
    {
        const byte createOk = 0x8f;
        const byte createFailed = 0x90;
        PortableTvcPorts ports = Install(new NanoSDExpansion(
            Slot, new NanoSDCardConfig { FilesystemFolder = _folder, MenuStatus = true }, _files)).Ports;

        Assert.Equal(createFailed, Create("A?\\B\0.DAT"));
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(createFailed, Create("..\\EVIL.DAT"));
        }

        AssertNothingChanged();
        Assert.Equal(createOk, Create("../NEW.DAT")); // ".." stays in the root of the card
        Assert.True(File.Exists(Path.Combine(_folder, "NEW.DAT")));

        byte Create(string name)
        {
            foreach (byte value in (byte[])[10, (byte)name.Length, .. Encoding.ASCII.GetBytes(name), 0])
            {
                ports.Write(0x20, value);
            }

            return ports.Read(0x20);
        }
    }

    [Fact]
    public async Task TVC256k_a_chained_text_without_an_end_fails()
    {
        PortableTvcCore core = InstallTvc256k();
        const byte printText = 5;
        SetRegister(core, 0xb4, 0); // a page of the PSRAM at C000h, behind which the card has no memory
        SetRegister(core, 0xc1, 0x80);
        for (int address = 0xc000; address <= 0xffff; address++)
        {
            core.Memory.Write((ushort)address, printText);
        }

        await RunBriefly(() => SetRegister(core, 0xc6, 1));

        Assert.Equal(0x80, GetRegister(core, 0xc2));
    }

    [Fact]
    public async Task TVC256k_packed_data_without_an_end_stops()
    {
        PortableTvcCore core = InstallTvc256k();
        ushort address = 0x8000;
        foreach (byte value in (byte[])[0x00, 0x00, 0x00, 0x00, 0x40, 0x80]) // to 0, from the second page of the PSRAM
        {
            core.Memory.Write(address++, value);
        }

        await RunBriefly(() => SetRegister(core, 0xc0, 20));
    }

    /// <summary>A failure must not hang the whole test run.</summary>
    private static async Task RunBriefly(Action action) =>
        await Task.Factory.StartNew(action, TaskCreationOptions.LongRunning).WaitAsync(TimeSpan.FromSeconds(20));

    private byte[] RunSdCart(byte function, string name, int answerLength)
    {
        PortableTvcCore core = StartSdCartFunction(function, name);

        return [.. Enumerable.Range(0, answerLength).Select(_ => core.Memory.Read(0xe000))];
    }

    private PortableTvcCore StartSdCartFunction(byte function, string name)
    {
        PortableTvcCore core = Install(new SDCartExpansion(_folder, _files));
        core.Ports.Write(0x02, 0x30); // the cartridge in page 3
        core.Memory.Read(0xf800);
        core.Memory.Read((ushort)(0xe800 | function));
        core.Memory.Read((ushort)(0xe800 | name.Length));
        foreach (char c in name)
        {
            core.Memory.Read((ushort)(0xe800 | c));
        }

        return core;
    }

    /// <summary>With a page of the card's RAM at 8000h, where the functions get their parameters.</summary>
    private PortableTvcCore InstallTvc256k()
    {
        PortableTvcCore core = Install(new Tvc256kExpansion(
            Slot, new Tvc256kCardConfig { UsbFolder = _folder, FlashFolder = "" }, _files, Tvc256kUsbMode.Drive, 0x40));
        core.Ports.Write(0x02, 0xb0);
        core.Ports.Write(0x22, 1);
        SetRegister(core, 0xb0, 2);
        SetRegister(core, 0xc1, 0);

        return core;
    }

    private static void SetRegister(PortableTvcCore core, byte register, byte value)
    {
        core.Ports.Write(0x20, register);
        core.Ports.Write(0x21, value);
    }

    private static byte GetRegister(PortableTvcCore core, byte register)
    {
        core.Ports.Write(0x20, register);

        return core.Ports.Read(0x21);
    }

    private static PortableTvcCore Install(IPortableTvcExpansion expansion)
    {
        var core = new PortableTvcCore();
        core.Expansions.SetInstalledExpansions([expansion]);

        return core;
    }

    private void AssertNothingChanged()
    {
        Assert.Equal("secret", File.ReadAllText(_secret));
        Assert.Equal([_folder, _secret], Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(_folder)!).Order().Select(Path.GetFullPath).ToArray(),
            (a, b) => Path.GetFullPath(a!) == Path.GetFullPath(b!));
    }
}
