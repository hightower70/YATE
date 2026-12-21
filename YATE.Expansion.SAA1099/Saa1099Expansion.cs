using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;
using Saa1099Chip = YATE.Core.Emulation.Chips.SAA1099;

namespace YATE.Expansion.SAA1099;

public sealed class Saa1099Expansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "SAA1099";

    private readonly Saa1099Chip _soundChip = new();
    private PortableTvcCore? _core;
    private int _audioChannelIndex = -1;

    public string Id => ExpansionId;
    public string DisplayName => "SAA1099 Sound Generator";

    public void Install(PortableTvcCore core)
    {
        _core = core;
        _soundChip.Initialize((uint)core.Sound.SampleRate);
        core.Ports.AddPortWriter(0xfe, PortWriteFEH);
        core.Ports.AddPortWriter(0xff, PortWriteFFH);
        _audioChannelIndex = core.Sound.ExpansionAudio.OpenChannel(RenderAudio, core.TotalTStates);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Sound.ExpansionAudio.CloseChannel(_audioChannelIndex);
        core.Ports.RemovePortWriter(0xfe, PortWriteFEH);
        core.Ports.RemovePortWriter(0xff, PortWriteFFH);
        _audioChannelIndex = -1;
        _core = null;
    }

    public void SyncState(StateArchive archive) => _soundChip.SyncState(archive);

    private void PortWriteFEH(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _soundChip.WriteControlRegister(data);
    }

    private void PortWriteFFH(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _soundChip.WriteAddressRegister(data);
    }

    private void AdvanceAudio()
    {
        if (_core is not null && _audioChannelIndex >= 0)
        {
            _core.Sound.AdvanceTo(_core.TotalTStates);
            _core.Sound.ExpansionAudio.AdvanceChannel(_audioChannelIndex, _core.TotalTStates);
        }
    }

    private void RenderAudio(int[] buffer, int startSampleIndex, int endSampleIndex)
    {
        int samplePosition = startSampleIndex * 2;
        for (int sampleIndex = startSampleIndex; sampleIndex < endSampleIndex; sampleIndex++)
        {
            _soundChip.RenderAudioStream(ref buffer[samplePosition], ref buffer[samplePosition + 1]);
            samplePosition += 2;
        }
    }
}
