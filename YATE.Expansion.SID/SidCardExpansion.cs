using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.SID;

/// <summary>A SID (MOS 6581 or 8580) with its filter at the ports from E0h on, without a slot.</summary>
public sealed class SidCardExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "SID";
    public const string ModelSettingName = "Model";
    public const string ClockSettingName = "Clock";

    private const ushort FirstPort = 0xe0;
    private const int WritableRegisters = 25;
    private const int FirstPaddle = 0x19;
    private const int LastReadable = 0x1c; // paddles, wave and envelope of the third voice

    private readonly Sid _chip = new() { FilterEnabled = true };
    private PortableTvcCore? _core;
    private int _audioChannel = -1;
    private byte _bus;
    private ulong _busTime; // when the bus got its value, in T-states

    /// <param name="model">The chip: a 6581 (as in WinTVC) or an 8580.</param>
    /// <param name="clock">Its clock in Hz; a PAL Commodore 64's by default, as in WinTVC.</param>
    public SidCardExpansion(SidModel model = SidModel.Mos6581, uint clock = Sid.PalC64Clock)
    {
        if (model == SidModel.Vsid)
        {
            throw new ArgumentOutOfRangeException(nameof(model), "The card has a 6581 or an 8580.");
        }

        _chip.Model = model;
        _chip.Clock = clock;
    }

    /// <summary>The chip of a setting: "8580" or else the 6581.</summary>
    public static SidModel ParseModel(string? setting) => setting?.Trim() == "8580" ? SidModel.Mos8580 : SidModel.Mos6581;

    /// <summary>The clock of a setting in Hz, or a PAL Commodore 64's if it is missing or out of range.</summary>
    public static uint ParseClock(string? setting) =>
        uint.TryParse(setting, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out uint clock) &&
        clock is >= Sid.MinimumClock and <= Sid.MaximumClock ? clock : Sid.PalC64Clock;

    public static string FormatModel(SidModel model) => model == SidModel.Mos8580 ? "8580" : "6581";

    public SidModel Model => _chip.Model;
    public uint Clock => _chip.Clock;

    // How long the bus keeps a value, in chip clocks (reSID's databus_ttl)
    private uint BusLifetime => Model == SidModel.Mos8580 ? 0xa2000u : 0x1d00u;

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
        if (archive.Format >= 4)
        {
            archive.Expect((int)Model, $"The saved state was made with the SID card's other chip.");
            archive.Expect(Clock, "The saved state was made with the SID card at another clock.");
        }

        _chip.SyncState(archive);
        archive.Sync(ref _bus);
        if (archive.Format >= 4)
        {
            archive.Sync(ref _busTime);
        }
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
        SetBus(data);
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
            SetBus(register < FirstPaddle + 2 ? (byte)0xff : _chip.ReadRegister(register));
        }
        else if (_core is { } core && (core.TotalTStates - _busTime) * Clock / PortableTvcCore.CpuClock > BusLifetime)
        {
            _bus = 0; // the value faded away
        }

        data = _bus;
    }

    private void SetBus(byte value)
    {
        _bus = value;
        _busTime = _core?.TotalTStates ?? 0;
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
