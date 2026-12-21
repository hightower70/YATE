using System;
using System.IO;
using System.Linq;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;
using YATE.Core.Platform;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.GameCard;

public sealed class GameCardExpansion : IPortableTvcCard, IPortableTvcPagedMemory, IPortableTvcExpansion, IPortableTvcDisplayMouseInputReceiver, IPortableTvcDisplayMouseInputSubscriptionProvider, IPortableTvcState
{
    public const string ExpansionId = "GameCard";
    public const string SlotIndexSettingName = "SlotIndex";
    public const string RomFileNameSettingName = "ROMFileName";
    public const string Joystick3DeviceIdSettingName = "Joystick3DeviceId";
    public const string Joystick3DeviceIndexSettingName = "Joystick3DeviceIndex";
    public const string Joystick3LeftChannelSettingName = "Joystick3LeftChannel";
    public const string Joystick3LeftThresholdSettingName = "Joystick3LeftThreshold";
    public const string Joystick3RightChannelSettingName = "Joystick3RightChannel";
    public const string Joystick3RightThresholdSettingName = "Joystick3RightThreshold";
    public const string Joystick3UpChannelSettingName = "Joystick3UpChannel";
    public const string Joystick3UpThresholdSettingName = "Joystick3UpThreshold";
    public const string Joystick3DownChannelSettingName = "Joystick3DownChannel";
    public const string Joystick3DownThresholdSettingName = "Joystick3DownThreshold";
    public const string Joystick3FireChannelSettingName = "Joystick3FireChannel";
    public const string Joystick3FireThresholdSettingName = "Joystick3FireThreshold";
    public const string Joystick3AccelerationChannelSettingName = "Joystick3AccelerationChannel";
    public const string Joystick3AccelerationThresholdSettingName = "Joystick3AccelerationThreshold";
    public const string Joystick3InputModeSettingName = "Joystick3InputMode";
    public const string Joystick3MouseSensitivityDivisorSettingName = "Joystick3MouseSensitivityDivisor";
    public const string Joystick4DeviceIdSettingName = "Joystick4DeviceId";
    public const string Joystick4DeviceIndexSettingName = "Joystick4DeviceIndex";
    public const string Joystick4LeftChannelSettingName = "Joystick4LeftChannel";
    public const string Joystick4LeftThresholdSettingName = "Joystick4LeftThreshold";
    public const string Joystick4RightChannelSettingName = "Joystick4RightChannel";
    public const string Joystick4RightThresholdSettingName = "Joystick4RightThreshold";
    public const string Joystick4UpChannelSettingName = "Joystick4UpChannel";
    public const string Joystick4UpThresholdSettingName = "Joystick4UpThreshold";
    public const string Joystick4DownChannelSettingName = "Joystick4DownChannel";
    public const string Joystick4DownThresholdSettingName = "Joystick4DownThreshold";
    public const string Joystick4FireChannelSettingName = "Joystick4FireChannel";
    public const string Joystick4FireThresholdSettingName = "Joystick4FireThreshold";
    public const string Joystick4AccelerationChannelSettingName = "Joystick4AccelerationChannel";
    public const string Joystick4AccelerationThresholdSettingName = "Joystick4AccelerationThreshold";
    public const string Joystick4InputModeSettingName = "Joystick4InputMode";
    public const string Joystick4MouseSensitivityDivisorSettingName = "Joystick4MouseSensitivityDivisor";

    private const int RomPageCount = 8;
    private const int RomPageSize = 8192;
    private const int MaxRomSize = RomPageCount * RomPageSize;
    private const uint SnClock = 3125000;
    private const int JoystickRefreshRateMs = 20;

    private readonly byte[] _rom = new byte[MaxRomSize];
    private readonly SN76489 _soundChip = new();
    private readonly PortableTvcJoystick _joystick3 = new();
    private readonly PortableTvcJoystick _joystick4 = new();
    private readonly string _romFileName;
    private readonly int _slotIndex;
    private readonly PortableTvcJoystickSettings _joystick3Settings;
    private readonly PortableTvcJoystickSettings _joystick4Settings;
    private readonly GameCardJoystickInputMode _joystick3InputMode;
    private readonly GameCardJoystickInputMode _joystick4InputMode;
    private readonly GameCardQuadratureMouse _joystick3Mouse;
    private readonly GameCardQuadratureMouse _joystick4Mouse;
    private readonly GameCardJoystickPulseMouse _joystick3PulseMouse;
    private readonly GameCardJoystickPulseMouse _joystick4PulseMouse;
    private readonly IHostJoystickInput _joystickInput;
    private readonly IExpansionFileSystem _fileSystem;

    private PortableTvcCore? _core;
    private int _pageIndex = 7;
    private int _pageAddress = 7 * RomPageSize;
    private bool _soundChipEnable;
    private int _audioChannelIndex = -1;
    private ulong _joystickRefreshTimestamp;
    private byte _lastSnWrite;
    private byte _lastPageRegister;
    private byte _joystick3Register = 0xFF;
    private byte _joystick4Register = 0xFF;

    public string Id => ExpansionId;
    public string DisplayName => "Game Card";
    public bool IsDisplayMouseInputSubscribed =>
        _joystick3InputMode == GameCardJoystickInputMode.QuadratureMouse ||
        _joystick3InputMode == GameCardJoystickInputMode.JoystickPulseMouse ||
        _joystick4InputMode == GameCardJoystickInputMode.QuadratureMouse ||
        _joystick4InputMode == GameCardJoystickInputMode.JoystickPulseMouse;

    public GameCardExpansion(
        string romFileName,
        int slotIndex,
        PortableTvcJoystickSettings joystick3Settings,
        PortableTvcJoystickSettings joystick4Settings,
        GameCardJoystickInputMode joystick3InputMode,
        GameCardJoystickInputMode joystick4InputMode,
        int joystick3MouseSensitivityDivisor,
        int joystick4MouseSensitivityDivisor,
        IHostJoystickInput joystickInput,
        IExpansionFileSystem fileSystem)
    {
        _romFileName = romFileName;
        _slotIndex = slotIndex;
        _joystick3Settings = joystick3Settings;
        _joystick4Settings = joystick4Settings;
        _joystick3InputMode = joystick3InputMode;
        _joystick4InputMode = joystick4InputMode;
        _joystick3Mouse = new GameCardQuadratureMouse(joystick3MouseSensitivityDivisor);
        _joystick4Mouse = new GameCardQuadratureMouse(joystick4MouseSensitivityDivisor);
        _joystick3PulseMouse = new GameCardJoystickPulseMouse(joystick3MouseSensitivityDivisor);
        _joystick4PulseMouse = new GameCardJoystickPulseMouse(joystick4MouseSensitivityDivisor);
        _joystickInput = joystickInput;
        _fileSystem = fileSystem;

        Array.Fill(_rom, (byte)0xFF);
        LoadRom();
    }

    public void Install(PortableTvcCore core)
    {
        _core = core;
        GameCardDebugStateStore.Reset();

        // Initialize sound chip
        _soundChip.Initialize((uint)core.Sound.SampleRate, SnClock);

        // Configure joysticks
        ResolveJoystickDeviceIndex(_joystick3Settings);
        ResolveJoystickDeviceIndex(_joystick4Settings);
        _joystick3.Configure(_joystick3Settings, _joystickInput);
        _joystick4.Configure(_joystick4Settings, _joystickInput);

        // Register audio rendering callback
        _audioChannelIndex = core.Sound.ExpansionAudio.OpenChannel(RenderAudio, core.TotalTStates);

        // Insert card into the configured host slot.
        core.CardSlots.InsertCard(_slotIndex, this);

        PublishDebugState();
    }

    public void Remove(PortableTvcCore core)
    {
        if (_audioChannelIndex >= 0)
        {
            core.Sound.ExpansionAudio.CloseChannel(_audioChannelIndex);
            _audioChannelIndex = -1;
        }

        _joystick3.Dispose();
        _joystick4.Dispose();

        core.CardSlots.RemoveCard(_slotIndex);

        _core = null;
    }

    public void Reset()
    {
        _soundChipEnable = false;
        _pageIndex = 7;
        _pageAddress = _pageIndex * RomPageSize;
        _lastPageRegister = 0;
        _lastSnWrite = 0;
        _joystick3Register = 0xFF;
        _joystick4Register = 0xFF;
        _soundChip.Reset();
        PublishDebugState();
    }

    /// <summary>The mice and the joysticks belong to the host. Only what the program has got from them is saved.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        archive.ExpectRom(_rom, DisplayName);
        archive.Sync(ref _pageIndex, 0, RomPageCount - 1);
        _pageAddress = _pageIndex * RomPageSize;
        archive.Sync(ref _soundChipEnable);
        archive.Sync(ref _joystickRefreshTimestamp);
        archive.Sync(ref _lastSnWrite);
        archive.Sync(ref _lastPageRegister);
        archive.Sync(ref _joystick3Register);
        archive.Sync(ref _joystick4Register);
        _soundChip.SyncState(archive);
        if (archive.IsLoading)
        {
            _joystick3PulseMouse.EndPulses();
            _joystick4PulseMouse.EndPulses();
            PublishDebugState();
        }
    }

    public byte GetId()
    {
        return 0x03; // Game Card ID
    }

    public byte MemoryRead(ushort address)
    {
        return PeekPage(_pageIndex, address);
    }

    public int PageCount => RomPageCount;
    public int PageIndex => _pageIndex;

    public byte PeekPage(int page, ushort pageAddress)
    {
        int romAddress = (pageAddress & 0x1fff) + page * RomPageSize;
        return romAddress < _rom.Length ? _rom[romAddress] : (byte)0xFF;
    }

    public void MemoryWrite(ushort address, byte data)
    {
        // ROM is read-only
    }

    public void PortRead(ushort address, ref byte data)
    {
        switch (address & 0x0f)
        {
            case 0x02: // Joystick 3
                data = _joystick3Register;
                break;

            case 0x03: // Joystick 4
                data = _joystick4Register;
                break;

            default:
                data = 0xff;
                break;
        }

            PublishDebugState();
    }

    public void PortWrite(ushort address, byte data)
    {
        switch (address & 0x0f)
        {
            case 0x00: // Sound chip
                // Keep register writes even when output is disabled.
                // Original implementation latched SN76489 state regardless of enable bit.
                AdvanceAudio();
                _soundChip.WriteRegister(data);
                _lastSnWrite = data;
                PublishDebugState();
                break;

            case 0x0f: // Page register and sound enable
                _pageIndex = data & 0x07;
                _pageAddress = _pageIndex * RomPageSize;
                _soundChipEnable = (data & 0x08) != 0;
                _lastPageRegister = data;
                PublishDebugState();
                break;
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        // Refresh joystick state periodically
        if (_core == null) return;

        ulong elapsed = cpuTStates - _joystickRefreshTimestamp;
        if (elapsed >= JoystickRefreshRateMs * PortableTvcCore.CpuClock / 1000)
        {
            _joystickRefreshTimestamp = cpuTStates;

            _joystick3Register = _core.HostInput.Read(
                () => ReadInput(_joystick3InputMode, _joystick3, _joystick3Mouse, _joystick3PulseMouse, cpuTStates), _joystick3Register);
            _joystick4Register = _core.HostInput.Read(
                () => ReadInput(_joystick4InputMode, _joystick4, _joystick4Mouse, _joystick4PulseMouse, cpuTStates), _joystick4Register);
            PublishDebugState();
        }
    }

    private static byte ReadInput(
        GameCardJoystickInputMode mode,
        PortableTvcJoystick joystick,
        GameCardQuadratureMouse mouse,
        GameCardJoystickPulseMouse pulseMouse,
        ulong cpuTStates)
    {
        switch (mode)
        {
            case GameCardJoystickInputMode.QuadratureMouse:
                return mouse.GetStateByte();

            case GameCardJoystickInputMode.JoystickPulseMouse:
                return pulseMouse.GetStateByte(cpuTStates);

            default:
                joystick.Update();
                return ReadGamepad(joystick);
        }
    }

    /// <summary>The state of a gamepad; the card has other bits for it than the TVC's own joystick ports.</summary>
    private static byte ReadGamepad(PortableTvcJoystick joystick)
    {
        int pressed = 0;
        pressed |= joystick.Up ? 0x01 : 0;
        pressed |= joystick.Down ? 0x02 : 0;
        pressed |= joystick.Left ? 0x04 : 0;
        pressed |= joystick.Right ? 0x08 : 0;
        pressed |= joystick.Fire ? 0x10 : 0;

        return (byte)~pressed;
    }

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input)
    {
        if (_joystick3InputMode == GameCardJoystickInputMode.QuadratureMouse)
        {
            _joystick3Mouse.OnDisplayMouseInput(input);
        }
        else if (_joystick3InputMode == GameCardJoystickInputMode.JoystickPulseMouse)
        {
            _joystick3PulseMouse.OnDisplayMouseInput(input);
        }

        if (_joystick4InputMode == GameCardJoystickInputMode.QuadratureMouse)
        {
            _joystick4Mouse.OnDisplayMouseInput(input);
        }
        else if (_joystick4InputMode == GameCardJoystickInputMode.JoystickPulseMouse)
        {
            _joystick4PulseMouse.OnDisplayMouseInput(input);
        }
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
        if (!_soundChipEnable)
        {
            for (int sampleIndex = startSampleIndex; sampleIndex < endSampleIndex; sampleIndex++)
            {
                GameCardDebugStateStore.AppendWaveformSample(0);
            }

            return;
        }

        int samplePosition = startSampleIndex * 2;
        for (int sampleIndex = startSampleIndex; sampleIndex < endSampleIndex; sampleIndex++)
        {
            int leftSample = 0;
            int rightSample = 0;
            _soundChip.RenderAudioStream(ref leftSample, ref rightSample);
            buffer[samplePosition++] += leftSample;
            buffer[samplePosition++] += rightSample;

            int mono = (leftSample + rightSample) / 2;
            if (mono > short.MaxValue)
            {
                mono = short.MaxValue;
            }
            else if (mono < short.MinValue)
            {
                mono = short.MinValue;
            }

            GameCardDebugStateStore.AppendWaveformSample((short)mono);
        }
    }

    private void PublishDebugState()
    {
        SN76489DebugSnapshot snSnapshot = _soundChip.CreateDebugSnapshot();
        GameCardDebugStateStore.UpdateState(
            _soundChipEnable,
            _pageIndex,
            _lastPageRegister,
            _lastSnWrite,
            _joystick3Register,
            _joystick4Register,
            snSnapshot);
    }

    private void LoadRom()
    {
        if (string.IsNullOrEmpty(_romFileName))
        {
            LoadRomFromResource();
        }
        else
        {
            LoadRomFromFile(_romFileName);
        }
    }

    private void LoadRomFromResource()
    {
        try
        {
            var assembly = typeof(GameCardExpansion).Assembly;
            const string resourceName = "YATE.Expansion.GameCard.Resources.GameCard.bin";

            using var stream = assembly.GetManifestResourceStream(resourceName);
            if (stream != null)
            {
                stream.Read(_rom, 0, Math.Min((int)stream.Length, MaxRomSize));
            }
        }
        catch
        {
            // ROM remains filled with 0xFF
        }
    }

    private void LoadRomFromFile(string fileName)
    {
        try
        {
            string fullPath = _fileSystem.ResolveConfiguredPath(fileName);
            if (_fileSystem.FileExists(fullPath))
            {
                byte[] fileData = _fileSystem.ReadAllBytes(fullPath);
                int copyLength = Math.Min(fileData.Length, MaxRomSize);
                Array.Copy(fileData, 0, _rom, 0, copyLength);
                return;
            }

            LoadRomFromResource();
        }
        catch
        {
            // Fall back to resource
            LoadRomFromResource();
        }
    }

    private void ResolveJoystickDeviceIndex(PortableTvcJoystickSettings settings)
    {
        if (settings.DeviceIndex >= 0)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(settings.DeviceId) ||
            string.Equals(settings.DeviceId, "none", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        HostJoystickInfo? joystickInfo = _joystickInput
            .GetAvailableJoysticks()
            .FirstOrDefault(info => string.Equals(info.Id, settings.DeviceId, StringComparison.OrdinalIgnoreCase));

        if (joystickInfo is not null)
        {
            settings.DeviceIndex = joystickInfo.DeviceIndex;
        }
    }
}
