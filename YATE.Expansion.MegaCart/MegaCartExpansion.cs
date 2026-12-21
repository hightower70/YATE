using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.MegaCart;

public sealed class MegaCartExpansion : IPortableTvcExpansion, IPortableTvcPagedMemory, IPortableTvcState
{
    public const string ExpansionId = "MegaCart";
    public const string RomFileNameSettingName = "ROMFileName";

    private const int RomPageCount = 64;
    private const int RomPageSize = 16 * 1024;
    private const int MaxCartRomSize = RomPageCount * RomPageSize;
    private const ushort PageRegisterMinAddress = 0x3c00;
    private const byte PageRegisterMask = 0x3f;

    private readonly byte[] _rom = new byte[MaxCartRomSize];
    private readonly string _romFileName;
    private readonly IExpansionFileSystem _fileSystem;
    private byte _pageRegister;

    public MegaCartExpansion(string romFileName, IExpansionFileSystem fileSystem)
    {
        _romFileName = romFileName;
        _fileSystem = fileSystem;
        Array.Fill(_rom, (byte)0xff);
        LoadRom();
    }

    public string Id => ExpansionId;
    public string DisplayName => "MegaCart 1Mb Cart";

    public int PageCount => RomPageCount;
    public int PageIndex => _pageRegister;

    public byte PeekPage(int page, ushort pageAddress) => _rom[(page * RomPageSize) + pageAddress];

    public void Install(PortableTvcCore core)
    {
        _pageRegister = 0;
        core.Memory.SetCartridgeMemoryHandler(ReadCartridge, WriteCartridge, pages: this);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Memory.SetCartridgeMemoryHandler(null);
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _pageRegister);
        _pageRegister &= PageRegisterMask;
    }

    private byte ReadCartridge(ushort pageAddress)
    {
        return _rom[pageAddress + (_pageRegister * RomPageSize)];
    }

    private void WriteCartridge(ushort pageAddress, byte data)
    {
        if (pageAddress >= PageRegisterMinAddress)
        {
            _pageRegister = (byte)(data & PageRegisterMask);
        }
    }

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
