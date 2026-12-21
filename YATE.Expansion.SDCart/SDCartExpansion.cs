using System.IO;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SDCart;

/// <summary>
/// SD Card handler cartridge main emulation class.
/// The cartridge exposes a 16 KB firmware ROM plus a co-processor that mediates
/// file system access to a host folder (the emulated SD card).
/// </summary>
public sealed class SDCartExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "SDCart";
    public const string FilesystemFolderSettingName = "FilesystemFolder";

    private const string RomResourceName = "YATE.Expansion.SDCart.Resources.sdcart.bin";
    private const int RomPageCount = 4;
    private const int RomPageSize = 16 * 1024;
    private const int RomSize = RomPageCount * RomPageSize;

    private readonly byte[] _rom = new byte[RomSize];
    private readonly CoProcessor _coProcessor;

    public SDCartExpansion(string filesystemFolder, IExpansionFileSystem fileSystem)
    {
        FilesystemFolder = filesystemFolder ?? string.Empty;
        FileSystem = new RecordedFileSystem(fileSystem, FilesystemFolder);

        System.Array.Fill(_rom, (byte)0xff);
        LoadRom();

        _coProcessor = new CoProcessor(this);
    }

    public string Id => ExpansionId;
    public string DisplayName => "SD Cart Extender";

    /// <summary>Multiplatform file provider used for the emulated SD card access.</summary>
    internal RecordedFileSystem FileSystem { get; }

    /// <summary>Host folder that backs the emulated SD card file system.</summary>
    internal string FilesystemFolder { get; }

    public void Install(PortableTvcCore core)
    {
        FileSystem.HostInput = core.HostInput;
        core.Memory.SetCartridgeMemoryHandler(ReadCartridge, peeker: PeekCartridge);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Memory.SetCartridgeMemoryHandler(null);
        _coProcessor.CloseFiles();
        FileSystem.HostInput = null;
    }

    /// <summary>The files on the emulated card are not part of the state, only which of them are open and where.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.ExpectRom(_rom, DisplayName);
        _coProcessor.SyncState(archive);
    }

    private byte ReadCartridge(ushort pageAddress)
    {
        // pageAddress is already masked to 14 bits (0x0000..0x3fff) by the memory system.
        if ((pageAddress & 0x2000) == 0)
        {
            // ROM access (the page register hardware is not wired, so page 0 is used).
            return _rom[pageAddress];
        }

        int range = (pageAddress >> 11) & 3;
        switch (range)
        {
            case 0:
                return _coProcessor.CoProcRead();

            case 1:
                _coProcessor.CoProcWrite((byte)(pageAddress & 0xff));
                return 0xff;

            case 3:
                _coProcessor.CoProcInt();
                return 0xff;

            default:
                return 0xff;
        }
    }

    // Reads above 1FFFh talk to the coprocessor, so peeking shows them as an empty bus.
    private byte PeekCartridge(ushort pageAddress) => (pageAddress & 0x2000) == 0 ? _rom[pageAddress] : (byte)0xff;

    private void LoadRom()
    {
        using Stream? stream = typeof(SDCartExpansion).Assembly.GetManifestResourceStream(RomResourceName);
        if (stream is null)
        {
            return;
        }

        int offset = 0;
        while (offset < _rom.Length)
        {
            int read = stream.Read(_rom, offset, _rom.Length - offset);
            if (read == 0)
            {
                break;
            }

            offset += read;
        }
    }
}
