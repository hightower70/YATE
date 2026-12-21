using System.Runtime.CompilerServices;
using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

public enum PortableTvcHardwareVersion
{
    Tvc32k = 0,
    Tvc64k = 1,
    Tvc64kPaging = 2,
    Tvc64kPlus = 3
}

public sealed class PortableTvcMemory : IZ80Memory, IPortableTvcState
{
    public const int PageCount = 4;
    public const int VideoPageCount = 4;
    public const int PageLength = 0x4000;
    public const int VideoPageLength = 0x4000;
    public const int SystemRomLength = 0x4000;
    public const int ExtensionRomLength = 0x2000;
    public const int CartridgeLength = 0x4000;

    public delegate byte UserMemoryReadDelegate(ushort pageAddress);
    public delegate void UserMemoryWriteDelegate(ushort pageAddress, byte data);
    public delegate byte CartridgeMemoryReadDelegate(ushort pageAddress);
    public delegate void CartridgeMemoryWriteDelegate(ushort pageAddress, byte data);

    private delegate byte MemoryReadDelegate(ushort pageAddress);
    private delegate void MemoryWriteDelegate(ushort pageAddress, byte data);

    private readonly byte[] _systemRom = new byte[SystemRomLength];
    private readonly byte[] _extensionRom = new byte[ExtensionRomLength];
    private readonly byte[] _cartridgeMemory = new byte[CartridgeLength];
    private readonly byte[] _userMemory = new byte[PageCount * PageLength];
    private readonly byte[][] _videoMemory = new byte[VideoPageCount][];
    private readonly MemoryReadDelegate[] _pageReaders = new MemoryReadDelegate[PageCount];
    private readonly MemoryWriteDelegate[] _pageWriters = new MemoryWriteDelegate[PageCount];

    private byte[] _page1VideoMemory;
    private byte[] _page2VideoMemory;
    private byte _port02;
    private byte _port03;
    private bool _isSecondWrite;
    private ulong _lastVideoWriteStep = ulong.MaxValue;
    private byte _port0f;
    private PortableTvcHardwareVersion _hardwareVersion = PortableTvcHardwareVersion.Tvc64k;
    private UserMemoryReadDelegate _u2UserMemoryReader;
    private UserMemoryWriteDelegate _u2UserMemoryWriter;
    private UserMemoryReadDelegate _u3UserMemoryReader;
    private UserMemoryWriteDelegate _u3UserMemoryWriter;
    private CartridgeMemoryReadDelegate _cartridgeMemoryReader;
    private CartridgeMemoryReadDelegate _cartridgeMemoryPeeker;
    private CartridgeMemoryWriteDelegate _cartridgeMemoryWriter;
    private IPortableTvcPagedMemory _cartridgePages;
    private bool _isCartridgeBufferLoaded;
    private Z80 _cpu;
    private Expansions.PortableTvcCardSlotManager _cardSlots;
    private readonly bool[] _pageShowsVideoMemory = new bool[PageCount];

    public PortableTvcMemory(PortableTvcPorts ports, PortableTvcRomVersion romVersion = PortableTvcRomVersion.Basic22)
    {
        for (int i = 0; i < _videoMemory.Length; i++)
        {
            _videoMemory[i] = new byte[VideoPageLength];
        }

        VisibleVideoMemory = _videoMemory[0];
        _page1VideoMemory = _videoMemory[0];
        _page2VideoMemory = _videoMemory[0];

        LoadRom(PortableRomSet.Load(romVersion));
        ClearCartridge();
        RegisterPorts(ports);
        ResetPaging();
    }

    public byte[] VisibleVideoMemory { get; private set; }

    /// <summary>The number of the page on the screen, 0 to 3.</summary>
    public int VisibleVideoPage => Array.IndexOf(_videoMemory, VisibleVideoMemory);
    public bool IsCartridgeLoaded => _isCartridgeBufferLoaded || _cartridgeMemoryReader is not null;

    /// <summary>Counts the changes of the RAM that the running program did not make.</summary>
    internal int OutsideChanges { get; private set; }

    /// <summary>Counts the changes of the ROMs, the cartridge and the model.</summary>
    internal int ConfigurationChanges { get; private set; }

    /// <summary>Another picture will be visible: just before a byte of the visible page or the page itself changes.</summary>
    internal event Action? PictureChanging;

    /// <summary>True while an instruction writes its second byte to the video memory.</summary>
    internal bool IsSecondWrite => _isSecondWrite && _lastVideoWriteStep == _cpu.TotalTState;

    public PortableTvcHardwareVersion HardwareVersion
    {
        get => _hardwareVersion;
        set
        {
            if (_hardwareVersion == value)
            {
                return;
            }

            _hardwareVersion = value;
            ConfigurationChanges++;
            RebuildMemoryMapping();
        }
    }

    public void SetCPU(Z80 in_cpu)
    {
        _cpu = in_cpu;
    }

    public void SetCardSlots(Expansions.PortableTvcCardSlotManager cardSlots)
    {
        _cardSlots = cardSlots;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public byte Read(ushort in_address, bool in_m1_state = false)
    {
        int pageIndex = in_address >> 14;
        ushort pageAddress = (ushort)(in_address & 0x3fff);

        return _pageReaders[pageIndex](pageAddress);
    }

    /// <summary>
    /// Reads the byte the CPU would see at an address, without side effects. Some cartridges change state when
    /// they are read, so debuggers, snapshots and tools must use this and never <see cref="Read"/>.
    /// </summary>
    public byte Peek(ushort address)
    {
        ushort pageAddress = (ushort)(address & 0x3fff);
        if (IsCartridgeMapped(address))
        {
            return _cartridgeMemoryReader is null
                ? _cartridgeMemory[pageAddress]
                : (_cartridgeMemoryPeeker ?? _cartridgeMemoryReader)(pageAddress);
        }

        if (address >= 0xc000 && GetPage3Mapping() == 3 && (pageAddress & 0x2000) == 0)
        {
            return _cardSlots?.MemoryPeek(GetExternalMemorySlot(), pageAddress) ?? 0xff;
        }

        return _pageReaders[address >> 14](pageAddress);
    }

    /// <summary>Little-endian word through <see cref="Peek"/>.</summary>
    public ushort PeekWord(ushort address) => (ushort)(Peek(address) | Peek((ushort)(address + 1)) << 8);

    /// <summary>Which bank, and which offset in it, a CPU address currently shows.</summary>
    public TvcAddress Locate(ushort address)
    {
        ushort offset = (ushort)(address & 0x3fff);
        TvcBank bank = (address >> 14) switch
        {
            0 => GetPage0Mapping() switch
            {
                0 => TvcBank.Sys,
                1 => TvcBank.Cart,
                3 when _hardwareVersion != PortableTvcHardwareVersion.Tvc64k => TvcBank.U3,
                _ => TvcBank.U0
            },
            1 => GetPage1Mapping() == 1 && _hardwareVersion == PortableTvcHardwareVersion.Tvc64kPlus
                ? TvcBank.Vid0 + Array.IndexOf(_videoMemory, _page1VideoMemory)
                : TvcBank.U1,
            2 => GetPage2Mapping() == 0
                ? TvcBank.Vid0 + Array.IndexOf(_videoMemory, _page2VideoMemory)
                : TvcBank.U2,
            _ => GetPage3Mapping() switch
            {
                0 => TvcBank.Cart,
                1 => TvcBank.Sys,
                2 => TvcBank.U3,
                _ => (offset & 0x2000) != 0 ? TvcBank.Ext : TvcBank.Card0 + GetExternalMemorySlot()
            }
        };

        return new TvcAddress(offset, bank);
    }

    /// <summary>Reads a byte without side effects, from the CPU's view or from any bank, paged in or not.</summary>
    public byte Peek(TvcAddress address)
    {
        if (address.Bank is not { } bank)
        {
            return Peek(address.Address);
        }

        ushort offset = (ushort)(address.Address & 0x3fff);
        if (address.Page is { } page)
        {
            // A card fills only the lower half of its page; above it is the extension ROM.
            return GetPages(bank) is { } pages && page < pages.PageCount && (bank == TvcBank.Cart || (offset & 0x2000) == 0)
                ? pages.PeekPage(page, offset)
                : (byte)0xff;
        }

        return bank switch
        {
            TvcBank.Sys => _systemRom[offset],
            TvcBank.Ext => ReadExtensionRom(offset),
            TvcBank.Cart => (_cartridgeMemoryPeeker ?? _cartridgeMemoryReader)?.Invoke(offset) ?? _cartridgeMemory[offset],
            TvcBank.U0 => ReadUserPage0(offset),
            TvcBank.U1 => ReadUserPage1(offset),
            TvcBank.U2 => GetUser2Reader()(offset),
            TvcBank.U3 => GetUser3Reader()(offset),
            >= TvcBank.Vid0 and <= TvcBank.Vid3 => _videoMemory[bank - TvcBank.Vid0][offset],
            _ => (offset & 0x2000) == 0 ? _cardSlots?.MemoryPeek(bank - TvcBank.Card0, offset) ?? 0xff : (byte)0xff
        };
    }

    /// <summary>The pages of the cartridge or card in a bank, or null if it has only what the CPU sees.</summary>
    public IPortableTvcPagedMemory GetPages(TvcBank bank) => bank switch
    {
        TvcBank.Cart => _cartridgePages,
        >= TvcBank.Card0 => _cardSlots?.GetCard(bank - TvcBank.Card0) as IPortableTvcPagedMemory,
        _ => null
    };

    /// <summary>
    /// Changes a byte of RAM for the debugger, paged in or not. Returns false for ROM, cartridges and cards, where a
    /// write could change more than that byte.
    /// </summary>
    public bool Poke(TvcAddress address, byte data)
    {
        OutsideChanges++;
        TvcAddress target = address.Bank is null ? Locate(address.Address) : address;
        ushort offset = (ushort)(target.Address & 0x3fff);
        switch (target.Bank)
        {
            case TvcBank.U0:
                WriteUserPage0(offset, data);
                return true;
            case TvcBank.U1:
                WriteUserPage1(offset, data);
                return true;
            case TvcBank.U2:
                GetUser2Writer()(offset, data);
                return true;
            case TvcBank.U3:
                GetUser3Writer()(offset, data);
                return true;
            case >= TvcBank.Vid0 and <= TvcBank.Vid3:
                WriteVideo(_videoMemory[target.Bank.Value - TvcBank.Vid0], offset, data);
                return true;
            default:
                return false;
        }
    }

    /// <summary>True when the address currently shows the cartridge port.</summary>
    public bool IsCartridgeMapped(ushort address) => (address >> 14) switch
    {
        0 => GetPage0Mapping() == 1,
        3 => GetPage3Mapping() == 0,
        _ => false
    };

    /// <summary>True when the address currently shows the machine's own ROM (SYS or EXT).</summary>
    public bool IsInternalRomMapped(ushort address) => (address >> 14) switch
    {
        0 => GetPage0Mapping() == 0,
        3 => GetPage3Mapping() == 1 || (GetPage3Mapping() == 3 && (address & 0x2000) != 0),
        _ => false
    };

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ushort in_address, byte in_value)
    {
        int pageIndex = in_address >> 14;
        ushort pageAddress = (ushort)(in_address & 0x3fff);

        _pageWriters[pageIndex](pageAddress, in_value);
    }

    public void Clear()
    {
        OutsideChanges++;
        Array.Clear(_userMemory);

        for (int i = 0; i < _videoMemory.Length; i++)
        {
            Array.Clear(_videoMemory[i]);
        }
    }

    public void LoadCartridge(ReadOnlySpan<byte> data)
    {
        int copyLength = Math.Min(data.Length, CartridgeLength);
        data[..copyLength].CopyTo(_cartridgeMemory);

        for (int i = copyLength; i < _cartridgeMemory.Length; i++)
        {
            _cartridgeMemory[i] = 0xff;
        }

        SetCartridgeMemoryHandler(null);
        _isCartridgeBufferLoaded = copyLength > 0;
    }

    public void ClearCartridge()
    {
        for (int i = 0; i < _cartridgeMemory.Length; i++)
        {
            _cartridgeMemory[i] = 0xff;
        }

        SetCartridgeMemoryHandler(null);
        _isCartridgeBufferLoaded = false;
    }

    public void Load(ReadOnlySpan<byte> data, ushort startAddress)
    {
        OutsideChanges++;
        for (int i = 0; i < data.Length; i++)
        {
            Write((ushort)(startAddress + i), data[i]);
        }
    }

    /// <summary>Current BASIC program pointers (LOMEM/TEXT/TOP), for diagnostics and pre-load validation.</summary>
    public (ushort Lomem, ushort Text, ushort Top) GetBasicProgramPointers() => (Vlomem, Text, Top);

    public void LoadProgram(PortableProgramStorage storage)
    {
        OutsideChanges++;
        ushort address = Vlomem;

        for (int i = 0; i < storage.Length; i++)
        {
            WriteUserMemory((ushort)(address + i), storage.Data[i]);
        }

        Text = Vlomem;
        Top = (ushort)(address + storage.Length + 1);
    }

    /// <summary>
    /// Reads the BASIC program currently residing in user memory into a <see cref="PortableProgramStorage"/>.
    /// The program is walked line by line from the TEXT pointer until the program-end byte (0x00), which is
    /// included as the last byte. TOP is not used to bound the range because after a program load it points
    /// one byte past the terminator, which would otherwise leak trailing garbage into the extracted program.
    /// </summary>
    public PortableProgramStorage ExtractBasicProgram()
    {
        var storage = new PortableProgramStorage
        {
            FileType = PortableProgramStorage.ProgramType.Program
        };

        ushort start = Text;

        // Walk the tokenized lines (first byte of each line is its length) until the 0x00 terminator.
        int length = 0;
        while (length < PortableProgramStorage.StorageSize)
        {
            byte lineLength = ReadUserMemory((ushort)(start + length));
            if (lineLength == 0x00)
            {
                length++; // include the program-end byte
                break;
            }

            if (lineLength < 3)
            {
                break; // malformed line header; stop defensively
            }

            length += lineLength;
        }

        if (length > PortableProgramStorage.StorageSize)
        {
            length = PortableProgramStorage.StorageSize;
        }

        for (int i = 0; i < length; i++)
        {
            storage.Data[i] = ReadUserMemory((ushort)(start + i));
        }

        storage.Length = (ushort)length;

        return storage;
    }

    public ReadOnlyMemory<byte> Snapshot()
    {
        byte[] snapshot = new byte[PageCount * PageLength];

        for (int i = 0; i < snapshot.Length; i++)
        {
            snapshot[i] = Peek((ushort)i);
        }

        return snapshot;
    }

    public MemoryStatusSnapshot CreateStatusSnapshot()
    {
        return new MemoryStatusSnapshot(
            _port02,
            _port03,
            _port0f,
            GetHardwareVersionDisplayName(),
            GetPageMappingName(0),
            GetPageMappingName(1),
            GetPageMappingName(2),
            GetPageMappingName(3),
            (_port03 >> 6) & 0x03,
            (_port0f >> 4) & 0x03,
            _port0f & 0x03,
            (_port0f >> 2) & 0x03);
    }

    public void ResetPaging()
    {
        PortWrite03H(0x03, 0);
        PortWrite0FH(0x0f, 0);
        PortWrite02H(0x02, 0);
    }

    // Cards call these while the machine runs, so they are no change of the configuration.
    public void SetU2UserMemoryHandler(UserMemoryReadDelegate reader, UserMemoryWriteDelegate writer)
    {
        _u2UserMemoryReader = reader;
        _u2UserMemoryWriter = writer;
        RebuildMemoryMapping();
    }

    public void SetU3UserMemoryHandler(UserMemoryReadDelegate reader, UserMemoryWriteDelegate writer)
    {
        _u3UserMemoryReader = reader;
        _u3UserMemoryWriter = writer;
        RebuildMemoryMapping();
    }

    /// <param name="peeker">Reads without side effects. Required when <paramref name="reader"/> changes any state.</param>
    public void SetCartridgeMemoryHandler(
        CartridgeMemoryReadDelegate reader,
        CartridgeMemoryWriteDelegate writer = null,
        CartridgeMemoryReadDelegate peeker = null,
        IPortableTvcPagedMemory pages = null)
    {
        _cartridgePages = pages;
        _cartridgeMemoryPeeker = peeker;
        _cartridgeMemoryReader = reader;
        _cartridgeMemoryWriter = writer;
        ConfigurationChanges++;
        RebuildMemoryMapping();
    }

    public void LoadRom(PortableRomSet romSet)
    {
        ConfigurationChanges++;
        Buffer.BlockCopy(romSet.SystemRom, 0, _systemRom, 0, _systemRom.Length);
        Buffer.BlockCopy(romSet.ExtensionRom, 0, _extensionRom, 0, _extensionRom.Length);
    }

    /// <summary>True when the address shows video memory, which the CPU has to share with the picture.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsVideoMemoryMapped(ushort address) => _pageShowsVideoMemory[address >> 14];

    /// <summary>The model and its ROMs, which a saved state does not contain and therefore has to find again.</summary>
    internal string DescribeConfiguration()
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData([.. _systemRom, .. _extensionRom]);

        return $"{GetHardwareVersionDisplayName()}, ROM {Convert.ToHexString(hash, 0, 4)}";
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(_userMemory);
        foreach (byte[] page in _videoMemory)
        {
            archive.Sync(page);
        }

        archive.Sync(ref _isCartridgeBufferLoaded);
        if (_isCartridgeBufferLoaded)
        {
            archive.Sync(_cartridgeMemory);
        }

        archive.Sync(ref _port02);
        archive.Sync(ref _port03);
        archive.Sync(ref _port0f);
        if (archive.IsLoading)
        {
            RebuildMemoryMapping();
        }
    }

    private void RegisterPorts(PortableTvcPorts ports)
    {
        ports.AddPortWriter(0x02, PortWrite02H);
        ports.AddPortWriter(0x03, PortWrite03H);
        ports.AddPortWriter(0x0f, PortWrite0FH);
        ports.AddPortReset(0x02, () => PortWrite02H(0x02, 0));
        ports.AddPortReset(0x03, () => PortWrite03H(0x03, 0));
        ports.AddPortReset(0x0f, () => PortWrite0FH(0x0f, 0));
    }

    private ushort Vlomem
    {
        get => ReadUserMemoryWord(0x1720);
        set => WriteUserMemoryWord(0x1720, value);
    }

    private ushort Text
    {
        get => ReadUserMemoryWord(0x1722);
        set => WriteUserMemoryWord(0x1722, value);
    }

    private ushort Top
    {
        get => ReadUserMemoryWord(0x1726);
        set => WriteUserMemoryWord(0x1726, value);
    }

    private byte ReadUserMemory(ushort address) => _userMemory[address];

    private void WriteUserMemory(ushort address, byte data)
    {
        _userMemory[address] = data;
    }

    private ushort ReadUserMemoryWord(ushort address)
    {
        return (ushort)(ReadUserMemory((ushort)(address + 1)) << 8 | ReadUserMemory(address));
    }

    private void WriteUserMemoryWord(ushort address, ushort data)
    {
        WriteUserMemory(address, (byte)(data & 0xff));
        WriteUserMemory((ushort)(address + 1), (byte)(data >> 8));
    }

    private void PortWrite02H(ushort address, byte data)
    {
        _port02 = data;

        _pageReaders[0] = GetPage0Mapping() switch
        {
            0 => ReadSystemRom,
            1 => ReadCartridge,
            2 => ReadUserPage0,
            3 => GetPage0User3Reader(),
            _ => ReadFloatingBus
        };
        _pageWriters[0] = GetPage0Mapping() switch
        {
            1 => GetCartridgeWriter(),
            2 => WriteUserPage0,
            3 => GetPage0User3Writer(),
            _ => IgnoreWrite
        };

        bool page1VideoMapped = GetPage1Mapping() == 1 && _hardwareVersion == PortableTvcHardwareVersion.Tvc64kPlus;
        _pageReaders[1] = page1VideoMapped ? ReadVideoPage1 : ReadUserPage1;
        _pageWriters[1] = page1VideoMapped ? WriteVideoPage1 : WriteUserPage1;

        _pageShowsVideoMemory[1] = page1VideoMapped;
        _pageShowsVideoMemory[2] = GetPage2Mapping() == 0;
        _pageReaders[2] = GetPage2Mapping() == 0 ? ReadVideoPage2 : GetUser2Reader();
        _pageWriters[2] = GetPage2Mapping() == 0 ? WriteVideoPage2 : GetUser2Writer();

        _pageReaders[3] = GetPage3Mapping() switch
        {
            0 => ReadCartridge,
            1 => ReadSystemRom,
            2 => GetUser3Reader(),
            3 => ReadExternalMemory,
            _ => ReadFloatingBus
        };
        _pageWriters[3] = GetPage3Mapping() switch
        {
            0 => GetCartridgeWriter(),
            2 => GetUser3Writer(),
            3 => WriteExternalMemory,
            _ => IgnoreWrite
        };
    }

    private void PortWrite03H(ushort address, byte data)
    {
        _port03 = data;
        RebuildMemoryMapping();
    }

    private void PortWrite0FH(ushort address, byte data)
    {
        byte oldPort0f = _port0f;
        _port0f = data;

        if (_hardwareVersion == PortableTvcHardwareVersion.Tvc64kPlus)
        {
            if (((oldPort0f ^ data) & 0x30) != 0)
            {
                PictureChanging?.Invoke();
            }

            VisibleVideoMemory = _videoMemory[(data >> 4) & 0x03];
            _page1VideoMemory = _videoMemory[data & 0x03];
            _page2VideoMemory = _videoMemory[(data >> 2) & 0x03];
        }
        else
        {
            VisibleVideoMemory = _videoMemory[0];
            _page1VideoMemory = _videoMemory[0];
            _page2VideoMemory = _videoMemory[0];
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetPage0Mapping() => (_port02 >> 3) & 0x03;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetPage1Mapping() => (_port02 >> 2) & 0x01;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetPage2Mapping() => (_port02 >> 5) & 0x01;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetPage3Mapping() => (_port02 >> 6) & 0x03;

    private string GetPageMappingName(int pageIndex)
    {
        return pageIndex switch
        {
            0 => GetPage0Mapping() switch
            {
                0 => "SYS",
                1 => "CART",
                2 => "U0",
                3 => _hardwareVersion == PortableTvcHardwareVersion.Tvc64k ? "U0" : "U3",
                _ => string.Empty
            },
            1 => _hardwareVersion == PortableTvcHardwareVersion.Tvc64kPlus && GetPage1Mapping() == 1 ? "VID" : "U1",
            2 => GetPage2Mapping() == 0 ? "VID" : "U2",
            3 => GetPage3Mapping() switch
            {
                0 => "CART",
                1 => "SYS",
                2 => "U3",
                3 => $"CST{GetExternalMemorySlot()}",
                _ => string.Empty
            },
            _ => string.Empty
        };
    }

    private string GetHardwareVersionDisplayName()
    {
        return _hardwareVersion switch
        {
            PortableTvcHardwareVersion.Tvc32k => "TVC 32K",
            PortableTvcHardwareVersion.Tvc64k => "TVC 64K",
            PortableTvcHardwareVersion.Tvc64kPaging => "TVC 64K Paging",
            PortableTvcHardwareVersion.Tvc64kPlus => "TVC 64K+",
            _ => _hardwareVersion.ToString()
        };
    }

    private void RebuildMemoryMapping()
    {
        PortWrite0FH(0x0f, _port0f);
        PortWrite02H(0x02, _port02);
    }

    private MemoryReadDelegate GetPage0User3Reader()
    {
        return _hardwareVersion switch
        {
            PortableTvcHardwareVersion.Tvc32k => GetUser3Reader(),
            PortableTvcHardwareVersion.Tvc64kPaging => ReadUserPage3,
            PortableTvcHardwareVersion.Tvc64kPlus => ReadUserPage3,
            _ => ReadUserPage0
        };
    }

    private MemoryWriteDelegate GetPage0User3Writer()
    {
        return _hardwareVersion switch
        {
            PortableTvcHardwareVersion.Tvc32k => GetUser3Writer(),
            PortableTvcHardwareVersion.Tvc64kPaging => WriteUserPage3,
            PortableTvcHardwareVersion.Tvc64kPlus => WriteUserPage3,
            _ => WriteUserPage0
        };
    }

    private MemoryReadDelegate GetUser2Reader()
    {
        if (_u2UserMemoryReader is not null)
        {
            return ReadUserPage2Expansion;
        }

        return _hardwareVersion == PortableTvcHardwareVersion.Tvc32k
            ? ReadFloatingBus
            : ReadUserPage2;
    }

    private MemoryWriteDelegate GetUser2Writer()
    {
        if (_u2UserMemoryWriter is not null)
        {
            return WriteUserPage2Expansion;
        }

        return _hardwareVersion == PortableTvcHardwareVersion.Tvc32k
            ? IgnoreWrite
            : WriteUserPage2;
    }

    private MemoryReadDelegate GetUser3Reader()
    {
        if (_u3UserMemoryReader is not null)
        {
            return ReadUserPage3Expansion;
        }

        return _hardwareVersion == PortableTvcHardwareVersion.Tvc32k
            ? ReadFloatingBus
            : ReadUserPage3;
    }

    private MemoryWriteDelegate GetUser3Writer()
    {
        if (_u3UserMemoryWriter is not null)
        {
            return WriteUserPage3Expansion;
        }

        return _hardwareVersion == PortableTvcHardwareVersion.Tvc32k
            ? IgnoreWrite
            : WriteUserPage3;
    }

    private MemoryWriteDelegate GetCartridgeWriter()
    {
        return _cartridgeMemoryWriter is null ? IgnoreWrite : WriteCartridge;
    }

    private byte ReadSystemRom(ushort pageAddress) => _systemRom[pageAddress];
    private byte ReadCartridge(ushort pageAddress) => _cartridgeMemoryReader?.Invoke(pageAddress) ?? _cartridgeMemory[pageAddress];
    private void WriteCartridge(ushort pageAddress, byte data) => _cartridgeMemoryWriter(pageAddress, data);
    private byte ReadExtensionRom(ushort pageAddress) => (pageAddress & 0x2000) == 0 ? (byte)0xff : _extensionRom[pageAddress & 0x1fff];
    private byte ReadExternalMemory(ushort pageAddress) => (pageAddress & 0x2000) == 0
        ? _cardSlots?.MemoryRead(GetExternalMemorySlot(), pageAddress) ?? 0xff
        : _extensionRom[pageAddress & 0x1fff];
    private void WriteExternalMemory(ushort pageAddress, byte data)
    {
        if ((pageAddress & 0x2000) == 0)
        {
            _cardSlots?.MemoryWrite(GetExternalMemorySlot(), pageAddress, data);
        }
    }

    private int GetExternalMemorySlot() => (_port03 >> 6) & 0x03;
    private byte ReadFloatingBus(ushort pageAddress) => 0xff;
    private void IgnoreWrite(ushort pageAddress, byte data) { }

    private byte ReadUserPage0(ushort pageAddress) => _userMemory[pageAddress];
    private byte ReadUserPage1(ushort pageAddress) => _userMemory[0x4000 + pageAddress];
    private byte ReadUserPage2(ushort pageAddress) => _userMemory[0x8000 + pageAddress];
    private byte ReadUserPage3(ushort pageAddress) => _userMemory[0xc000 + pageAddress];
    private byte ReadUserPage2Expansion(ushort pageAddress) => _u2UserMemoryReader(pageAddress);
    private byte ReadUserPage3Expansion(ushort pageAddress) => _u3UserMemoryReader(pageAddress);

    private void WriteUserPage0(ushort pageAddress, byte data) => _userMemory[pageAddress] = data;
    private void WriteUserPage1(ushort pageAddress, byte data) => _userMemory[0x4000 + pageAddress] = data;
    private void WriteUserPage2(ushort pageAddress, byte data) => _userMemory[0x8000 + pageAddress] = data;
    private void WriteUserPage3(ushort pageAddress, byte data) => _userMemory[0xc000 + pageAddress] = data;
    private void WriteUserPage2Expansion(ushort pageAddress, byte data) => _u2UserMemoryWriter(pageAddress, data);
    private void WriteUserPage3Expansion(ushort pageAddress, byte data) => _u3UserMemoryWriter(pageAddress, data);

    private byte ReadVideoPage1(ushort pageAddress) => _page1VideoMemory[pageAddress];
    private byte ReadVideoPage2(ushort pageAddress) => _page2VideoMemory[pageAddress];
    private void WriteVideoPage1(ushort pageAddress, byte data)
    {
        NoteWrite();
        WriteVideo(_page1VideoMemory, pageAddress, data);
    }

    private void WriteVideoPage2(ushort pageAddress, byte data)
    {
        NoteWrite();
        WriteVideo(_page2VideoMemory, pageAddress, data);
    }

    private void NoteWrite()
    {
        ulong step = _cpu.TotalTState; // stays the same during an instruction
        _isSecondWrite = step == _lastVideoWriteStep;
        _lastVideoWriteStep = step;
    }

    private void WriteVideo(byte[] page, int address, byte data)
    {
        if (page[address] != data)
        {
            if (page == VisibleVideoMemory)
            {
                PictureChanging?.Invoke();
            }

            page[address] = data;
        }
    }
}
