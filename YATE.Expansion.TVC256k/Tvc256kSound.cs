using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// vSID sound subsystem (milestone M4). The 32 card registers at $E0..$FF map to the SID chip
/// registers 0..31; writes are streamed to the emulated <see cref="Sid"/> chip and mixed into the
/// host expansion-audio channel, following the same pattern as the SAA1099 expansion.
/// </summary>
internal sealed class Tvc256kSound : IPortableTvcState
{
    private readonly Sid _sid = new();

    private PortableTvcCore? _core;
    private int _audioChannel = -1;

    public Sid Chip => _sid;

    /// <summary>Engages or bypasses the 6581 analog filter (a card-configuration option).</summary>
    public void SetFilterEnabled(bool enabled) => _sid.FilterEnabled = enabled;

    public void RegisterInto(Tvc256kRegisterFile registers)
    {
        for (int n = 0; n < Tvc256kRegisters.SidRegisterCount; n++)
        {
            registers.Map((byte)(Tvc256kRegisters.REG_SID_BASE + n), ReadSid, WriteSid);
        }
    }

    public void Attach(PortableTvcCore core)
    {
        _core = core;
        _sid.Initialize((uint)core.Sound.SampleRate);
        _audioChannel = core.Sound.ExpansionAudio.OpenChannel(RenderAudio, core.TotalTStates);
    }

    public void Detach()
    {
        if (_core is not null && _audioChannel >= 0)
        {
            _core.Sound.ExpansionAudio.CloseChannel(_audioChannel);
        }

        _audioChannel = -1;
        _core = null;
    }

    /// <summary>Silences the SID: no volume, and all voices are released. The other registers stay.</summary>
    public void Reset()
    {
        const int volume = 24;
        AdvanceAudio(); // render the pre-reset sound up to now
        _sid.WriteRegister(volume, 0);
        foreach (int control in (int[])[4, 11, 18])
        {
            _sid.WriteRegister(control, (byte)(_sid.ReadRegister(control) & 0xFE));
        }
    }

    /// <summary>Clears all registers.</summary>
    public void PowerOn()
    {
        AdvanceAudio(); // render the pre-reset sound up to now, then clear the chip
        _sid.Reset();
    }

    public void SyncState(StateArchive archive) => _sid.SyncState(archive);

    private byte ReadSid(byte register)
    {
        AdvanceAudio(); // the wave and the envelope of the third voice change all the time

        return _sid.ReadRegister(register - Tvc256kRegisters.REG_SID_BASE);
    }

    private void WriteSid(byte register, byte value)
    {
        AdvanceAudio();
        _sid.WriteRegister(register - Tvc256kRegisters.REG_SID_BASE, value);
    }

    private void AdvanceAudio()
    {
        if (_core is not null && _audioChannel >= 0)
        {
            _core.Sound.AdvanceTo(_core.TotalTStates);
            _core.Sound.ExpansionAudio.AdvanceChannel(_audioChannel, _core.TotalTStates);
        }
    }

    private void RenderAudio(int[] buffer, int startSampleIndex, int endSampleIndex)
    {
        int samplePosition = startSampleIndex * 2;
        for (int sampleIndex = startSampleIndex; sampleIndex < endSampleIndex; sampleIndex++)
        {
            int before = buffer[samplePosition];
            _sid.RenderAudioStream(ref buffer[samplePosition], ref buffer[samplePosition + 1]);
            Tvc256kStatusStore.AppendWaveformSample((short)Math.Clamp(buffer[samplePosition] - before, short.MinValue, short.MaxValue));
            samplePosition += 2;
        }
    }
}
