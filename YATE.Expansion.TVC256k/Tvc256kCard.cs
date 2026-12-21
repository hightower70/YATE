using System;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// TVC256k++ card. Bridges the TVC IO ports to the card register file and serves the card's
/// IO ROM window. The functional co-processor behaviour is implemented by the register handlers
/// that the individual subsystems install into <see cref="Tvc256kRegisterFile"/>.
/// </summary>
/// <remarks>
/// Card memory window ($C000-$DFFF, 8 KB, <c>pageAddress</c> 0x0000..0x1FFF):
///  - 0x0000..0x17FF (6 KB): banked ROM. The IO ROM image is two 6 KB banks; the active bank is
///    selected by <see cref="Tvc256kRegisters.REG_MEMORY_ROM_PAGE"/> ($B7). Both banks share the
///    bank-switch trampoline the firmware places at the top of the window ($D7F0).
///  - 0x1800..0x1FFF (2 KB): IO RAM used by the firmware for its variables and for the MSC_CMD
///    parameter passing ($D900 input / $DA00 output).
/// </remarks>
internal sealed class Tvc256kCard : IPortableTvcCard, IPortableTvcPagedMemory, IPortableTvcState
{
    private const int WindowSize = 8 * 1024;
    private const int RomBankSize = 6 * 1024;   // 0x1800
    private const int IoRamSize = 2 * 1024;
    private const int IoRamBase = WindowSize - IoRamSize; // 0x1800

    private const string RomResourceName = "YATE.Expansion.TVC256k.Resources.tvc256kpp.bin";

    private readonly Tvc256kRegisterFile _registers;
    private readonly byte[] _rom;
    private readonly byte[] _ioRam = new byte[IoRamSize];

    private int _romBank;

    public Tvc256kCard(Tvc256kRegisterFile registers, string romFileName, IExpansionFileSystem fileSystem)
    {
        _registers = registers;

        _rom = LoadRom(romFileName, fileSystem);

        _registers.Map(Tvc256kRegisters.REG_MEMORY_ROM_PAGE, ReadRomPage, WriteRomPage);
    }

    /// <summary>The 2 KB IO RAM ($D800-$DFFF) shared with the co-processor for parameter passing.</summary>
    public byte[] IoRam => _ioRam;

    /// <summary>The currently selected IO ROM bank (0 or 1).</summary>
    public int RomBank => _romBank;

    /// <summary>
    /// Invoked on <see cref="Reset"/> so the expansion can restore its subsystems (video, sound,
    /// memory, graphics, files) to their power-on state. Set by the owning expansion.
    /// </summary>
    public Action? OnReset { get; set; }

    public ReadOnlySpan<byte> Rom => _rom;
    public int PageCount => _rom.Length / RomBankSize;
    public int PageIndex => _romBank;

    public byte MemoryRead(ushort pageAddress) => PeekPage(_romBank, pageAddress);

    public byte PeekPage(int page, ushort pageAddress)
    {
        if (pageAddress >= IoRamBase && pageAddress < WindowSize)
        {
            return _ioRam[pageAddress - IoRamBase];
        }

        // pageAddress is in the ROM region (0x0000..0x17FF) here; RomBankSize (6 KB) is not a
        // power of two, so it must be added, not masked.
        int offset = (page * RomBankSize) + pageAddress;
        return offset < _rom.Length ? _rom[offset] : (byte)0xff;
    }

    public void MemoryWrite(ushort pageAddress, byte data)
    {
        if (pageAddress >= IoRamBase && pageAddress < WindowSize)
        {
            _ioRam[pageAddress - IoRamBase] = data;
        }
    }

    public void PortRead(ushort address, ref byte data)
    {
        data = _registers.PortRead(address & 0x0f);
    }

    public void PortWrite(ushort address, byte data)
    {
        _registers.PortWrite(address & 0x0f, data);
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        // not needed for the memory milestone
    }

    public void Reset()
    {
        // Bring the whole card back to its power-on state: the port register selection, the IO ROM
        // bank, and (via OnReset) every subsystem's registers and buffers.
        _registers.ResetContexts();
        _romBank = 0;
        OnReset?.Invoke();
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(_ioRam);
        archive.Sync(ref _romBank, 0, 1);
    }

    public byte GetId()
    {
        // The card is located by its IO ROM signature, not by the 2-bit slot id; report the
        // neutral value so it does not masquerade as another known card type.
        return 0x03;
    }

    private byte ReadRomPage(byte register) => (byte)_romBank;

    private void WriteRomPage(byte register, byte value)
    {
        // Only the low bit selects the bank; the upper 7 bits are zeroed once the (real) paging
        // completes. On hardware the switch is delayed like PSRAM, but the firmware always writes
        // then polls this register for the new value, and the bank-switch trampoline is byte
        // identical in both banks, so switching instantly here is functionally equivalent.
        _romBank = value & 0x01;
    }

    private static byte[] LoadRom(string romFileName, IExpansionFileSystem fileSystem)
    {
        if (!string.IsNullOrWhiteSpace(romFileName) && fileSystem.FileExists(romFileName))
        {
            return fileSystem.ReadAllBytes(romFileName);
        }

        using Stream? stream = typeof(Tvc256kCard).Assembly.GetManifestResourceStream(RomResourceName);
        if (stream is null)
        {
            byte[] empty = new byte[RomBankSize];
            Array.Fill(empty, (byte)0xff);
            return empty;
        }

        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }
}
