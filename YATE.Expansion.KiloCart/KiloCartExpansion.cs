using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.KiloCart;

public sealed class KiloCartExpansion : IPortableTvcExpansion, IPortableTvcPagedMemory, IPortableTvcState
{
    public const string ExpansionId = "KiloCart";
    public const string RomFileNameSettingName = "ROMFileName";

    private const int PageRegisterAddress = 0x3ffc;
    private const int RomPageSize = 16 * 1024;
    private const int RomPageCount = 4;
    private const int RomSize = RomPageSize * RomPageCount;

    private readonly byte[] _rom = new byte[RomSize];
    private readonly string _romFileName;
    private readonly IExpansionFileSystem _fileSystem;
    private byte _pageRegister;

    public KiloCartExpansion(string romFileName, IExpansionFileSystem fileSystem)
    {
        _romFileName = romFileName;
        _fileSystem = fileSystem;
        Array.Fill(_rom, (byte)0xff);
        LoadRom();
    }

    public string Id => ExpansionId;
    public string DisplayName => "KiloCart 64k Cart";

    public int PageCount => RomPageCount;
    public int PageIndex => _pageRegister;

    public byte PeekPage(int page, ushort pageAddress) => _rom[(page * RomPageSize) + pageAddress];

    public void Install(PortableTvcCore core)
    {
        _pageRegister = 0;
        core.Memory.SetCartridgeMemoryHandler(ReadCartridge, peeker: PeekCartridge, pages: this);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Memory.SetCartridgeMemoryHandler(null);
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _pageRegister);
        _pageRegister &= 0x03;
    }

    private byte ReadCartridge(ushort pageAddress)
    {
        if (pageAddress >= PageRegisterAddress)
        {
            _pageRegister = (byte)((pageAddress - PageRegisterAddress) & 0x03);
        }

        return PeekCartridge(pageAddress);
    }

    // Reading the page register's addresses switches the page; peeking must not.
    private byte PeekCartridge(ushort pageAddress) => PeekPage(_pageRegister, pageAddress);

    private void LoadRom()
    {
        if (string.IsNullOrWhiteSpace(_romFileName) || !_fileSystem.FileExists(_romFileName))
        {
            return;
        }

        byte[] romData = _fileSystem.ReadAllBytes(_romFileName);
        int copyLength = Math.Min(romData.Length, _rom.Length);
        Buffer.BlockCopy(romData, 0, _rom, 0, copyLength);

        if (copyLength < _rom.Length)
        {
            Array.Fill(_rom, (byte)0xff, copyLength, _rom.Length - copyLength);
        }
    }
}
