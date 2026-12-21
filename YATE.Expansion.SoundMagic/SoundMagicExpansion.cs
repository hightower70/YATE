using System.IO;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.Chips;
using YATE.Core.Emulation.Debug;
using YATE.Core.Emulation.States;
using YATE.AvaloniaExpansion;

namespace YATE.Expansion.SoundMagic;

/// <summary>
/// SoundMagic Multi Chip Sound Card expansion emulation.
/// Implements SN76489, SAA1099, and YM3812 (OPL2) sound chips.
/// </summary>
public sealed class SoundMagicExpansion : IPortableTvcCard, IPortableTvcPagedMemory, IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "SoundMagic";
    public const string SlotIndexSettingName = "SlotIndex";
    public const string RomFileNameSettingName = "RomFileName";

    private const int RomPageCount = 4;
    private const int RomPageSize = 8192;
    private const int RomSize = RomPageCount * RomPageSize;

    // TVC clock frequency for chips that need it
    private const uint SnClockFrequency = 3579545;
    private const uint YmClockFrequency = 3579545;
    private const ulong YmTimerPeriod = 72ul * PortableTvcCore.CpuClock; // a sample of the chip, 1/(both clocks) seconds is the unit

    private PortableTvcCore? _core;
    private int _audioChannelIndex = -1;

    private byte _pageRegister = 0xff;
    private readonly byte[] _cardRom;
    private int _pageIndex;
    private int _pageAddress;

    // All three sound chips
    private readonly SN76489 _sn76489 = new();
    private readonly SAA1099 _saa1099 = new();
    private readonly YM3812 _ym3812 = new();

    private readonly string _romFileName;
    private readonly int _slotIndex;
    private readonly IExpansionFileSystem _fileSystem;
    private byte _lastSnWrite;
    private byte _lastSaaControl;
    private byte _lastSaaAddress;
    private byte _lastYmControl;
    private byte _lastYmData;
    private ulong _ymTimerTStates; // the timers have run until this time
    private ulong _ymTimerPhase;

    public string Id => ExpansionId;
    public string DisplayName => "SoundMagic Multi Chip Sound Card";

    public SoundMagicExpansion(string romFileName, int slotIndex, IExpansionFileSystem fileSystem)
    {
        _romFileName = romFileName;
        _slotIndex = Math.Clamp(slotIndex, 0, 3);
        _fileSystem = fileSystem;
        _cardRom = new byte[RomSize];

        // Fill with 0xFF as default
        Array.Fill(_cardRom, (byte)0xFF);
    }

    public void Install(PortableTvcCore core)
    {
        _core = core;
        SoundMagicDebugStateStore.Reset();

        // Initialize sound chips
        uint sampleRate = (uint)core.Sound.SampleRate;
        _sn76489.Initialize(sampleRate, SnClockFrequency);
        _saa1099.Initialize(sampleRate);
        _ym3812.Initialize((int)YmClockFrequency, sampleRate);
        _ymTimerTStates = core.TotalTStates;

        // Load ROM
        LoadRom();

        // Open audio channel
        _audioChannelIndex = core.Sound.ExpansionAudio.OpenChannel(RenderAudio, core.TotalTStates);

        // Insert card into selected TVC card slot.
        core.CardSlots.InsertCard(_slotIndex, this);
        PublishDebugState();
    }

    public void Remove(PortableTvcCore core)
    {
        // Close audio channel
        if (_audioChannelIndex >= 0)
        {
            core.Sound.ExpansionAudio.CloseChannel(_audioChannelIndex);
        }

        core.CardSlots.RemoveCard(_slotIndex);
        core.Interrupt.SetSlotInterrupt(_slotIndex, false);

        _audioChannelIndex = -1;
        _core = null;
    }

    public void Reset()
    {
        SetPageSelection(0xff);
        _sn76489.Reset();
        _ym3812.Reset();
        UpdateInterrupt();
        _lastSnWrite = 0;
        _lastSaaControl = 0;
        _lastSaaAddress = 0;
        _lastYmControl = 0;
        _lastYmData = 0;
        PublishDebugState();
    }

    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        archive.ExpectRom(_cardRom, DisplayName);
        archive.Sync(ref _pageRegister);
        _sn76489.SyncState(archive);
        _saa1099.SyncState(archive);
        _ym3812.SyncState(archive);
        archive.Sync(ref _lastSnWrite);
        archive.Sync(ref _lastSaaControl);
        archive.Sync(ref _lastSaaAddress);
        archive.Sync(ref _lastYmControl);
        archive.Sync(ref _lastYmData);
        archive.Sync(ref _ymTimerTStates);
        archive.Sync(ref _ymTimerPhase);
        if (archive.IsLoading)
        {
            SetPageSelection(_pageRegister);
        }
    }

    public byte GetId()
    {
        return 0x03; // Card ID
    }

    public int PageCount => RomPageCount;
    public int PageIndex => _pageIndex;

    public byte MemoryRead(ushort address) => PeekPage(_pageIndex, address);

    public byte PeekPage(int page, ushort pageAddress)
    {
        int romAddress = (pageAddress & 0x1fff) + page * RomPageSize;

        if (romAddress < _cardRom.Length)
        {
            return _cardRom[romAddress];
        }

        return 0xff;
    }

    public void MemoryWrite(ushort address, byte data)
    {
        // ROM is read-only, no writes
    }

    public void PortRead(ushort address, ref byte data)
    {
        // Only the YM3812 can be read
        data = 0xff;
        if ((address & 0x07) == 0x04 && _core is not null)
        {
            AdvanceYmTimers(_core.TotalTStates);
            data = _ym3812.ReadStatus();
        }
    }

    public void PortWrite(ushort address, byte data)
    {
        // Dispatch to specific port handlers based on address
        switch (address & 0x0f)
        {
            case 0x00:
            case 0x01:
                PortWrite00H(address, data);
                break;
            case 0x02:
                PortWrite02H(address, data);
                break;
            case 0x03:
                PortWrite03H(address, data);
                break;
            case 0x04:
                PortWrite04H(address, data);
                break;
            case 0x05:
                PortWrite05H(address, data);
                break;
            case 0x06:
            case 0x07:
                PortWrite06H(address, data);
                break;
        }
    }

    public void PeriodicCallback(ulong cpuTStates)
    {
        AdvanceYmTimers(cpuTStates);
    }

    private void PortWrite00H(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _sn76489.WriteRegister(data);
        _lastSnWrite = data;
        PublishDebugState();
    }

    private void PortWrite01H(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _sn76489.WriteRegister(data);
        _lastSnWrite = data;
        PublishDebugState();
    }

    private void PortWrite02H(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _saa1099.WriteControlRegister(data);
        _lastSaaControl = data;
        PublishDebugState();
    }

    private void PortWrite03H(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _saa1099.WriteAddressRegister(data);
        _lastSaaAddress = data;
        PublishDebugState();
    }

    private void PortWrite04H(ushort portAddress, byte data)
    {
        AdvanceAudio();
        _ym3812.WriteControlRegister(data);
        _lastYmControl = data;
        PublishDebugState();
    }

    private void PortWrite05H(ushort portAddress, byte data)
    {
        AdvanceAudio();
        AdvanceYmTimers(_core?.TotalTStates ?? 0);
        _ym3812.WriteDataRegister(data);
        UpdateInterrupt();
        _lastYmData = data;
        PublishDebugState();
    }

    private void PortWrite06H(ushort portAddress, byte data)
    {
        SetPageSelection(data);
    }

    private void PortWrite07H(ushort portAddress, byte data)
    {
        SetPageSelection(data);
    }

    private void SetPageSelection(byte registerValue)
    {
        _pageRegister = registerValue;
        _pageIndex = _pageRegister & 0x03;
        _pageAddress = _pageIndex * RomPageSize;
        PublishDebugState();
    }

    private void AdvanceYmTimers(ulong tStates)
    {
        if (_ym3812.IsTimerPlaying)
        {
            AdvanceAudio();
        }

        // The clock starts again at 0 when the machine is switched on.
        ulong elapsed = tStates >= _ymTimerTStates ? tStates - _ymTimerTStates : 0;
        _ymTimerTStates = tStates;
        _ymTimerPhase += elapsed * YmClockFrequency;
        _ym3812.AdvanceTimers((int)(_ymTimerPhase / YmTimerPeriod));
        _ymTimerPhase %= YmTimerPeriod;
        UpdateInterrupt();
    }

    private void UpdateInterrupt() => _core?.Interrupt.SetSlotInterrupt(_slotIndex, _ym3812.IsInterruptRequested);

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
            int leftSample = 0;
            int rightSample = 0;

            // Mix all three sound chips
            _sn76489.RenderAudioStream(ref leftSample, ref rightSample);
            _saa1099.RenderAudioStream(ref leftSample, ref rightSample);
            _ym3812.RenderAudioStream(ref leftSample, ref rightSample);

            // Keep legacy SoundMagic mixing gain to avoid clipping.
            int mixedLeft = leftSample / 3;
            int mixedRight = rightSample / 3;
            buffer[samplePosition++] += mixedLeft;
            buffer[samplePosition++] += mixedRight;

            int mono = (mixedLeft + mixedRight) / 2;
            if (mono > short.MaxValue)
            {
                mono = short.MaxValue;
            }
            else if (mono < short.MinValue)
            {
                mono = short.MinValue;
            }

            SoundMagicDebugStateStore.AppendWaveformSample((short)mono);
        }
    }

    private void PublishDebugState()
    {
        SN76489DebugSnapshot snSnapshot = _sn76489.CreateDebugSnapshot();
        SAA1099DebugSnapshot saaSnapshot = _saa1099.CreateDebugSnapshot();
        YM3812DebugSnapshot ymSnapshot = _ym3812.CreateDebugSnapshot();
        SoundMagicDebugStateStore.UpdateState(
            _pageRegister,
            _pageIndex,
            _lastSnWrite,
            _lastSaaControl,
            _lastSaaAddress,
            _lastYmControl,
            _lastYmData,
            snSnapshot,
            saaSnapshot,
            ymSnapshot);
    }

    private void LoadRom()
    {
        if (string.IsNullOrEmpty(_romFileName))
        {
            // Load from embedded resource
            LoadRomFromResource();
        }
        else
        {
            // Load from file
            LoadRomFromFile(_romFileName);
        }
    }

    private void LoadRomFromResource()
    {
        try
        {
            var assembly = typeof(SoundMagicExpansion).Assembly;
            using var stream = assembly.GetManifestResourceStream("YATE.Expansion.SoundMagic.Resources.sndmx-fw-v1.0.1.bin");

            if (stream is not null)
            {
                stream.Read(_cardRom, 0, Math.Min((int)stream.Length, _cardRom.Length));
            }
        }
        catch
        {
            // If loading fails, ROM remains filled with 0xFF
        }
    }

    private void LoadRomFromFile(string fileName)
    {
        try
        {
            string fullPath = _fileSystem.ResolveConfiguredPath(fileName);
            if (_fileSystem.FileExists(fullPath))
            {
                var romData = _fileSystem.ReadAllBytes(fullPath);
                Array.Copy(romData, _cardRom, Math.Min(romData.Length, _cardRom.Length));
            }
            else
            {
                LoadRomFromResource();
            }
        }
        catch
        {
            // If loading fails, fall back to resource
            LoadRomFromResource();
        }
    }
}
