namespace YATE.Core.Emulation.Debug;

public sealed class SAA1099ChannelDebugSnapshot
{
    public SAA1099ChannelDebugSnapshot(
        int frequency,
        int octave,
        bool frequencyEnabled,
        bool noiseEnabled,
        int amplitudeLeft,
        int amplitudeRight,
        int envelopeLeft,
        int envelopeRight,
        int level)
    {
        Frequency = frequency;
        Octave = octave;
        FrequencyEnabled = frequencyEnabled;
        NoiseEnabled = noiseEnabled;
        AmplitudeLeft = amplitudeLeft;
        AmplitudeRight = amplitudeRight;
        EnvelopeLeft = envelopeLeft;
        EnvelopeRight = envelopeRight;
        Level = level;
    }

    public int Frequency { get; }
    public int Octave { get; }
    public bool FrequencyEnabled { get; }
    public bool NoiseEnabled { get; }
    public int AmplitudeLeft { get; }
    public int AmplitudeRight { get; }
    public int EnvelopeLeft { get; }
    public int EnvelopeRight { get; }
    public int Level { get; }
}

public sealed class SAA1099DebugSnapshot
{
    public SAA1099DebugSnapshot(
        int selectedRegister,
        bool allChannelsEnabled,
        bool syncState,
        int[] noiseParameters,
        int[] envelopeEnable,
        int[] envelopeMode,
        int[] envelopeStep,
        SAA1099ChannelDebugSnapshot[] channels)
    {
        SelectedRegister = selectedRegister;
        AllChannelsEnabled = allChannelsEnabled;
        SyncState = syncState;
        NoiseParameters = noiseParameters;
        EnvelopeEnable = envelopeEnable;
        EnvelopeMode = envelopeMode;
        EnvelopeStep = envelopeStep;
        Channels = channels;
    }

    public int SelectedRegister { get; }
    public bool AllChannelsEnabled { get; }
    public bool SyncState { get; }
    public int[] NoiseParameters { get; }
    public int[] EnvelopeEnable { get; }
    public int[] EnvelopeMode { get; }
    public int[] EnvelopeStep { get; }
    public SAA1099ChannelDebugSnapshot[] Channels { get; }
}
