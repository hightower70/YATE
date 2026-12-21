using YATE.Core.Emulation;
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

    internal static void StartTone(TvcTestMachine machine, int pitch)
    {
        PortableTvcPorts ports = machine.Core.Ports;
        ports.Write(0x04, (byte)pitch);
        ports.Write(0x06, 0x3c);
        ports.Write(0x05, (byte)(0x10 | (pitch >> 8)));
    }
}
