using System.IO;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.NanoSD;

/// <summary>
/// NanoSD card emulation class. Presents a banked ROM at the card memory window and forwards
/// port access to the emulated Arduino co-processor.
/// </summary>
internal sealed class NanoSDCard : IPortableTvcCard, IPortableTvcPagedMemory, IPortableTvcState, IDisposable
{
    #region · Constants ·

    private const int RomPageSize = 8192;
    private const int FirstRomAddress = 0xc000;
    private const int MaxRomSize = 64 * 1024;
    private const string RomResourceName = "YATE.Expansion.NanoSD.Resources.NanoSDROM-v0.33.bin";

    #endregion

    private readonly RecordedFileSystem _fileSystem;
    private readonly ArduinoCPU _arduinoCpu;
    private readonly byte[] _rom = new byte[MaxRomSize];

    private ushort _memoryHighAddress = 0xc000;
    private IExpansionFileWatcher? _directoryWatcher;

    public NanoSDCard(NanoSDCardConfig config, IExpansionFileSystem fileSystem)
    {
        FilesystemFolder = config.FilesystemFolder ?? string.Empty;
        _fileSystem = new RecordedFileSystem(fileSystem, FilesystemFolder);
        MenuStatus = config.MenuStatus;
        SortMode = config.SortMode;

        Array.Fill(_rom, (byte)0xff);
        LoadRom(config.RomFileName);

        _arduinoCpu = new ArduinoCPU(this);

        StartDirectoryWatcher();
        _arduinoCpu.FileSystemChanged(FilesystemFolder);
    }

    /// <summary>Multiplatform file provider backing the emulated SD card.</summary>
    internal RecordedFileSystem FileSystem => _fileSystem;

    /// <summary>Host folder that backs the emulated SD card file system.</summary>
    internal string FilesystemFolder { get; }

    /// <summary>NanoSD menu-enabled parameter (settable by TVC software at runtime).</summary>
    internal bool MenuStatus { get; set; }

    /// <summary>NanoSD default directory sort mode (settable by TVC software at runtime).</summary>
    internal int SortMode { get; set; }

    /// <summary>
    /// Runtime parameter changes are held in memory only. The ported host model has no
    /// write-back channel from a running expansion to the persisted settings file, so this
    /// is intentionally a no-op (settings are edited through the setup page).
    /// </summary>
    internal void StoreSettings()
    {
    }

    internal void SetMemoryPage(int index)
    {
        _memoryHighAddress = (ushort)(0xc000 + index * RomPageSize);
    }

    #region · IPortableTvcCard implementation ·

    public int PageCount => (MaxRomSize - FirstRomAddress) / RomPageSize;
    public int PageIndex => (_memoryHighAddress - FirstRomAddress) / RomPageSize;

    public byte PeekPage(int page, ushort pageAddress) => _rom[pageAddress | (FirstRomAddress + page * RomPageSize)];

    public byte MemoryRead(ushort pageAddress)
    {
        return _rom[pageAddress | _memoryHighAddress];
    }

    public void MemoryWrite(ushort pageAddress, byte data)
    {
        // no write
    }

    public void PortRead(ushort address, ref byte data)
    {
        data = _arduinoCpu.ReadByte();
    }

    public void PortWrite(ushort address, byte data)
    {
        _arduinoCpu.WriteByte(data);
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        // not needed
    }

    /// <summary>The reset line does not reach the card; only its power supply restarts the Arduino.</summary>
    public void Reset()
    {
    }

    public void ColdReset()
    {
        SetMemoryPage(0);
        _arduinoCpu.PowerOn();
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectRom(_rom, "Nano SD Card");
        int page = PageIndex;
        archive.Sync(ref page, 0, PageCount - 1);
        SetMemoryPage(page);
        MenuStatus = archive.Sync(MenuStatus);
        SortMode = archive.Sync(SortMode);
        _arduinoCpu.SyncState(archive);
    }

    public byte GetId()
    {
        return 0x03;
    }

    #endregion

    public void Dispose()
    {
        _directoryWatcher?.Dispose();
        _directoryWatcher = null;
    }

    private void StartDirectoryWatcher()
    {
        if (string.IsNullOrEmpty(FilesystemFolder) || !_fileSystem.DirectoryExists(FilesystemFolder))
        {
            return;
        }

        _directoryWatcher = _fileSystem.WatchDirectory(
            FilesystemFolder,
            TimeSpan.FromMilliseconds(250),
            OnFileSystemChanged);
    }

    private void OnFileSystemChanged(ExpansionFileChangedEvent changedEvent)
    {
        _arduinoCpu.FileSystemChanged(changedEvent.FullPath);
    }

    private void LoadRom(string romFileName)
    {
        if (!string.IsNullOrWhiteSpace(romFileName) && _fileSystem.FileExists(romFileName))
        {
            byte[] bytes = _fileSystem.ReadAllBytes(romFileName);
            Array.Copy(bytes, 0, _rom, 0, Math.Min(bytes.Length, _rom.Length));
            return;
        }

        using Stream? stream = typeof(NanoSDCard).Assembly.GetManifestResourceStream(RomResourceName);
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
