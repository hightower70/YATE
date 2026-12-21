using Xunit;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.States;
using YATE.Expansion.SID;

namespace YATE.Tests;

public class SidCardTests
{
    private readonly TvcTestMachine _machine = new();

    public SidCardTests()
    {
        _machine.Core.Expansions.SetInstalledExpansions([new SidCardExpansion()]);
        _machine.BootToPrompt();
    }

    [Fact]
    public void Only_four_registers_can_be_read()
    {
        PortableTvcPorts ports = _machine.Core.Ports;
        ports.Write(0xe5, 0x42);
        Assert.Equal(0x42, ports.Read(0xe0)); // what was last on the bus
        Assert.Equal(0xff, ports.Read(0xf9));
        Assert.Equal(0xff, ports.Read(0xfa));
        Assert.Equal(0x00, ports.Read(0xfc));
        Assert.Equal(0x00, ports.Read(0xe5));
        Assert.Equal(0xff, ports.Read(0xfd)); // not the card's
    }

    [Fact]
    public void The_third_voice_is_heard_and_read_while_it_runs()
    {
        PortableTvcPorts ports = _machine.Core.Ports;
        ports.Write(0xf8, 0x0f);
        ports.Write(0xee, 0x00);
        ports.Write(0xef, 0x20);
        ports.Write(0xf3, 0x00);
        ports.Write(0xf4, 0xf0);
        ports.Write(0xf2, 0x21);
        _machine.ClearAudio();
        var waves = new HashSet<byte>();
        for (int i = 0; i < 10; i++)
        {
            _machine.RunFrames(1);
            waves.Add(ports.Read(0xfb));
        }

        Assert.True(waves.Count > 5);
        Assert.Equal(0xff, ports.Read(0xfc));
        Assert.True(_machine.Audio.Max() - _machine.Audio.Min() > 1000);

        _machine.Core.Reset();
        _machine.RunFrames(5);
        Assert.Equal(0, ports.Read(0xfc));
    }

    /// <summary>F = 7493 is an A4 at a PAL Commodore 64's clock; twice the clock is an octave higher.</summary>
    [Theory]
    [InlineData(SidModel.Mos6581, Sid.PalC64Clock, 440.0)]
    [InlineData(SidModel.Mos8580, Sid.PalC64Clock, 440.0)]
    [InlineData(SidModel.Mos6581, 2 * Sid.PalC64Clock, 880.0)]
    [InlineData(SidModel.Mos8580, 1_022_727u, 456.7)]
    public void A_sawtooth_sounds_at_the_pitch_its_clock_gives(SidModel model, uint clock, double pitch)
    {
        Sid chip = CreateChip(model, clock, (0, 7493 & 0xff), (1, 7493 >> 8), (6, 0xf0), (24, 15), (4, 0x21));
        int[] samples = Render(chip, PortableTvcSound.DefaultSampleRate);

        Assert.InRange(CountPeriods(samples.AsSpan(PortableTvcSound.DefaultSampleRate / 10)) * 10.0 / 9, pitch - 2, pitch + 2);
        Assert.InRange(samples.Max(), 3000, 32767); // the 6581's click on top included
    }

    /// <summary>The 6581's voices and mixer have a DC level, which the volume scales: programs play samples with it.</summary>
    [Fact]
    public void A_6581_clicks_when_its_volume_changes_and_an_8580_does_not()
    {
        int Click(SidModel model)
        {
            Sid chip = CreateChip(model, Sid.PalC64Clock, (24, 15));
            return Render(chip, PortableTvcSound.DefaultSampleRate / 20).Max(Math.Abs);
        }

        Assert.True(Click(SidModel.Mos6581) > 10000, $"6581: {Click(SidModel.Mos6581)}");
        Assert.True(Click(SidModel.Mos8580) < 10, $"8580: {Click(SidModel.Mos8580)}");
    }

    /// <summary>The click fades through the chip's output stage, so silence is silent again.</summary>
    [Fact]
    public void The_click_of_a_6581_fades_away()
    {
        Sid chip = CreateChip(SidModel.Mos6581, Sid.PalC64Clock, (24, 15));
        int[] samples = Render(chip, PortableTvcSound.DefaultSampleRate / 2);

        Assert.True(samples[^100..].Max(Math.Abs) < 100);
    }

    /// <summary>The same filter setting, a low-pass at FC = 200h, cuts near 420 Hz on a 6581 and near 3.3 kHz on an 8580.</summary>
    [Fact]
    public void The_8580s_filter_lets_more_through_at_the_same_setting()
    {
        double Roughness(SidModel model)
        {
            Sid chip = CreateChip(model, Sid.PalC64Clock, (0, 0x00), (1, 0x40), (6, 0xf0), (21, 0), (22, 0x40), (23, 0x01), (24, 0x1f), (4, 0x81));
            int[] samples = Render(chip, PortableTvcSound.DefaultSampleRate / 4)[2000..];
            double steps = 0, level = 0;
            for (int i = 1; i < samples.Length; i++)
            {
                steps += Math.Pow(samples[i] - samples[i - 1], 2);
                level += Math.Pow(samples[i] - samples.Average(), 2) / samples.Length;
            }

            return Math.Sqrt(steps / samples.Length / level);
        }

        Assert.True(Roughness(SidModel.Mos8580) > 3 * Roughness(SidModel.Mos6581),
            $"8580 {Roughness(SidModel.Mos8580):0.000}, 6581 {Roughness(SidModel.Mos6581):0.000}");
    }

    /// <summary>A value on the data bus fades after 1D00h clocks on a 6581 and A2000h on an 8580, as reSID has it.</summary>
    [Fact]
    public void The_bus_keeps_a_value_longer_on_an_8580()
    {
        PortableTvcPorts ports = _machine.Core.Ports;
        ports.Write(0xe5, 0x42);
        _machine.RunFrames(1);
        Assert.Equal(0x00, ports.Read(0xe0));

        _machine.Core.Expansions.SetInstalledExpansions([new SidCardExpansion(SidModel.Mos8580)]);
        ports.Write(0xe5, 0x42);
        _machine.RunFrames(25);
        Assert.Equal(0x42, ports.Read(0xe0));
        _machine.RunFrames(25);
        Assert.Equal(0x00, ports.Read(0xe0));
    }

    [Fact]
    public void A_state_needs_the_same_chip_and_clock()
    {
        byte[] Save(SidCardExpansion card)
        {
            StateArchive archive = StateArchive.ForSaving();
            card.SyncState(archive);
            return archive.ToArray();
        }

        byte[] state = Save(new SidCardExpansion(SidModel.Mos8580, 1_000_000));

        new SidCardExpansion(SidModel.Mos8580, 1_000_000).SyncState(StateArchive.ForLoading(state));
        Assert.Throws<InvalidDataException>(() => new SidCardExpansion(SidModel.Mos6581, 1_000_000).SyncState(StateArchive.ForLoading(state)));
        Assert.Throws<InvalidDataException>(() => new SidCardExpansion(SidModel.Mos8580).SyncState(StateArchive.ForLoading(state)));
    }

    [Fact]
    public void The_settings_give_the_chip_and_a_clock_in_range()
    {
        Assert.Equal(SidModel.Mos8580, SidCardExpansion.ParseModel("8580"));
        Assert.Equal(SidModel.Mos6581, SidCardExpansion.ParseModel(null));
        Assert.Equal(1_022_727u, SidCardExpansion.ParseClock("1022727"));
        Assert.Equal(Sid.PalC64Clock, SidCardExpansion.ParseClock("99999"));
        Assert.Equal(Sid.PalC64Clock, SidCardExpansion.ParseClock("5000000"));
        Assert.Equal(Sid.PalC64Clock, SidCardExpansion.ParseClock("fast"));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Sid { Clock = 99_999 });
    }

    private static Sid CreateChip(SidModel model, uint clock, params (int Register, int Value)[] writes)
    {
        var chip = new Sid { FilterEnabled = true, Model = model, Clock = clock };
        chip.Initialize(PortableTvcSound.DefaultSampleRate);
        foreach ((int register, int value) in writes)
        {
            chip.WriteRegister(register, (byte)value);
        }

        return chip;
    }

    private static int[] Render(Sid chip, int count)
    {
        var samples = new int[count];
        for (int i = 0; i < count; i++)
        {
            int left = 0, right = 0;
            chip.RenderAudioStream(ref left, ref right);
            samples[i] = left;
        }

        return samples;
    }

    // Each time the wave rises from below a quarter of its height to above it
    private static int CountPeriods(ReadOnlySpan<int> samples)
    {
        double mean = 0;
        int peak = 0;
        foreach (int sample in samples)
        {
            mean += sample / (double)samples.Length;
        }

        foreach (int sample in samples)
        {
            peak = Math.Max(peak, (int)Math.Abs(sample - mean));
        }

        int periods = 0;
        bool low = false;
        foreach (int sample in samples)
        {
            if (sample - mean < -peak / 4)
            {
                low = true;
            }
            else if (low && sample - mean > peak / 4)
            {
                low = false;
                periods++;
            }
        }

        return periods;
    }
}
