using System.Numerics;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using Xunit;

namespace YATE.Tests;

public sealed class SoundTests
{
    [Theory]
    [InlineData(3652)] // about 440 Hz
    [InlineData(3000)]
    [InlineData(3900)]
    [InlineData(4000)] // one step more or less of the counter is 1 % here
    public void Tone_has_the_programmed_frequency(int pitch)
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        StartTone(machine, pitch);
        machine.RunFrames(25); // until it swings around zero
        machine.ClearAudio();

        machine.RunFrames(250);

        int crossings = 0;
        for (int i = 2; i < machine.Audio.Count; i += 2)
        {
            if (machine.Audio[i - 2] < 0 != machine.Audio[i] < 0)
            {
                crossings++;
            }
        }

        double seconds = machine.Audio.Count / 2.0 / PortableTvcSound.DefaultSampleRate;
        double expected = PortableTvcCore.CpuClock / (4096.0 - pitch) / 16.0;
        Assert.InRange(crossings / 2.0 / seconds, expected * 0.998, expected * 1.002);
    }

    [Fact]
    public void Prompt_is_silent()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        machine.ClearAudio();

        machine.RunFrames(50);

        Assert.NotEmpty(machine.Audio);
        Assert.All(machine.Audio, sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void A_level_that_stays_becomes_silence()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        machine.ClearAudio();
        machine.Core.Ports.Write(0x05, 0); // no tone
        machine.Core.Ports.Write(0x06, 0x3c);
        machine.RunFrames(5);
        Assert.InRange(machine.Audio.Max(), (short)20_000, (short)32_000);
        machine.RunFrames(50);
        machine.ClearAudio();
        machine.RunFrames(50);

        Assert.All(machine.Audio, sample => Assert.Equal(0, sample));
    }

    [Theory]
    [InlineData(3652)]
    [InlineData(3995)]
    [InlineData(4040)]
    [InlineData(4060)] // 5.4 kHz
    public void The_loudest_tone_is_clean_and_not_clipped(int pitch)
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        machine.ClearAudio();
        StartTone(machine, pitch);
        machine.RunFrames(60);

        Assert.InRange(machine.Audio.Max(), (short)15_000, (short)32_766);
        double[] samples = [.. machine.Audio.Where((_, i) => i % 2 == 0).TakeLast(WindowLength).Select(sample => (double)sample)];
        Assert.InRange(GetFalseSound(samples, PortableTvcCore.CpuClock / (4096.0 - pitch) / 16), -200, -60);
    }

    [Fact]
    public void A_tone_above_all_that_samples_can_hold_is_silent()
    {
        var machine = new TvcTestMachine();
        machine.BootToPrompt();
        StartTone(machine, 4088); // 24.4 kHz
        machine.RunFrames(50);
        machine.ClearAudio();
        machine.RunFrames(10);

        Assert.All(machine.Audio, sample => Assert.InRange(sample, -40, 40));
    }

    [Fact]
    public void The_SN76489_is_clean()
    {
        const int clock = 3_579_545;
        const int divisor = 57;
        var chip = new SN76489();
        chip.Initialize(PortableTvcSound.DefaultSampleRate, clock);
        foreach (int value in new[] { 0x80 | (divisor & 0x0f), divisor >> 4, 0x90, 0xbf, 0xdf, 0xff })
        {
            chip.WriteRegister((byte)value);
        }

        Assert.InRange(GetFalseSound(Render(chip.RenderAudioStream), clock / 32.0 / divisor), -200, -60);
    }

    [Fact]
    public void The_SAA1099_is_clean()
    {
        var chip = new SAA1099();
        chip.Initialize(PortableTvcSound.DefaultSampleRate);
        foreach ((byte register, byte value) in new (byte, byte)[] { (0x00, 0xff), (0x08, 100), (0x10, 6), (0x14, 1), (0x18, 0), (0x1c, 1) })
        {
            chip.WriteAddressRegister(register);
            chip.WriteControlRegister(value);
        }

        Assert.InRange(GetFalseSound(Render(chip.RenderAudioStream), (15625 << 6) / 411.0), -200, -60);
    }

    /// <summary>Less than the others, because the edges of the real chip also wait for its clock of 1 MHz.</summary>
    [Theory]
    [InlineData(0x21)] // sawtooth
    [InlineData(0x41)] // pulse
    public void The_SID_is_clean(byte control)
    {
        const int frequency = 35001;
        var chip = new Sid();
        chip.Initialize(PortableTvcSound.DefaultSampleRate);
        foreach ((int register, int value) in new[] { (0, frequency & 0xff), (1, frequency >> 8), (3, 8), (6, 0xf0), (24, 15), (4, control) })
        {
            chip.WriteRegister(register, (byte)value);
        }

        Assert.InRange(GetFalseSound(Render(chip.RenderAudioStream), frequency * 985337.0 / (1 << 24)), -200, -38);
    }

    private delegate void Renderer(ref int left, ref int right);

    private const int WindowLength = 16384;

    private static double[] Render(Renderer renderer)
    {
        var samples = new double[WindowLength + 8000];
        for (int i = 0; i < samples.Length; i++)
        {
            int left = 0;
            int right = 0;
            renderer(ref left, ref right);
            samples[i] = left;
        }

        return samples[^WindowLength..]; // the constant part has gone
    }

    /// <summary>All sound that is not a multiple of the frequency, in dB of the rest.</summary>
    private static double GetFalseSound(double[] samples, double frequency)
    {
        const double binWidth = (double)PortableTvcSound.DefaultSampleRate / WindowLength;
        var spectrum = new Complex[WindowLength];
        for (int i = 0; i < WindowLength; i++)
        {
            double angle = 2 * Math.PI * i / (WindowLength - 1); // Blackman-Harris
            spectrum[i] = samples[i] * (0.35875 - 0.48829 * Math.Cos(angle) + 0.14128 * Math.Cos(2 * angle) - 0.01168 * Math.Cos(3 * angle));
        }

        spectrum = Transform(spectrum);
        double real = 0;
        double unreal = 0;
        for (int bin = 8; bin < WindowLength / 2; bin++)
        {
            double multiple = Math.Max(1, Math.Round(bin * binWidth / frequency)) * frequency;
            double power = spectrum[bin].Magnitude * spectrum[bin].Magnitude;
            if (Math.Abs(bin * binWidth - multiple) < 8 * binWidth)
            {
                real += power;
            }
            else
            {
                unreal += power;
            }
        }

        return 10 * Math.Log10(unreal / real);
    }

    private static Complex[] Transform(Complex[] values)
    {
        if (values.Length == 1)
        {
            return values;
        }

        Complex[] even = Transform([.. values.Where((_, i) => i % 2 == 0)]);
        Complex[] odd = Transform([.. values.Where((_, i) => i % 2 == 1)]);
        var result = new Complex[values.Length];
        for (int i = 0; i < odd.Length; i++)
        {
            Complex turned = odd[i] * Complex.FromPolarCoordinates(1, -2 * Math.PI * i / values.Length);
            result[i] = even[i] + turned;
            result[i + odd.Length] = even[i] - turned;
        }

        return result;
    }

    internal static void StartTone(TvcTestMachine machine, int pitch)
    {
        PortableTvcPorts ports = machine.Core.Ports;
        ports.Write(0x04, (byte)pitch);
        ports.Write(0x06, 0x3c);
        ports.Write(0x05, (byte)(0x10 | (pitch >> 8)));
    }
}
