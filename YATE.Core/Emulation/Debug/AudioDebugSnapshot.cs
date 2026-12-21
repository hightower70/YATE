namespace YATE.Core.Emulation.Debug;

public sealed class AudioDebugSnapshot
{
    public AudioDebugSnapshot(
        byte port04,
        byte port05,
        byte port06,
        int frequencyRegister,
        int counter,
        int postScaler,
        int dacValue,
        int sampleRate,
        int lastFrameSampleFrames,
        ulong totalRenderedSampleFrames,
        short[] waveformSamples)
    {
        Port04 = port04;
        Port05 = port05;
        Port06 = port06;
        FrequencyRegister = frequencyRegister;
        Counter = counter;
        PostScaler = postScaler;
        DacValue = dacValue;
        SampleRate = sampleRate;
        LastFrameSampleFrames = lastFrameSampleFrames;
        TotalRenderedSampleFrames = totalRenderedSampleFrames;
        WaveformSamples = waveformSamples;
    }

    public byte Port04 { get; }
    public byte Port05 { get; }
    public byte Port06 { get; }
    public int FrequencyRegister { get; }
    public int Counter { get; }
    public int PostScaler { get; }
    public int DacValue { get; }
    public int SampleRate { get; }
    public int LastFrameSampleFrames { get; }
    public ulong TotalRenderedSampleFrames { get; }
    public short[] WaveformSamples { get; }
}
