namespace YATE.Core.Emulation.Debug;

public sealed class YM3812SlotDebugSnapshot
{
    public YM3812SlotDebugSnapshot(
        uint totalLevel,
        int volume,
        byte multiplier,
        byte state,
        uint key,
        ushort wavetable)
    {
        TotalLevel = totalLevel;
        Volume = volume;
        Multiplier = multiplier;
        State = state;
        Key = key;
        Wavetable = wavetable;
    }

    public uint TotalLevel { get; }
    public int Volume { get; }
    public byte Multiplier { get; }
    public byte State { get; }
    public uint Key { get; }
    public ushort Wavetable { get; }
}

public sealed class YM3812ChannelDebugSnapshot
{
    public YM3812ChannelDebugSnapshot(
        uint blockFnum,
        uint frequencyCounter,
        byte keyCode,
        YM3812SlotDebugSnapshot modulator,
        YM3812SlotDebugSnapshot carrier)
    {
        BlockFnum = blockFnum;
        FrequencyCounter = frequencyCounter;
        KeyCode = keyCode;
        Modulator = modulator;
        Carrier = carrier;
    }

    public uint BlockFnum { get; }
    public uint FrequencyCounter { get; }
    public byte KeyCode { get; }
    public YM3812SlotDebugSnapshot Modulator { get; }
    public YM3812SlotDebugSnapshot Carrier { get; }
}

public sealed class YM3812DebugSnapshot
{
    public YM3812DebugSnapshot(
        byte selectedAddress,
        byte status,
        byte rhythm,
        YM3812ChannelDebugSnapshot[] channels)
    {
        SelectedAddress = selectedAddress;
        Status = status;
        Rhythm = rhythm;
        Channels = channels;
    }

    public byte SelectedAddress { get; }
    public byte Status { get; }
    public byte Rhythm { get; }
    public YM3812ChannelDebugSnapshot[] Channels { get; }
}
