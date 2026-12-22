using Xunit;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Files;
using YATE.Core.Emulation.Files.TapeDecoding;

namespace YATE.Tests;

/// <summary>The tape container: programs found in the sound of a tape, and written as CAS, TTP and WAV files.</summary>
public sealed class TapeDecoderTests
{
    private static TapeProgram MakeProgram(string name, int length, byte type = 0x01, int seed = 1)
    {
        var random = new Random(seed);
        byte[] data = new byte[length];
        random.NextBytes(data);
        byte[] header = new byte[16];
        header[1] = type;
        header[4] = 0xff;

        return TapeProgram.Create(name, header, data, isCopyProtected: false);
    }

    private static short[] Record(params TapeProgram[] programs) =>
        PortableTvcTapeFile.ReadSamplesForDecoding(PortableTvcTapeFile.ToWav(PortableTvcTapeFile.FromPrograms("test", programs)));

    private static void AssertSame(TapeProgram expected, TapeProgram actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.ProgramHeader, actual.ProgramHeader);
        Assert.Equal(expected.Data, actual.Data);
        Assert.False(actual.HasChecksumError);
    }

    [Theory]
    [InlineData(TapeFilter.Strong)]
    [InlineData(TapeFilter.Fast)]
    [InlineData(TapeFilter.None)]
    public void Programs_are_found_in_a_recording(TapeFilter filter)
    {
        TapeProgram first = MakeProgram("FIRST", 1000), second = MakeProgram("SECOND", 300, type: 0, seed: 2);

        IReadOnlyList<TapeProgram> found = TapeDecoder.Decode(Record(first, second), filter);

        Assert.Equal(2, found.Count);
        AssertSame(first, found[0]);
        AssertSame(second, found[1]);
        Assert.True(found[1].Position > found[0].Position);
        Assert.Equal("ASCII", found[1].TypeName);
    }

    [Fact]
    public void A_quiet_noisy_and_slower_tape_is_read()
    {
        TapeProgram program = MakeProgram("NOISY", 2000);
        short[] clean = Record(program);
        var random = new Random(7);
        // 4 % slower, a fifth as loud, with hum and noise
        int count = (int)(clean.Length * 1.04);
        short[] samples = new short[count];
        for (int i = 0; i < count; i++)
        {
            double position = i / 1.04;
            int index = Math.Min((int)position, clean.Length - 2);
            double value = clean[index] + (clean[index + 1] - clean[index]) * (position - index);
            value = value / 5 + 600 * Math.Sin(2 * Math.PI * 50 * i / 44100.0) + (random.NextDouble() - 0.5) * 800;
            samples[i] = (short)Math.Clamp(value, short.MinValue, short.MaxValue);
        }

        IReadOnlyList<TapeProgram> found = TapeDecoder.Decode(samples, TapeFilter.Strong);

        AssertSame(program, Assert.Single(found));
    }

    [Fact]
    public void A_damaged_byte_is_told_but_the_program_is_kept()
    {
        TapeProgram program = MakeProgram("DAMAGED", 600);
        short[] samples = Record(program);
        // The data block follows the last silence: its leader lasts 2.4 s, then a second into its bytes three periods
        // are turned upside down
        int start = samples.Length - 1;
        for (int quiet = 0; quiet < 44100 / 2; start--)
        {
            quiet = samples[start] == samples[start - 1] ? quiet + 1 : 0;
        }

        int damage = start + 44100 / 2 + (int)(3.4 * 44100);
        for (int i = damage; i < damage + 60; i++)
        {
            samples[i] = (short)-samples[i];
        }

        TapeProgram found = Assert.Single(TapeDecoder.Decode(samples, TapeFilter.Strong));

        Assert.Equal("DAMAGED", found.Name);
        Assert.True(found.HasChecksumError);
        Assert.Equal(600, found.Data.Length);
    }

    [Fact]
    public void A_program_goes_to_a_cas_file_and_back()
    {
        TapeProgram program = MakeProgram("GAME", 333);

        byte[] cas = program.ToCas();
        TapeProgram back = TapeProgram.FromCas("GAME", cas);

        Assert.Equal(128 + 16 + 333, cas.Length);
        Assert.Equal(0x11, cas[0]);
        Assert.Equal(cas.Length / 128, cas[2]); // as RENEGADE.CAS: 9255 bytes, 72 blocks and 39 bytes
        Assert.Equal(cas.Length % 128, cas[4]);
        Assert.Equal(program.Data, back.Data);
        Assert.Equal(program.ProgramHeader, back.ProgramHeader);
        // The CAS file plays as the same tape as the program
        Assert.Equal(PortableTvcTapeFile.FromPrograms("x", [back]).Runs, PortableTvcTapeFile.FromCas("GAME", cas).Runs);
    }

    [Fact]
    public void Accented_names_are_kept()
    {
        TapeProgram program = MakeProgram("BANÁNFALÓ ű", 100);

        TapeProgram found = Assert.Single(TapeDecoder.Decode(Record(program), TapeFilter.Strong));

        Assert.Equal("BANÁNFALÓ ű", found.Name);
        Assert.Equal([0x42, 0x41, 0x4e, 0x80, 0x4e], TvcText.ToTvc(found.Name)[..5]);
    }

    [Fact]
    public void A_recording_that_stops_in_the_data_keeps_what_was_read()
    {
        TapeProgram program = MakeProgram("CUT", 3000);
        short[] samples = Record(program);
        short[] cut = samples[..(samples.Length - 44100)]; // the last second is missing

        TapeProgram found = Assert.Single(TapeDecoder.Decode(cut, TapeFilter.Strong));

        Assert.True(found.HasChecksumError);
        Assert.Equal(3000, found.Data.Length);
        Assert.Equal(program.Data[..1000], found.Data[..1000]);
        Assert.All(found.Data[^100..], value => Assert.Equal(0, value));
    }

    [Fact]
    public void Programs_go_to_a_ttp_file_and_back()
    {
        TapeProgram first = MakeProgram("ONE", 700), second = MakeProgram("TWO", 256, seed: 3);

        byte[] ttp = PortableTvcTapeFile.ToTtp([first, second]);
        IReadOnlyList<TapeProgram> back = PortableTvcTapeFile.ProgramsFromTtp(ttp);

        Assert.Equal(2, back.Count);
        AssertSame(first, back[0]);
        AssertSame(second, back[1]);
        // The emulator's tape deck plays it as the same signal
        Assert.Equal(PortableTvcTapeFile.FromPrograms("x", [first, second]).Runs, PortableTvcTapeFile.FromTtp("x", ttp).Runs);
    }

    [Fact]
    public void A_ttp_file_of_tvctape_without_checksums_is_read()
    {
        TapeProgram program = MakeProgram("NOCRC", 600);
        byte[] ttp = PortableTvcTapeFile.ToTtp([program]);
        // TVCTape writes zeroes in place of the checksums
        int position = 4;
        while (position < ttp.Length)
        {
            int sectors = ttp[position + 5];
            position += 6;
            for (int i = 0; i < sectors; i++)
            {
                int length = ttp[position + 1] == 0 ? 256 : ttp[position + 1];
                position += 2 + length + 1;
                ttp[position] = ttp[position + 1] = 0;
                position += 2;
            }
        }

        AssertSame(program, Assert.Single(PortableTvcTapeFile.ProgramsFromTtp(ttp)));
        Assert.Equal(PortableTvcTapeFile.FromPrograms("x", [program]).Runs, PortableTvcTapeFile.FromTtp("x", ttp).Runs);
    }

    [Fact]
    public void A_stereo_wav_at_another_rate_is_read()
    {
        TapeProgram program = MakeProgram("STEREO", 400);
        short[] mono = Record(program);
        // 48 kHz stereo, the right channel silent
        int count = (int)(mono.Length * 48000L / 44100);
        byte[] wav = new byte[44 + count * 4];
        using (var writer = new BinaryWriter(new MemoryStream(wav)))
        {
            writer.Write("RIFF"u8);
            writer.Write(wav.Length - 8);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)2);
            writer.Write(48000);
            writer.Write(48000 * 4);
            writer.Write((short)4);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(count * 4);
            for (int i = 0; i < count; i++)
            {
                writer.Write(mono[Math.Min((int)(i * 44100L / 48000), mono.Length - 1)]);
                writer.Write((short)0);
            }
        }

        TapeProgram found = Assert.Single(TapeDecoder.Decode(PortableTvcTapeFile.ReadSamplesForDecoding(wav), TapeFilter.Strong));

        AssertSame(program, found);
    }
}
