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
    private readonly int[] _channelLevel = new int[ChannelCount];
    private readonly StepSynthesizer _synthesizer = new();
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
        Array.Clear(_channelVolume); // the next sample takes the steps to these levels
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
        if (archive.Format >= 2)
        {
            archive.Sync(_channelLevel);
        }
        else if (archive.IsLoading)
        {
            Array.Clear(_channelLevel);
        }

        _synthesizer.SyncState(archive);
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
            AdvanceAudio();
            _channelDivisor[0] = args.NewValue;
        }
    }

    private void Ppi1PortBChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortBOutput)
        {
            AdvanceAudio();
            _channelDivisor[1] = args.NewValue;
        }
    }

    private void Ppi1PortCChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi1.IsPortCLoOutput && _ppi1.IsPortCHiOutput)
        {
            AdvanceAudio();
            _channelDivisor[2] = args.NewValue;
        }
    }

    private void Ppi2PortAChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi2.IsPortAOutput)
        {
            AdvanceAudio();
            _channelDivisor[3] = args.NewValue;
        }
    }

    private void Ppi2PortBChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi2.IsPortBOutput)
        {
            AdvanceAudio();
            _channelVolume[0] = _dacValues[args.NewValue & 0x0f];
            _channelVolume[1] = _dacValues[(args.NewValue >> 4) & 0x0f];
        }
    }

    private void Ppi2PortCChanged(object? sender, PortChangedEventArgs args)
    {
        if (_ppi2.IsPortCLoOutput)
        {
            AdvanceAudio();
            _channelVolume[2] = _dacValues[args.NewValue & 0x0f];
        }

        if (_ppi2.IsPortCHiOutput)
        {
            AdvanceAudio();
            _channelVolume[3] = _dacValues[(args.NewValue >> 4) & 0x0f];
        }
    }

    private void AdvanceAudio()
    {
        _core.Sound.AdvanceTo(_core.TotalTStates);
        _core.Sound.ExpansionAudio.AdvanceChannel(_audioChannelIndex, _core.TotalTStates);
    }

    private void RenderAudio(int[] buffer, int startSampleIndex, int endSampleIndex)
    {
        uint sampleRate = (uint)_core.Sound.SampleRate;
        int samplePosition = startSampleIndex * 2;
        for (int sampleIndex = startSampleIndex; sampleIndex < endSampleIndex; sampleIndex++)
        {
            uint before = _clockCounter;
            _clockCounter += MainClock;
            int clockCycles = (int)(_clockCounter / sampleRate);
            _clockCounter %= sampleRate;

            for (int channel = 0; channel < ChannelCount; channel++)
            {
                SetChannelLevel(channel, 0);
                if (_channelDivisor[channel] == 0 || _channelVolume[channel] == 0)
                {
                    continue;
                }

                int remaining = clockCycles;
                while (_channelCounter[channel] <= remaining)
                {
                    remaining -= _channelCounter[channel];
                    _channelCounter[channel] = _channelDivisor[channel];
                    _channelPostScaler[channel] = (_channelPostScaler[channel] + 1) % PostScalerDivision;
                    SetChannelLevel(channel, StepSynthesizer.GetPhase((long)(clockCycles - remaining) * sampleRate - before, MainClock));
                }

                _channelCounter[channel] -= remaining;
            }

            int sample = _synthesizer.NextSample();
            buffer[samplePosition++] += sample;
            buffer[samplePosition++] += sample;
        }
    }

    private void SetChannelLevel(int channel, int phase)
    {
        int level = _channelDivisor[channel] == 0 ? 0
            : _channelPostScaler[channel] >= PostScalerHigh ? _channelVolume[channel]
            : -_channelVolume[channel];
        _synthesizer.AddStep(level - _channelLevel[channel], phase);
        _channelLevel[channel] = level;
    }

    public static int ReadSlotIndex(IReadOnlyDictionary<string, string> settings)
    {
        return settings.TryGetValue(SoundQuartetExpansion.SlotIndexSettingName, out string? value) &&
            int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int slotIndex)
            ? slotIndex
            : -1;
    }
}
