using System.Globalization;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SoundQuartet;

public sealed class SoundQuartetExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "SoundQuartet";
    public const string SlotIndexSettingName = "SlotIndex";

    private readonly int _slotIndex;
    private SoundQuartetCard? _card;

    public SoundQuartetExpansion(int slotIndex)
    {
        _slotIndex = slotIndex;
    }

    public string Id => ExpansionId;
    public string DisplayName => "SoundQuartet Four Channel Sound card";

    public void Install(PortableTvcCore core)
    {
        _card = new SoundQuartetCard(core);
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        if (_card is not null)
        {
            _card.Remove();
            _card = null;
        }

        core.CardSlots.RemoveCard(_slotIndex);
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        _card!.SyncState(archive);
    }
}

internal sealed class SoundQuartetCard : IPortableTvcCard, IPortableTvcState
{
    private const int ChannelCount = 4;
    private const uint MainClock = 119579;
    private const int PostScalerDivision = 10;
    private const int PostScalerHigh = 8;

    private readonly PortableTvcCore _core;
    private readonly I8255 _ppi1 = new();
    private readonly I8255 _ppi2 = new();
    private readonly int[] _channelDivisor = new int[ChannelCount];
    private readonly int[] _channelCounter = new int[ChannelCount];
    private readonly int[] _channelPostScaler = new int[ChannelCount];
    private readonly int[] _channelVolume = new int[ChannelCount];
    private readonly int[] _dacValues =
    {
        0, 519, 1092, 1611, 2129, 2649, 3222, 3742,
        4260, 4779, 5352, 5871, 6389, 6908, 7481, 8000
    };

    private readonly int _audioChannelIndex;
    private uint _clockCounter;

    public SoundQuartetCard(PortableTvcCore core)
    {
        _core = core;
        _ppi1.PortAChanged += Ppi1PortAChanged;
        _ppi1.PortBChanged += Ppi1PortBChanged;
        _ppi1.PortCChanged += Ppi1PortCChanged;
        _ppi2.PortAChanged += Ppi2PortAChanged;
        _ppi2.PortBChanged += Ppi2PortBChanged;
        _ppi2.PortCChanged += Ppi2PortCChanged;
        _audioChannelIndex = core.Sound.ExpansionAudio.OpenChannel(RenderAudio, core.TotalTStates);
    }

    public void Remove()
    {
        _core.Sound.ExpansionAudio.CloseChannel(_audioChannelIndex);
    }

    public byte MemoryRead(ushort pageAddress) => 0xff;
    public void MemoryWrite(ushort pageAddress, byte data) { }
    public void PeriodicCallback(ulong cpuTStates) { }
    public byte GetId() => 0x03;

    public void Reset()
    {
        _ppi1.Reset();
        _ppi2.Reset();
        Array.Clear(_channelDivisor);
        Array.Clear(_channelCounter);
        Array.Clear(_channelPostScaler);
        Array.Clear(_channelVolume);
        _clockCounter = 0;
    }

    public void SyncState(StateArchive archive)
    {
        _ppi1.SyncState(archive);
        _ppi2.SyncState(archive);
        for (int channel = 0; channel < ChannelCount; channel++)
        {
            archive.Sync(ref _channelDivisor[channel], 0, byte.MaxValue);
        }

        archive.Sync(_channelCounter);
        archive.Sync(_channelPostScaler);
        archive.Sync(_channelVolume);
        archive.Sync(ref _clockCounter);
    }

    public void PortRead(ushort address, ref byte data)
    {
    }

    public void PortWrite(ushort address, byte data)
    {
        if ((address & 0x04) == 0)
        {
            _ppi1.PortWrite((ushort)(address & 0x03), data);
        }
        else
        {
            _ppi2.PortWrite((ushort)(address & 0x03), data);
        }
    }

    private void Ppi1PortAChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortAOutput)
        {
            _channelDivisor[0] = args.NewValue;
            AdvanceAudio();
        }
    }

    private void Ppi1PortBChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortBOutput)
        {
            _channelDivisor[1] = args.NewValue;
            AdvanceAudio();
        }
    }

    private void Ppi1PortCChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortCLoOutput && _ppi1.IsPortCHiOutput)
        {
            _channelDivisor[2] = args.NewValue;
            AdvanceAudio();
        }
    }

    private void Ppi2PortAChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi2.IsPortAOutput)
        {
            _channelDivisor[3] = args.NewValue;
            AdvanceAudio();
        }
    }

    private void Ppi2PortBChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi2.IsPortBOutput)
        {
            _channelVolume[0] = _dacValues[args.NewValue & 0x0f];
            _channelVolume[1] = _dacValues[(args.NewValue >> 4) & 0x0f];
            AdvanceAudio();
        }
    }

    private void Ppi2PortCChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi2.IsPortCLoOutput)
        {
            _channelVolume[2] = _dacValues[args.NewValue & 0x0f];
            AdvanceAudio();
        }

        if (_ppi2.IsPortCHiOutput)
        {
            _channelVolume[3] = _dacValues[(args.NewValue >> 4) & 0x0f];
            AdvanceAudio();
        }
    }

    private void AdvanceAudio()
    {
        _core.Sound.AdvanceTo(_core.TotalTStates);
        _core.Sound.ExpansionAudio.AdvanceChannel(_audioChannelIndex, _core.TotalTStates);
    }

    private void RenderAudio(int[] buffer, int startSampleIndex, int endSampleIndex)
    {
        int samplePosition = startSampleIndex * 2;
        for (int sampleIndex = startSampleIndex; sampleIndex < endSampleIndex; sampleIndex++)
        {
            _clockCounter += MainClock;
            ushort clockCycles = (ushort)(_clockCounter / _core.Sound.SampleRate);
            _clockCounter %= (uint)_core.Sound.SampleRate;

            int sample = 0;
            for (int channel = 0; channel < ChannelCount; channel++)
            {
                if (_channelDivisor[channel] == 0 || _channelVolume[channel] == 0)
                {
                    continue;
                }

                _channelCounter[channel] -= clockCycles;
                while (_channelCounter[channel] < 0)
                {
                    _channelCounter[channel] += _channelDivisor[channel];
                    _channelPostScaler[channel]++;
                    if (_channelPostScaler[channel] >= PostScalerDivision)
                    {
                        _channelPostScaler[channel] -= PostScalerDivision;
                    }
                }

                sample += _channelPostScaler[channel] >= PostScalerHigh
                    ? _channelVolume[channel]
                    : -_channelVolume[channel];
            }

            buffer[samplePosition++] += sample;
            buffer[samplePosition++] += sample;
        }
    }

    public static int ReadSlotIndex(IReadOnlyDictionary<string, string> settings)
    {
        return settings.TryGetValue(SoundQuartetExpansion.SlotIndexSettingName, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slotIndex)
            ? slotIndex
            : -1;
    }
}
