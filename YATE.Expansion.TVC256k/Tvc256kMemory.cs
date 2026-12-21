using YATE.Core.Emulation;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// TVC256k++ memory expansion (milestone M1).
///
/// Provides two banked RAM areas mapped into the TVC's U2 (<c>$8000-$BFFF</c>) and U3
/// (<c>$C000-$FFFF</c>) pages:
///  - 256 KB "fast" RAM  — 16 pages of 16 KB, selected by <see cref="Tvc256kRegisters.REG_MEMORY_P2"/>/P3.
///  - 8 MB "slow" PSRAM  — 512 pages of 16 KB, selected by the MAP_8M_* register pairs.
///
/// Writing <c>$FF</c> to a P2/P3 register disables the expansion for that page, so the TVC sees
/// its own internal RAM again (the Core handler is detached). Power-on defaults map fast pages
/// 4 and 5, so even a 32 KB machine looks like a 64 KB machine after boot.
/// </summary>
internal sealed class Tvc256kMemory : IPortableTvcState
{
    private const int PageSize = 16 * 1024;          // 0x4000
    private const int FastRamPageCount = 16;         // 256 KB
    private const int PsramPageCount = 512;          // 8 MB
    private const int PsramSizeInMb = 8;

    private const byte DisabledSelector = 0xFF;
    private const byte PsramReadbackP2 = 0x10;
    private const byte PsramReadbackP3 = 0x11;

    private enum PageMode
    {
        FastRam,
        Psram,
        Disabled
    }

    private sealed class PageState
    {
        public PageMode Mode = PageMode.FastRam;
        public int FastPage;
        public int PsramPage;
        public bool HandlerInstalled;
    }

    private readonly byte[] _fastRam = new byte[FastRamPageCount * PageSize];
    private readonly byte[] _psram = new byte[PsramPageCount * PageSize];

    private readonly PageState _u2 = new() { FastPage = 4 };
    private readonly PageState _u3 = new() { FastPage = 5 };

    private PortableTvcMemory? _memory;

    /// <summary>The first 64 KB of fast RAM holds the graphics data consumed by later milestones.</summary>
    public byte[] FastRam => _fastRam;

    public byte[] Psram => _psram;

    public void RegisterInto(Tvc256kRegisterFile registers)
    {
        registers.Map(Tvc256kRegisters.REG_MEMORY_P2, ReadP2, WriteP2);
        registers.Map(Tvc256kRegisters.REG_MEMORY_P3, ReadP3, WriteP3);
        registers.Map(Tvc256kRegisters.REG_MEMORY_MAP_8M_P2_LOW, ReadP2PsramLow, WriteP2PsramLow);
        registers.Map(Tvc256kRegisters.REG_MEMORY_MAP_8M_P2_HIGH, ReadP2PsramHigh, WriteP2PsramHigh);
        registers.Map(Tvc256kRegisters.REG_MEMORY_MAP_8M_P3_LOW, ReadP3PsramLow, WriteP3PsramLow);
        registers.Map(Tvc256kRegisters.REG_MEMORY_MAP_8M_P3_HIGH, ReadP3PsramHigh, WriteP3PsramHigh);
        registers.MapReadOnly(Tvc256kRegisters.REG_MEMORY_PSRAM_SIZE_IN_MB, static _ => PsramSizeInMb);
    }

    /// <summary>Human-readable description of the current U2 ($8000-$BFFF) mapping.</summary>
    public string DescribeU2() => Describe(_u2);

    /// <summary>Human-readable description of the current U3 ($C000-$FFFF) mapping.</summary>
    public string DescribeU3() => Describe(_u3);

    private static string Describe(PageState state)
    {
        return state.Mode switch
        {
            PageMode.Disabled => "TVC RAM",
            PageMode.Psram => $"PSRAM page {state.PsramPage}",
            _ => $"fast page {state.FastPage}"
        };
    }

    /// <summary>
    /// Reads a byte at a TVC address in the U2 ($8000-$BFFF) or U3 ($C000-$FFFF) window, following
    /// the currently mapped fast/PSRAM page. Used to fetch REG_FUNCTION_EXECUTE parameters that the
    /// TVC places in mapped card RAM.
    /// </summary>
    public byte ReadMappedByte(int tvcAddress)
    {
        if (tvcAddress >= 0x8000 && tvcAddress < 0xC000)
        {
            return ReadMappedPage(_u2, tvcAddress - 0x8000);
        }

        if (tvcAddress >= 0xC000 && tvcAddress <= 0xFFFF)
        {
            return ReadMappedPage(_u3, tvcAddress - 0xC000);
        }

        return 0xff;
    }

    private byte ReadMappedPage(PageState state, int offset)
    {
        return state.Mode switch
        {
            PageMode.Psram => _psram[(state.PsramPage * PageSize) + offset],
            PageMode.FastRam => _fastRam[(state.FastPage * PageSize) + offset],
            _ => 0xff
        };
    }

    /// <summary>Writes a byte to the U2/U3-mapped page (symmetric to <see cref="ReadMappedByte"/>).</summary>
    public void WriteMappedByte(int tvcAddress, byte value)
    {
        if (tvcAddress >= 0x8000 && tvcAddress < 0xC000)
        {
            WriteMappedPage(_u2, tvcAddress - 0x8000, value);
        }
        else if (tvcAddress >= 0xC000 && tvcAddress <= 0xFFFF)
        {
            WriteMappedPage(_u3, tvcAddress - 0xC000, value);
        }
    }

    private void WriteMappedPage(PageState state, int offset, byte value)
    {
        switch (state.Mode)
        {
            case PageMode.Psram:
                _psram[(state.PsramPage * PageSize) + offset] = value;
                break;
            case PageMode.FastRam:
                _fastRam[(state.FastPage * PageSize) + offset] = value;
                break;
        }
    }

    /// <summary>Installs the U2/U3 memory handlers into the Core according to the current state.</summary>
    public void Attach(PortableTvcMemory memory)
    {
        _memory = memory;
        _u2.HandlerInstalled = false;
        _u3.HandlerInstalled = false;
        UpdateU2Handler();
        UpdateU3Handler();
    }

    public void Detach()
    {
        _memory?.SetU2UserMemoryHandler(null, null);
        _memory?.SetU3UserMemoryHandler(null, null);
        _memory = null;
        _u2.HandlerInstalled = false;
        _u3.HandlerInstalled = false;
    }

    /// <summary>
    /// Restores the power-on paging: U2 = fast page 4, U3 = fast page 5 (so the machine is 64 KB), and
    /// re-syncs the Core handlers. RAM contents are left intact (the TVC re-initialises its own RAM on
    /// reset, and PSRAM survives like the real card's).
    /// </summary>
    public void Reset()
    {
        _u2.Mode = PageMode.FastRam;
        _u2.FastPage = 4;
        _u2.PsramPage = 0;
        _u3.Mode = PageMode.FastRam;
        _u3.FastPage = 5;
        _u3.PsramPage = 0;
        UpdateU2Handler();
        UpdateU3Handler();
    }

    /// <summary>Of the 8 MB of PSRAM, the state holds only the pages in use.</summary>
    public void SyncState(StateArchive archive)
    {
        foreach (PageState state in new[] { _u2, _u3 })
        {
            state.Mode = archive.Sync(state.Mode);
            archive.Sync(ref state.FastPage, 0, FastRamPageCount - 1);
            archive.Sync(ref state.PsramPage, 0, PsramPageCount - 1);
        }

        archive.Sync(_fastRam);
        for (int i = 0; i < PsramPageCount; i++)
        {
            Span<byte> page = _psram.AsSpan(i * PageSize, PageSize);
            if (archive.Sync(!archive.IsLoading && page.ContainsAnyExcept((byte)0)))
            {
                archive.Sync(page);
            }
            else if (archive.IsLoading)
            {
                page.Clear();
            }
        }

        if (archive.IsLoading)
        {
            UpdateU2Handler();
            UpdateU3Handler();
        }
    }

    // --- U2 registers ---

    private byte ReadP2(byte register) => ReadPageSelector(_u2, PsramReadbackP2);

    private void WriteP2(byte register, byte value)
    {
        WritePageSelector(_u2, value);
        UpdateU2Handler();
    }

    private byte ReadP2PsramLow(byte register) => (byte)(_u2.PsramPage & 0xff);

    private void WriteP2PsramLow(byte register, byte value)
    {
        _u2.PsramPage = (_u2.PsramPage & 0x100) | value;
        _u2.Mode = PageMode.Psram;
        UpdateU2Handler();
    }

    private byte ReadP2PsramHigh(byte register) => (byte)((_u2.PsramPage >> 8) & 0x01);

    private void WriteP2PsramHigh(byte register, byte value)
    {
        // Writing the high byte does not start paging; only the low bit is significant.
        _u2.PsramPage = (_u2.PsramPage & 0xff) | ((value & 0x01) << 8);
    }

    // --- U3 registers ---

    private byte ReadP3(byte register) => ReadPageSelector(_u3, PsramReadbackP3);

    private void WriteP3(byte register, byte value)
    {
        WritePageSelector(_u3, value);
        UpdateU3Handler();
    }

    private byte ReadP3PsramLow(byte register) => (byte)(_u3.PsramPage & 0xff);

    private void WriteP3PsramLow(byte register, byte value)
    {
        _u3.PsramPage = (_u3.PsramPage & 0x100) | value;
        _u3.Mode = PageMode.Psram;
        UpdateU3Handler();
    }

    private byte ReadP3PsramHigh(byte register) => (byte)((_u3.PsramPage >> 8) & 0x01);

    private void WriteP3PsramHigh(byte register, byte value)
    {
        _u3.PsramPage = (_u3.PsramPage & 0xff) | ((value & 0x01) << 8);
    }

    // --- shared selector helpers ---

    private static byte ReadPageSelector(PageState state, byte psramReadback)
    {
        return state.Mode switch
        {
            PageMode.Disabled => DisabledSelector,
            PageMode.Psram => psramReadback,
            _ => (byte)state.FastPage
        };
    }

    private static void WritePageSelector(PageState state, byte value)
    {
        if (value == DisabledSelector)
        {
            state.Mode = PageMode.Disabled;
        }
        else
        {
            state.Mode = PageMode.FastRam;
            state.FastPage = value & 0x0f;
        }
    }

    // --- Core handler installation ---

    private void UpdateU2Handler()
    {
        bool shouldInstall = _u2.Mode != PageMode.Disabled;
        if (shouldInstall == _u2.HandlerInstalled)
        {
            return;
        }

        _u2.HandlerInstalled = shouldInstall;
        _memory?.SetU2UserMemoryHandler(
            shouldInstall ? ReadU2 : null,
            shouldInstall ? WriteU2 : null);
    }

    private void UpdateU3Handler()
    {
        bool shouldInstall = _u3.Mode != PageMode.Disabled;
        if (shouldInstall == _u3.HandlerInstalled)
        {
            return;
        }

        _u3.HandlerInstalled = shouldInstall;
        _memory?.SetU3UserMemoryHandler(
            shouldInstall ? ReadU3 : null,
            shouldInstall ? WriteU3 : null);
    }

    private byte ReadU2(ushort pageAddress) => ReadPage(_u2, pageAddress);

    private void WriteU2(ushort pageAddress, byte data) => WritePage(_u2, pageAddress, data);

    private byte ReadU3(ushort pageAddress) => ReadPage(_u3, pageAddress);

    private void WriteU3(ushort pageAddress, byte data) => WritePage(_u3, pageAddress, data);

    private byte ReadPage(PageState state, ushort pageAddress)
    {
        return state.Mode == PageMode.Psram
            ? _psram[(state.PsramPage * PageSize) + pageAddress]
            : _fastRam[(state.FastPage * PageSize) + pageAddress];
    }

    private void WritePage(PageState state, ushort pageAddress, byte data)
    {
        if (state.Mode == PageMode.Psram)
        {
            _psram[(state.PsramPage * PageSize) + pageAddress] = data;
        }
        else
        {
            _fastRam[(state.FastPage * PageSize) + pageAddress] = data;
        }
    }
}
