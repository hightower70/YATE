using System.Text;
using Xunit;
using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.States;

namespace YATE.Tests;

/// <summary>
/// WinTVC's snapshots (.tvs). There is no WinTVC here, so the files are made from FreeTVC's description of the layout:
/// from a running machine, which another machine must continue, and by hand for what YATE does not make itself.
/// </summary>
public sealed class WinTvcSnapshotTests : IDisposable
{
    private readonly TvcMachine _machine = new();

    public void Dispose() => _machine.Dispose();

    [Fact]
    public void A_snapshot_of_a_running_program_continues_on_another_machine()
    {
        _machine.PowerOn();
        using var folder = new TemporaryFolder();
        _machine.LoadBasic(folder.Write("count.bas", "10 CLS\n20 FOR I=1 TO 9000:PRINT I;:NEXT\n"));
        _machine.Type(KeyboardText.Parse("RUN\n"));

        _machine.Session.RunFrames(25);
        PortableTvcCore saved = _machine.Core;
        byte[] file = Write(saved);

        using var other = new TvcMachine();
        other.PowerOn();
        other.Session.LoadWinTvcSnapshot(file);
        PortableTvcCore loaded = other.Core;
        Assert.Equal(saved.Cpu.Registers.PC, loaded.Cpu.Registers.PC);
        Assert.Equal(saved.Cpu.Registers.SP, loaded.Cpu.Registers.SP);
        Assert.Equal((saved.Cpu.Registers.AF, saved.Cpu.Registers._HL_, saved.Cpu.Registers.IY), (loaded.Cpu.Registers.AF, loaded.Cpu.Registers._HL_, loaded.Cpu.Registers.IY));
        Assert.Equal((saved.Cpu.IFF1, saved.Cpu.IM), (loaded.Cpu.IFF1, loaded.Cpu.IM));
        foreach (ushort port in new ushort[] { 0x00, 0x02, 0x03, 0x05, 0x06, 0x60, 0x61, 0x62, 0x63 })
        {
            Assert.Equal(saved.Ports.GetLastWrittenValue(port), loaded.Ports.GetLastWrittenValue(port));
        }

        Assert.Equal(saved.Video.M6845Registers.Take(16), loaded.Video.M6845Registers.Take(16));
        for (TvcBank bank = TvcBank.U0; bank <= TvcBank.Vid0; bank++)
        {
            Assert.True(Bank(saved, bank).SequenceEqual(Bank(loaded, bank)), $"{bank} differs");
        }

        Assert.Equal(_machine.ReadTextScreen(), other.ReadTextScreen());
        string before = string.Concat(other.ReadTextScreen());
        other.Session.RunFrames(50);
        Assert.NotEqual(before, string.Concat(other.ReadTextScreen())); // the program goes on counting
        Assert.Matches(@"\d{3,}", string.Concat(other.ReadTextScreen()));
    }

    [Fact]
    public void On_a_64k_plus_both_video_banks_from_the_shown_one_are_taken()
    {
        using var plus = new TvcMachine(model: PortableTvcHardwareVersion.Tvc64kPlus);
        plus.PowerOn();
        byte[] file = Write(plus.Core);
        file[VideoAt + 0x10] = 0xbe;
        file[VideoAt + 0x4000 + 0x20] = 0xef;
        file[CpuAt + 0x0e] = 0x34; // PC
        file[CpuAt + 0x0f] = 0x12;
        file[CpuAt + 0x1c] = 2; // IM 2

        plus.Session.LoadWinTvcSnapshot(file);
        int shown = plus.Core.Memory.VisibleVideoPage;
        Assert.Equal(0xbe, plus.Core.Memory.Peek(new TvcAddress(0x10, TvcBank.Vid0 + shown)));
        Assert.Equal(0xef, plus.Core.Memory.Peek(new TvcAddress(0x20, TvcBank.Vid0 + shown + 1)));
        Assert.Equal(0x1234, plus.Core.Cpu.Registers.PC);
        Assert.Equal(YATE.Emulator.Z80CPU.Z80.IMMode.IM2, plus.Core.Cpu.IM);
    }

    [Fact]
    public void Other_files_are_refused_and_the_machine_is_left_alone()
    {
        _machine.PowerOn();
        byte[] file = Write(_machine.Core);
        ushort pc = _machine.Core.Cpu.Registers.PC;

        Assert.Contains("99375", Assert.Throws<InvalidDataException>(() => _machine.Session.LoadWinTvcSnapshot(file[..^1])).Message);
        file[0x0016b] = (byte)'X';
        Assert.Contains("IOIN", Assert.Throws<InvalidDataException>(() => _machine.Session.LoadWinTvcSnapshot(file)).Message);
        Assert.Equal(pc, _machine.Core.Cpu.Registers.PC);
    }

    // --- A .tvs file, as FreeTVC describes WinTVC 1.4.1's ------------------------------------------

    private const int CpuAt = 0x00004 + 4;
    private const int VideoAt = 0x10273 + 4;

    private static IEnumerable<byte> Bank(PortableTvcCore core, TvcBank bank) =>
        Enumerable.Range(0, 0x4000).Select(offset => core.Memory.Peek(new TvcAddress((ushort)offset, bank)));

    /// <summary>The machine's state in WinTVC's layout; sections WinTVC writes but does not read stay zero.</summary>
    internal static byte[] Write(PortableTvcCore core)
    {
        byte[] file = new byte[WinTvcSnapshot.Length];
        foreach ((int at, string tag) in new[]
                 {
                     (0x00000, "TS01"), (0x00004, "CPU "), (0x00063, "IOUT"), (0x0016b, "IOIN"), (0x0026f, "BRAM"), (0x10273, "VRAM"),
                     (0x18277, "CRTC"), (0x182e7, "EVTS"), (0x18413, "IRQ ")
                 })
        {
            Encoding.ASCII.GetBytes(tag).CopyTo(file, at);
        }

        var r = core.Cpu.Registers;
        ushort[] words = [r.AF, r.BC, r.DE, r.HL, r.IX, r.IY, r.SP, r.PC, r._AF_, r._BC_, r._DE_, r._HL_];
        for (int i = 0; i < words.Length; i++)
        {
            BitConverter.TryWriteBytes(file.AsSpan(CpuAt + 2 * i), words[i]);
        }

        file[CpuAt + 0x18] = r.I;
        file[CpuAt + 0x19] = r.R;
        file[CpuAt + 0x1a] = core.Cpu.IFF1;
        file[CpuAt + 0x1b] = core.Cpu.IFF2;
        file[CpuAt + 0x1c] = (byte)core.Cpu.IM;
        for (int port = 0; port < 0x100; port++)
        {
            file[0x00063 + 4 + port] = core.Ports.GetLastWrittenValue((ushort)port);
        }

        for (int bank = 0; bank < 4; bank++)
        {
            Bank(core, TvcBank.U0 + bank).ToArray().CopyTo(file, 0x0026f + 4 + bank * 0x4000);
        }

        int shown = Math.Max(0, core.Memory.VisibleVideoPage);
        Bank(core, TvcBank.Vid0 + shown).ToArray().CopyTo(file, VideoAt);
        core.Video.M6845Registers.AsSpan(0, 16).CopyTo(file.AsSpan(0x18277 + 4 + 0x48));
        return file;
    }
}
