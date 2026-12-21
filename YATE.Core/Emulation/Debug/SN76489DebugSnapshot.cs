namespace YATE.Core.Emulation.Debug;

public sealed class SN76489DebugSnapshot
{
    public SN76489DebugSnapshot(
        byte registerIndex,
        ushort[] registers,
        ushort[] frequency,
        ushort[] counter,
        ushort[] amplitude,
        byte noiseControl,
        ushort noiseCounter,
        short[] channelSamples)
    {
        RegisterIndex = registerIndex;
        Registers = registers;
        Frequency = frequency;
        Counter = counter;
        Amplitude = amplitude;
        NoiseControl = noiseControl;
        NoiseCounter = noiseCounter;
        ChannelSamples = channelSamples;
    }

    public byte RegisterIndex { get; }
    public ushort[] Registers { get; }
    public ushort[] Frequency { get; }
    public ushort[] Counter { get; }
    public ushort[] Amplitude { get; }
    public byte NoiseControl { get; }
    public ushort NoiseCounter { get; }
    public short[] ChannelSamples { get; }
}
