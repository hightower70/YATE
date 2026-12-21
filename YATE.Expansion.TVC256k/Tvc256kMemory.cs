using YATE.Core.Emulation;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// The memory of the card, in the pages U2 ($8000-$BFFF) and U3 ($C000-$FFFF) of the TVC:
/// <list type="bullet">
/// <item>256 KB of fast RAM, 16 pages of 16 KB, selected by <see cref="Tvc256kRegisters.REG_MEMORY_P2"/>/P3.</item>
/// <item>8 MB of slow PSRAM, 512 pages of 16 KB, selected by the MAP_8M_* register pairs.</item>
/// </list>
/// $FF in a P2/P3 register gives the TVC its own RAM back.
/// <para>
/// The TVC cannot reach the PSRAM directly. The card has two more pages of fast RAM, 16 for U2 and 17 for U3. It copies the
/// selected PSRAM page into them, and back when another PSRAM page is selected. Until then the PSRAM has the old content.
/// </para>
/// </summary>
internal sealed class Tvc256kMemory : IPortableTvcState
{
    public const int PageSize = 16 * 1024;
    public const int FastRamSize = FastRamPageCount * PageSize;
    public const int PsramSize = PsramPageCount * PageSize;

    private const int FastRamPageCount = 16;
    private const int PsramPageCount = 512;
    private const int PsramSizeInMb = 8;
    private const int NoPage = 0xffff;
    private const byte Disabled = 0xff;

    /// <summary>What the TVC sees at $8000 or $C000.</summary>
    private sealed class Window(byte powerOnPage, byte psramWindowPage)
    {
        public byte Page;
        public int PsramPage = NoPage;
        public int NextPsramPage;
        public bool IsAttached;

        public byte PowerOnPage => powerOnPage;
        public byte PsramWindowPage => psramWindowPage;
    }

    private readonly byte[] _ram = new byte[(FastRamPageCount + 2) * PageSize];
    private readonly byte[] _psram = new byte[PsramSize];
    private readonly Window _u2 = new(4, 16);
    private readonly Window _u3 = new(5, 17);

    private PortableTvcMemory? _memory;

    /// <summary>The fast RAM and after it the two pages for the PSRAM.</summary>
    public byte[] Ram => _ram;

    public byte[] Psram => _psram;

    public void RegisterInto(Tvc256kRegisterFile registers)
    {
        MapWindow(_u2, Tvc256kRegisters.REG_MEMORY_P2, Tvc256kRegisters.REG_MEMORY_MAP_8M_P2_LOW, Tvc256kRegisters.REG_MEMORY_MAP_8M_P2_HIGH);
        MapWindow(_u3, Tvc256kRegisters.REG_MEMORY_P3, Tvc256kRegisters.REG_MEMORY_MAP_8M_P3_LOW, Tvc256kRegisters.REG_MEMORY_MAP_8M_P3_HIGH);
        registers.MapReadOnly(Tvc256kRegisters.REG_MEMORY_PSRAM_SIZE_IN_MB, static _ => PsramSizeInMb);

        void MapWindow(Window window, byte page, byte psramLow, byte psramHigh)
        {
            registers.Map(page, _ => window.Page, (_, value) =>
            {
                window.Page = value == Disabled ? Disabled : (byte)(value & 0x0f);
                UpdateHandlers();
            });
            registers.Map(psramLow, _ => (byte)window.PsramPage, (_, value) =>
            {
                window.NextPsramPage = (window.NextPsramPage & 0x100) | value;
                MapPsram(window);
            });
            registers.Map(
                psramHigh, _ => (byte)(window.PsramPage >> 8), (_, value) => window.NextPsramPage = (window.NextPsramPage & 0xff) | ((value & 1) << 8));
        }
    }

    /// <summary>Human-readable description of the current U2 ($8000-$BFFF) mapping.</summary>
    public string DescribeU2() => Describe(_u2);

    /// <summary>Human-readable description of the current U3 ($C000-$FFFF) mapping.</summary>
    public string DescribeU3() => Describe(_u3);

    private static string Describe(Window window) =>
        window.Page == Disabled ? "TVC RAM"
        : window.Page == window.PsramWindowPage ? $"PSRAM page {window.PsramPage}"
        : $"fast page {window.Page}";

    /// <summary>
    /// Where the parameters of a function are in <see cref="Ram"/>, or -1 if there is no memory of the card in that window.
    /// The parameters may go on in the next page of the card, which is not what the TVC sees after the window.
    /// </summary>
    public int GetParameterAddress(byte parameterStart)
    {
        byte page = (parameterStart < 0x80 ? _u2 : _u3).Page;

        return page == Disabled ? -1 : (page * PageSize) + ((parameterStart & 0x7f) * 128);
    }

    /// <summary>Installs the U2/U3 memory handlers into the Core according to the current state.</summary>
    public void Attach(PortableTvcMemory memory)
    {
        _memory = memory;
        _u2.IsAttached = false;
        _u3.IsAttached = false;
        UpdateHandlers();
    }

    public void Detach()
    {
        _memory?.SetU2UserMemoryHandler(null, null);
        _memory?.SetU3UserMemoryHandler(null, null);
        _memory = null;
    }

    /// <summary>The state after power-on: the pages 4 and 5 are in use, so that even a 32 KB machine has 64 KB.</summary>
    public void PowerOn()
    {
        Array.Clear(_ram);
        Array.Clear(_psram);
        foreach (Window window in new[] { _u2, _u3 })
        {
            window.Page = window.PowerOnPage;
            window.PsramPage = NoPage;
            window.NextPsramPage = 0;
        }

        UpdateHandlers();
    }

    /// <summary>Of the 8 MB of PSRAM, the state holds only the pages in use.</summary>
    public void SyncState(StateArchive archive)
    {
        foreach (Window window in new[] { _u2, _u3 })
        {
            archive.Sync(ref window.Page);
            archive.Sync(ref window.PsramPage, 0, NoPage);
            archive.Sync(ref window.NextPsramPage, 0, PsramPageCount - 1);
            if ((window.Page >= FastRamPageCount && window.Page != window.PsramWindowPage && window.Page != Disabled) ||
                (window.PsramPage >= PsramPageCount && window.PsramPage != NoPage))
            {
                throw new InvalidDataException("The saved state has a memory page that the TVC256k++ does not have.");
            }
        }

        archive.Sync(_ram);
        for (int i = 0; i < PsramPageCount; i++)
        {
            Span<byte> page = GetPsramPage(i);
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
            UpdateHandlers();
        }
    }

    private void MapPsram(Window window)
    {
        if (window.PsramPage != window.NextPsramPage)
        {
            Span<byte> copy = _ram.AsSpan(window.PsramWindowPage * PageSize, PageSize);
            if (window.PsramPage != NoPage)
            {
                copy.CopyTo(GetPsramPage(window.PsramPage));
            }

            GetPsramPage(window.NextPsramPage).CopyTo(copy);
            window.PsramPage = window.NextPsramPage;
        }

        window.Page = window.PsramWindowPage;
        UpdateHandlers();
    }

    private Span<byte> GetPsramPage(int page) => _psram.AsSpan(page * PageSize, PageSize);

    private void UpdateHandlers()
    {
        if (_memory is null)
        {
            return;
        }

        if (_u2.IsAttached != (_u2.Page != Disabled))
        {
            _u2.IsAttached = !_u2.IsAttached;
            _memory.SetU2UserMemoryHandler(_u2.IsAttached ? ReadU2 : null, _u2.IsAttached ? WriteU2 : null);
        }

        if (_u3.IsAttached != (_u3.Page != Disabled))
        {
            _u3.IsAttached = !_u3.IsAttached;
            _memory.SetU3UserMemoryHandler(_u3.IsAttached ? ReadU3 : null, _u3.IsAttached ? WriteU3 : null);
        }
    }

    private byte ReadU2(ushort pageAddress) => _ram[(_u2.Page * PageSize) + pageAddress];
    private void WriteU2(ushort pageAddress, byte data) => _ram[(_u2.Page * PageSize) + pageAddress] = data;
    private byte ReadU3(ushort pageAddress) => _ram[(_u3.Page * PageSize) + pageAddress];
    private void WriteU3(ushort pageAddress, byte data) => _ram[(_u3.Page * PageSize) + pageAddress] = data;
}
