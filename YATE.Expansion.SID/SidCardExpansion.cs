using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SID;

/// <summary>A SID (MOS 6581) with its filter at the ports from E0h on, without a slot.</summary>
public sealed class SidCardExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "SID";

    private const ushort FirstPort = 0xe0;
    private const int WritableRegisters = 25;
    private const int FirstPaddle = 0x19;
    private const int LastReadable = 0x1c; // paddles, wave and envelope of the third voice

    private readonly Sid _chip = new() { FilterEnabled = true };
    private PortableTvcCore? _core;
    private int _audioChannel = -1;
    private byte _bus;

    public string Id => ExpansionId;
    public string DisplayName => "SID Sound Card";

    public void Install(PortableTvcCore core)
    {
        _core = core;
        _chip.Initialize((uint)core.Sound.SampleRate);
        for (ushort register = 0; register < WritableRegisters; register++)
        {
            core.Ports.AddPortWriter((ushort)(FirstPort + register), WritePort);
        }

        for (ushort register = 0; register <= LastReadable; register++)
        {
            core.Ports.AddPortReader((ushort)(FirstPort + register), ReadPort);
        }

        _audioChannel = core.Sound.ExpansionAudio.OpenChannel(RenderAudio, core.TotalTStates);
        core.Ports.AddPortReset(FirstPort, Reset);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Sound.ExpansionAudio.CloseChannel(_audioChannel);
        for (ushort register = 0; register < WritableRegisters; register++)
        {
            core.Ports.RemovePortWriter((ushort)(FirstPort + register), WritePort);
        }

        for (ushort register = 0; register <= LastReadable; register++)
        {
            core.Ports.RemovePortReader((ushort)(FirstPort + register), ReadPort);
        }

        core.Ports.RemovePortReset(FirstPort, Reset);
        _audioChannel = -1;
        _core = null;
    }

    public void SyncState(StateArchive archive)
    {
        _chip.SyncState(archive);
        archive.Sync(ref _bus);
    }

    private void Reset()
    {
        AdvanceAudio();
        _chip.Reset();
        _bus = 0;
    }

    private void WritePort(ushort address, byte data)
    {
        if (IsTakenByGraphicsCard(address))
        {
            return;
        }

        AdvanceAudio();
        _bus = data;
        _chip.WriteRegister(GetRegister(address), data);
    }

    // The other registers cannot be read: what was last on the bus of the chip comes back.
    private void ReadPort(ushort address, ref byte data)
    {
        if (IsTakenByGraphicsCard(address))
        {
            return;
        }

        AdvanceAudio();
        int register = GetRegister(address);
        if (register >= FirstPaddle)
        {
            _bus = register < FirstPaddle + 2 ? (byte)0xff : _chip.ReadRegister(register);
        }

        data = _bus;
    }

    /// <summary>The 2dfx has two of the same ports.</summary>
    private bool IsTakenByGraphicsCard(ushort address) =>
        (address & 0xfe) == 0xf8 && _core is { } core && core.Expansions.IsInstalled("2dfx");

    private static int GetRegister(ushort address) => (address & 0xff) - FirstPort;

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
        for (int i = startSampleIndex; i < endSampleIndex; i++)
        {
            _chip.RenderAudioStream(ref buffer[i * 2], ref buffer[i * 2 + 1]);
        }
    }
}
