using System.Buffers.Binary;
using System.Text;
using YATE.Core.Emulation.Debugging;
using YATE.Emulator.Z80CPU;

namespace YATE.Core.Emulation.States;

/// <summary>
/// Reads WinTVC 1.4.1's snapshots (<c>.tvs</c>), as FreeTVC does from its description of the format: fixed sections with
/// four-letter tags in a file of exactly 99 375 bytes. They hold the Z80, the last value written to each port, the
/// 64 KiB of RAM, 32 KiB of video memory from the shown bank on, and the 6845's registers. They hold no model, ROM, card,
/// disk or cartridge, and no beam position, so the machine keeps its own and starts the picture at a frame's start; a
/// pending interrupt is not taken over. On a 64k+ the two video banks after the shown one's next are lost.
/// </summary>
public static class WinTvcSnapshot
{
    public const string Extension = ".tvs";
    public const int Length = 0x1842F;

    private const int CpuAt = 0x00004 + 4;
    private const int PortsAt = 0x00063 + 4;
    private const int RamAt = 0x0026F + 4;
    private const int VideoAt = 0x10273 + 4;
    private const int CrtcAt = 0x18277 + 4;
    private const int CrtcRegisters = 0x48; // R0-R15 as written, after WinTVC's decoded fields
    private const int BankLength = 0x4000;

    private static readonly (int At, string Tag)[] s_sections =
    [
        (0x00000, "TS01"), (0x00004, "CPU "), (0x00063, "IOUT"), (0x0016B, "IOIN"), (0x0026F, "BRAM"), (0x10273, "VRAM"),
        (0x18277, "CRTC"), (0x18413, "IRQ ")
    ];

    // As WinTVC's loader replays them: memory paging, video paging and mode first, then palette, border and sound.
    private static readonly byte[] s_ports = [0x02, 0x03, 0x0c, 0x0d, 0x0e, 0x0f, 0x06, 0x60, 0x61, 0x62, 0x63, 0x00, 0x04, 0x05];

    /// <summary>Null if the bytes are a WinTVC snapshot, otherwise why not.</summary>
    public static string? Check(ReadOnlySpan<byte> file)
    {
        if (file.Length != Length)
        {
            return $"It is not a WinTVC snapshot: it has {file.Length} bytes, a .tvs file {Length}.";
        }

        foreach ((int at, string tag) in s_sections)
        {
            if (!file.Slice(at, 4).SequenceEqual(Encoding.ASCII.GetBytes(tag)))
            {
                return $"It is not a WinTVC snapshot: there is no {tag.Trim()} section.";
            }
        }

        return null;
    }

    /// <summary>Switches the machine off and on and takes the snapshot's state. Call it with the machine stopped.</summary>
    /// <exception cref="InvalidDataException">The file is not a WinTVC snapshot; the machine is as it was.</exception>
    public static void Load(PortableTvcCore core, ReadOnlySpan<byte> file)
    {
        if (Check(file) is { } error)
        {
            throw new InvalidDataException(error);
        }

        ReadOnlySpan<byte> cpu = file.Slice(CpuAt, 0x5b);
        ReadOnlySpan<byte> ports = file.Slice(PortsAt, 0x100);
        ReadOnlySpan<byte> crtc = file.Slice(CrtcAt + CrtcRegisters, 16);

        core.ColdReset();
        PortableTvcMemory memory = core.Memory;
        for (int bank = 0; bank < 4; bank++)
        {
            ReadOnlySpan<byte> ram = file.Slice(RamAt + bank * BankLength, BankLength);
            for (int offset = 0; offset < BankLength; offset++)
            {
                memory.Poke(new TvcAddress((ushort)offset, TvcBank.U0 + bank), ram[offset]);
            }
        }

        foreach (byte port in s_ports)
        {
            core.Ports.Write(port, ports[port]);
        }

        for (byte register = 0; register < 16; register++)
        {
            core.Ports.Write(0x70, register);
            core.Ports.Write(0x71, crtc[register]);
        }

        core.Ports.Write(0x70, ports[0x70]);

        // The shown video bank, and on a 64k+ the one after it.
        int banks = memory.HardwareVersion == PortableTvcHardwareVersion.Tvc64kPlus ? PortableTvcMemory.VideoPageCount : 1;
        int shown = Math.Max(0, memory.VisibleVideoPage);
        for (int half = 0; half < 2 && shown + half < banks; half++)
        {
            ReadOnlySpan<byte> video = file.Slice(VideoAt + half * BankLength, BankLength);
            for (int offset = 0; offset < BankLength; offset++)
            {
                memory.Poke(new TvcAddress((ushort)offset, TvcBank.Vid0 + shown + half), video[offset]);
            }
        }

        Z80 z80 = core.Cpu;
        Z80Registers r = z80.Registers;
        r.AF = Word(cpu, 0x00);
        r.BC = Word(cpu, 0x02);
        r.DE = Word(cpu, 0x04);
        r.HL = Word(cpu, 0x06);
        r.IX = Word(cpu, 0x08);
        r.IY = Word(cpu, 0x0a);
        r.SP = Word(cpu, 0x0c);
        r.PC = Word(cpu, 0x0e); // a halted CPU keeps PC on the HALT, so it halts again
        r._AF_ = Word(cpu, 0x10);
        r._BC_ = Word(cpu, 0x12);
        r._DE_ = Word(cpu, 0x14);
        r._HL_ = Word(cpu, 0x16);
        r.I = cpu[0x18];
        r.R = cpu[0x19];
        r.WZ = 0;
        z80.IFF1 = cpu[0x1a] != 0 ? (byte)1 : (byte)0;
        z80.IFF2 = cpu[0x1b] != 0 ? (byte)1 : (byte)0;
        z80.IM = (Z80.IMMode)Math.Min(cpu[0x1c], (byte)2);
        z80.Halted = false;
    }

    private static ushort Word(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes[at..]);
}
