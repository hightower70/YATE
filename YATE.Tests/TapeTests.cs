using YATE.Automation;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Debugging;
using YATE.Core.Emulation.Files;
using Xunit;

namespace YATE.Tests;

/// <summary>The ROM's own tape routines read and write the signal.</summary>
public sealed class TapeTests
{
    private const int MaxFrames = 60 * 50;
    private const ushort BasicProgram = 0x19ef;

    [Theory]
    [InlineData(PortableTvcRomVersion.Basic12, false, false)]
    [InlineData(PortableTvcRomVersion.Basic22, false, false)]
    [InlineData(PortableTvcRomVersion.Basic22, false, true)]
    [InlineData(PortableTvcRomVersion.Basic22, true, false)]
    public void The_rom_loads_a_program_from_the_tape(PortableTvcRomVersion rom, bool asWav, bool stretching)
    {
        byte[] program = CreateProgram();
        Assert.True(program.Length > 256); // more than one sector
        TapeSignal signal = PortableTvcTapeFile.FromCas("hello", PortableTvcCasWriter.Wrap(program, autoStart: false));
        if (asWav)
        {
            signal = PortableTvcTapeFile.FromWav("hello", PortableTvcTapeFile.ToWav(signal));
        }

        using var machine = new TvcMachine(rom);
        machine.Core.ClockStretchingEnabled = stretching;
        machine.Core.Tape.Insert(signal);
        Load(machine);

        Assert.Contains("HELLO", Screen(machine));
        Assert.Equal(program, ReadMemory(machine, program.Length));
        Type(machine, "RUN\n", 50);
        Assert.Contains(machine.ReadTextScreen(), row => row.Trim() == "42");
    }

    [Fact]
    public void The_rom_saves_to_the_tape_and_loads_it_again()
    {
        using var machine = new TvcMachine();
        Type(machine, "10 PRINT 6*7\n", 10);
        machine.Core.Tape.Record();
        Type(machine, "SAVE \"REC\"\n", 0);
        RunWhile(machine, () => !machine.Core.Tape.IsMotorOn);
        RunWhileMotorTurns(machine);
        TapeSignal recording = Assert.IsType<TapeSignal>(machine.Core.Tape.GetRecording("rec"));
        machine.Core.Tape.Stop();
        byte[] program = ReadMemory(machine, 10); // one line and the end of the program
        TapeSignal expected = PortableTvcTapeFile.FromCas("rec", PortableTvcCasWriter.Wrap(program, autoStart: false));
        Assert.Equal(GetPeriods(expected), GetPeriods(recording));

        using var other = new TvcMachine();
        other.Core.Tape.Insert(PortableTvcTapeFile.FromWav("rec", PortableTvcTapeFile.ToWav(recording)));
        Load(other);
        Type(other, "RUN\n", 50);

        Assert.Contains("REC", Screen(other));
        Assert.Contains(other.ReadTextScreen(), row => row.Trim() == "42");
    }

    [Fact]
    public void A_damaged_tape_gives_an_error()
    {
        byte[] program = CreateProgram();
        uint[] runs = PortableTvcTapeFile.FromCas("hello", PortableTvcCasWriter.Wrap(program, autoStart: false)).Runs.ToArray();
        int bit = runs.Length - 400; // the high half of a bit in the last sector
        (runs[bit], runs[bit + 1]) = runs[bit] < 700 ? (862u, 863u) : (606u, 606u);
        using var machine = new TvcMachine();
        machine.Core.Tape.Insert(new TapeSignal("damaged", runs));
        Load(machine);

        Assert.Contains("HELLO", Screen(machine));
        Assert.Contains("***", Screen(machine));
        Assert.NotEqual(program, ReadMemory(machine, program.Length));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)] // cas2ttp writes 257 bytes into a full sector
    public void Ttp_files_give_the_same_signal_as_cas_files(int extra)
    {
        byte[] program = Enumerable.Range(0, 600).Select(i => (byte)(i * 7)).ToArray();
        byte[] cas = PortableTvcCasWriter.Wrap(program);
        TapeSignal expected = PortableTvcTapeFile.FromCas("game", cas);
        var file = new List<byte>("TTP0"u8.ToArray());
        file.AddRange(CreateTtpBlock(0xff, [4, .. "GAME"u8, .. cas[128..144]], 0, 0));
        file.AddRange(CreateTtpBlock(0x00, program, 1, extra));

        Assert.Equal(expected.Runs, PortableTvcTapeFile.FromTtp("game", file.ToArray()).Runs);
        file[^300] ^= 1;
        Assert.Throws<InvalidDataException>(() => PortableTvcTapeFile.FromTtp("game", file.ToArray()));
    }

    [Fact]
    public void Wav_files_keep_the_time_of_every_period()
    {
        TapeSignal signal = PortableTvcTapeFile.FromCas("hello", PortableTvcCasWriter.Wrap(new byte[50]));
        TapeSignal read = PortableTvcTapeFile.FromWav("hello", PortableTvcTapeFile.ToWav(signal));

        Assert.Equal(signal.Runs.Count, read.Runs.Count);
        for (int i = 1; i + 2 < signal.Runs.Count; i++)
        {
            // The ROM measures from an edge to the next one of the same kind.
            Assert.InRange((long)read.Runs[i] + read.Runs[i + 1] - signal.Runs[i] - signal.Runs[i + 1], -20, 20);
        }

        Assert.Throws<InvalidDataException>(() => PortableTvcTapeFile.FromWav("x", new byte[100]));
        Assert.Throws<InvalidDataException>(() => PortableTvcTapeFile.FromCas("x", new byte[200]));
    }

    [Fact]
    public void Going_back_moves_the_tape_too()
    {
        using var machine = new TvcMachine();
        machine.Session.History.IsEnabled = true;
        machine.Core.Tape.Insert(PortableTvcTapeFile.FromCas("hello", PortableTvcCasWriter.Wrap(CreateProgram(), autoStart: false)));
        Type(machine, "LOAD\n", 150);
        ulong clock = machine.Session.History.Position;
        ulong position = machine.Core.Tape.Position;
        Assert.InRange(position, 1ul, machine.Core.Tape.Signal!.Length - 1);
        machine.Session.RunFrames(100);
        Assert.True(machine.Core.Tape.Position > position);

        machine.Session.GoTo(clock);
        Assert.Equal(position, machine.Core.Tape.Position);
        RunWhileMotorTurns(machine);
        Assert.Contains("HELLO", Screen(machine));
    }

    /// <summary>1, 0, L(eader) or S(ync) for each period, without the silence.</summary>
    private static string GetPeriods(TapeSignal signal)
    {
        var periods = new System.Text.StringBuilder();
        for (int i = 1; i + 1 < signal.Runs.Count; i += 2)
        {
            double microseconds = (signal.Runs[i] + signal.Runs[i + 1]) / 3.125;
            periods.Append(microseconds switch { < 429 => "1", < 511 => "L", < 644 => "0", < 1000 => "S", _ => string.Empty });
        }

        return periods.ToString();
    }

    private static byte[] CreateProgram()
    {
        var program = PortableTvcBasicProgram.Tokenize($"10 PRINT 6*7\n20 REM {new string('X', 200)}\n30 REM {new string('Y', 200)}\n");

        return program.Data.AsSpan(0, program.Length).ToArray();
    }

    /// <summary>Written apart from the emulator's own code, with the usual form of the checksum: CCITT with turned bytes.</summary>
    private static byte[] CreateTtpBlock(byte type, byte[] data, int firstSector, int extra)
    {
        int sectors = (data.Length + 255) / 256;
        var block = new List<byte> { 0, 0x6a, type, 0x11, 0, (byte)sectors };
        int from = 1;
        for (int i = 0; i < sectors; i++)
        {
            byte[] sector = data.Skip(i * 256).Take(256).ToArray();
            block.AddRange([(byte)(firstSector + i), (byte)sector.Length, .. sector]);
            if (sector.Length == 256 && extra == 1)
            {
                block.Add(data[(i + 1) * 256]);
            }

            block.Add((byte)(type == 0 && i == sectors - 1 ? 0xff : 0));
            int crc = 0;
            foreach (byte value in block.Skip(from))
            {
                crc ^= Enumerable.Range(0, 8).Sum(bit => ((value >> bit) & 1) << (7 - bit)) << 8;
                for (int bit = 0; bit < 8; bit++)
                {
                    crc = (crc & 0x8000) != 0 ? ((crc << 1) ^ 0x1021) & 0xffff : crc << 1;
                }
            }

            block.AddRange([(byte)crc, (byte)(crc >> 8)]);
            from = block.Count;
        }

        return block.ToArray();
    }

    private static void Load(TvcMachine machine)
    {
        Type(machine, "LOAD\n", 25);
        RunWhileMotorTurns(machine);
    }

    /// <summary>The ROM also stops the motor for a moment between two blocks.</summary>
    private static void RunWhileMotorTurns(TvcMachine machine)
    {
        int stoppedFrames = 0;
        RunWhile(machine, () => (stoppedFrames = machine.Core.Tape.IsMotorOn ? 0 : stoppedFrames + 1) < 50);
    }

    private static void RunWhile(TvcMachine machine, Func<bool> condition)
    {
        for (int i = 0; condition(); i++)
        {
            Assert.True(i < MaxFrames, Screen(machine));
            machine.Session.RunFrames(1);
        }
    }

    private static void Type(TvcMachine machine, string text, int framesAfter)
    {
        machine.Type(KeyboardText.Parse(text));
        if (framesAfter > 0)
        {
            machine.Session.RunFrames(framesAfter);
        }
    }

    private static byte[] ReadMemory(TvcMachine machine, int length) =>
        Enumerable.Range(BasicProgram, length).Select(address => machine.Core.Memory.Peek(new TvcAddress((ushort)address))).ToArray();

    private static string Screen(TvcMachine machine) => string.Join('\n', machine.ReadTextScreen());
}
