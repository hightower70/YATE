using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.MultiCart;

public sealed class MultiCartExpansion : IPortableTvcExpansion, IPortableTvcPeriodicExpansion, IPortableTvcPagedMemory, IPortableTvcState
{
    public const string ExpansionId = "MultiCart";
    public const string Rom1FileNameSettingName = "ROM1FileName";
    public const string Rom2FileNameSettingName = "ROM2FileName";
    public const string RamSizeSettingName = "RAMSize";
    public const string AutosaveFlashContentSettingName = "AutosaveFlashContent";

    private const int PageLength = 16 * 1024;
    private const int RomPageCount = 32;
    private const int RomSaveTimeoutMilliseconds = 3000;

    private readonly PortableSst39Sf040 _lowRom;
    private readonly PortableSst39Sf040 _highRom;
    private readonly byte[] _ram;
    private readonly bool _autosaveFlashContent;

    private byte _register;
    private int _pageStartAddress;
    private byte _romSelect;
    private int _registerStartAddress;
    private bool _ramSelect;
    private bool _registerLocked;
    private DateTime _romChangedTimestamp;

    public MultiCartExpansion(
        string rom1FileName,
        string rom2FileName,
        int ramSizeIndex,
        bool autosaveFlashContent,
        IExpansionFileSystem fileSystem)
    {
        // A 1 MB image in the first file, as FreeTVC and the author's ROM builder make them, holds both chips
        if (string.IsNullOrWhiteSpace(rom2FileName) && IsImageOfBothChips(rom1FileName, fileSystem))
        {
            _lowRom = new PortableSst39Sf040(rom1FileName, fileSystem, 0, sharesFile: true);
            _highRom = new PortableSst39Sf040(rom1FileName, fileSystem, PortableSst39Sf040.FlashSize, sharesFile: true);
        }
        else
        {
            _lowRom = new PortableSst39Sf040(rom1FileName, fileSystem);
            _highRom = new PortableSst39Sf040(rom2FileName, fileSystem);
        }

        _lowRom.Load();
        _highRom.Load();

        int ramSize = 64 * 1024 * (1 << Math.Clamp(ramSizeIndex, 0, 3));
        _ram = new byte[ramSize];
        _autosaveFlashContent = autosaveFlashContent;
    }

    private static bool IsImageOfBothChips(string fileName, IExpansionFileSystem fileSystem)
    {
        if (string.IsNullOrWhiteSpace(fileName) || !fileSystem.FileExists(fileName))
        {
            return false;
        }

        try
        {
            using Stream stream = fileSystem.OpenFile(fileName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);

            return stream.Length > PortableSst39Sf040.FlashSize;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public string Id => ExpansionId;
    public string DisplayName => "MultiCart ROM Extender";

    /// <summary>First the pages of both ROMs, then those of the RAM.</summary>
    public int PageCount => 2 * RomPageCount + _ram.Length / PageLength;

    public int PageIndex => _ramSelect
        ? 2 * RomPageCount + _pageStartAddress / PageLength % (_ram.Length / PageLength)
        : _romSelect * RomPageCount + _pageStartAddress / PageLength;

    public byte PeekPage(int page, ushort pageAddress)
    {
        if (page >= 2 * RomPageCount)
        {
            return _ram[(page - 2 * RomPageCount) * PageLength + pageAddress];
        }

        PortableSst39Sf040 rom = page < RomPageCount ? _lowRom : _highRom;

        return rom.MemoryRead(page % RomPageCount * PageLength + pageAddress);
    }

    public string GetPageName(int page) => page >= 2 * RomPageCount
        ? $"RAM {page - 2 * RomPageCount}"
        : $"ROM{page / RomPageCount + 1} {page % RomPageCount}";

    public void Install(PortableTvcCore core)
    {
        ResetRegister();
        core.Memory.SetCartridgeMemoryHandler(MemoryRead, MemoryWrite, MemoryPeek, this);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Memory.SetCartridgeMemoryHandler(null);
        SaveFlashContent();
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        if (_autosaveFlashContent &&
            IsRomContentChanged &&
            (DateTime.Now - _romChangedTimestamp).TotalMilliseconds > RomSaveTimeoutMilliseconds)
        {
            SaveFlashContent();
        }
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(_ram);
        SetRegister(archive.Sync(_register));
        archive.Sync(ref _registerLocked);
        _lowRom.SyncState(archive);
        _highRom.SyncState(archive);
    }

    private bool IsRomContentChanged => _lowRom.ContentChanged || _highRom.ContentChanged;

    private byte MemoryRead(ushort address)
    {
        if (!_registerLocked && address >= _registerStartAddress && address <= _registerStartAddress + 3)
        {
            SetRegister(0);
        }

        return MemoryPeek(address);
    }

    // Reading the register's addresses changes it; peeking must not.
    private byte MemoryPeek(ushort address)
    {
        if (_ramSelect)
        {
            return _ram[(_pageStartAddress + address) % _ram.Length];
        }

        return _romSelect == 0
            ? _lowRom.MemoryRead(_pageStartAddress + address)
            : _highRom.MemoryRead(_pageStartAddress + address);
    }

    private void MemoryWrite(ushort address, byte data)
    {
        if (address >= _registerStartAddress && address <= _registerStartAddress + 3)
        {
            SetRegister(data);
        }
        else if (_ramSelect)
        {
            _ram[(_pageStartAddress + address) % _ram.Length] = data;
        }
        else
        {
            PortableSst39Sf040 rom = _romSelect == 0 ? _lowRom : _highRom;
            rom.MemoryWrite(_pageStartAddress + address, data);
            if (rom.ContentChanged)
            {
                _romChangedTimestamp = DateTime.Now;
            }
        }

        _registerLocked = address >= _registerStartAddress + 2 && address <= _registerStartAddress + 3;
    }

    private void SetRegister(byte data)
    {
        _register = data;
        _ramSelect = (_register & (1 << 6)) != 0;
        _registerStartAddress = (_register & (1 << 7)) != 0 ? 0x2000 : 0x0000;
        _romSelect = (byte)((_register >> 5) & 0x01);
        _pageStartAddress = (_register & 0x1f) * PageLength;
    }

    private void ResetRegister()
    {
        _register = 0;
        _pageStartAddress = 0;
        _romSelect = 0;
        _registerStartAddress = 0;
        _ramSelect = false;
        _registerLocked = false;
    }

    private void SaveFlashContent()
    {
        if (_lowRom.ContentChanged)
        {
            _lowRom.Save();
        }

        if (_highRom.ContentChanged)
        {
            _highRom.Save();
        }
    }
}
