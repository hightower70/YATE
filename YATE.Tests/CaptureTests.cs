using System.Buffers.Binary;
using System.IO.Compression;
using Xunit;
using YATE.Automation.Capture;
using YATE.Core.Emulation;

namespace YATE.Tests;

/// <summary>Pictures and sound for models, checked against signals whose content is known.</summary>
public sealed class CaptureTests
{
    private const int SampleRate = PortableTvcSound.DefaultSampleRate;

    [Fact]
    public void PngHasThePixels()
    {
        int[] pixels = [0xff0000, 0x00ff00, 0x0000ff, 0x123456, unchecked((int)0xff000000), 0xffffff];

        byte[] png = PngWriter.Write(pixels, 3, 2);

        Assert.Equal(new byte[] { 0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a }, png[..8]);
        Assert.Equal(3, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)));
        int length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        Assert.Equal("IDAT"u8.ToArray(), png[37..41]);
        using var data = new MemoryStream();
        new ZLibStream(new MemoryStream(png, 41, length), CompressionMode.Decompress).CopyTo(data);
        Assert.Equal("00FF000000FF000000FF" + "00123456000000FFFFFF", Convert.ToHexString(data.ToArray()));

        // The end chunk is always the same, so its checksum is known.
        Assert.Equal("0000000049454E44AE426082", Convert.ToHexString(png[^12..]));
    }

    [Fact]
    public void WavHasTheSamples()
    {
        byte[] wav = SoundRecorder.ToWav([1, -2, 300]);

        Assert.Equal(50, wav.Length);
        Assert.Equal("RIFF"u8.ToArray(), wav[..4]);
        Assert.Equal(42, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(4)));
        Assert.Equal(SampleRate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24)));
        Assert.Equal(6, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40)));
        Assert.Equal("0100FEFF2C01", Convert.ToHexString(wav[44..]));
    }

    [Theory]
    [InlineData(65.4, false)]
    [InlineData(261.63, false)]
    [InlineData(440, true)]
    [InlineData(1975.5, false)]
    [InlineData(3951, true)]
    [InlineData(3951, false)]
    [InlineData(6000, false)]
    [InlineData(55, false)]
    public void PitchIsExactToFiveCents(double frequency, bool sine)
    {
        SoundNote note = Assert.Single(SoundAnalysis.FindNotes(Tone(frequency, 0.5, sine)));

        Assert.InRange(1200 * Math.Log2(note.Frequency / frequency), -5, 5);
        Assert.InRange(note.Length, 0.45, 0.51);
    }

    [Fact]
    public void MelodyBecomesNotes()
    {
        short[] sound =
        [
            .. new short[SampleRate / 5], .. Tone(261.63, 0.3), .. Tone(329.63, 0.3), .. new short[SampleRate / 10], .. Tone(392, 0.2)
        ];

        IReadOnlyList<SoundNote> notes = SoundAnalysis.FindNotes(sound);

        Assert.Equal(["C4", "E4", "G4"], notes.Select(note => note.Name));
        double[] starts = [0.2, 0.5, 0.9];
        double[] lengths = [0.3, 0.3, 0.2];
        for (int i = 0; i < notes.Count; i++)
        {
            Assert.InRange(notes[i].Start, starts[i] - 0.03, starts[i] + 0.03);
            Assert.InRange(notes[i].Length, lengths[i] - 0.04, lengths[i] + 0.04);
        }
    }

    [Fact]
    public void NoiseAndSilenceHaveNoNotes()
    {
        var random = new Random(1);
        short[] noise = Enumerable.Range(0, SampleRate).Select(_ => (short)random.Next(-20000, 20000)).ToArray();
        short[] constant = Enumerable.Repeat((short)20000, SampleRate).ToArray();

        Assert.Empty(SoundAnalysis.FindNotes(noise));
        Assert.Empty(SoundAnalysis.FindNotes(constant));
        Assert.Empty(SoundAnalysis.FindNotes([]));
        Assert.Contains("Silence", SoundReport.DescribeSound(constant, 0, 10));
        Assert.Contains("No clear pitch", SoundReport.DescribeSound(noise, 0, 10));
    }

    [Theory]
    [InlineData(440, "A4", 0)]
    [InlineData(261.63, "C4", 0)]
    [InlineData(27.5, "A0", 0)]
    [InlineData(453, "A#4", -50)]
    public void NotesHaveNames(double frequency, string name, int cents)
    {
        var note = new SoundNote(0, 1, frequency);

        Assert.Equal(name, note.Name);
        Assert.InRange(note.Cents, cents - 1, cents + 1);
    }

    private static short[] Tone(double frequency, double seconds, bool sine = false)
    {
        var samples = new short[(int)(seconds * SampleRate)];
        for (int i = 0; i < samples.Length; i++)
        {
            double wave = Math.Sin(2 * Math.PI * frequency * i / SampleRate);
            samples[i] = (short)(12000 * (sine ? wave : wave < 0 ? -1 : 1));
        }

        return samples;
    }
}
