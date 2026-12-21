using System;
using System.Collections.Generic;
using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.TVC256k;

/// <summary>
/// TVC256k++ expansion. It is both a slot card (IO ports + IO ROM window) and a memory expansion
/// (U2/U3 banked RAM), so <see cref="Install"/> wires up both.
/// </summary>
public sealed class Tvc256kExpansion : IPortableTvcExpansion, IPortableTvcConfigurableExpansion, IPortableTvcDisplayMouseInputReceiver, IPortableTvcDisplayMouseInputSubscriptionProvider, IPortableTvcState
{
    public const string ExpansionId = "TVC256k";
    public const string SlotIndexSettingName = "SlotIndex";
    public const string UsbModeSettingName = "UsbMode";
    public const string MouseSpeedSettingName = "MouseSpeed";

    private readonly int _slotIndex;
    private readonly Tvc256kRegisterFile _registers;
    private readonly Tvc256kMemory _memory;
    private readonly Tvc256kCard _card;
    private readonly Tvc256kFileSystem _fileSystem;
    private readonly Tvc256kSound _sound;
    private readonly Tvc256kUsbModeState _usbMode;
    private readonly Tvc256kMouse _mouse;
    private readonly Tvc256kVideo _video;
    private readonly Tvc256kGraphics _graphics;
    private readonly Tvc256kLogger _logger;

    internal Tvc256kExpansion(
        int slotIndex,
        Tvc256kCardConfig config,
        IExpansionFileSystem fileSystem,
        Tvc256kUsbMode initialUsbMode,
        byte initialMouseSpeed)
    {
        _slotIndex = slotIndex;

        _registers = new Tvc256kRegisterFile();

        _memory = new Tvc256kMemory();
        _memory.RegisterInto(_registers);
        // Boot with the default font + winter demo bitmap the real card's firmware preloads.
        Tvc256kDefaultGraphics.LoadInto(_memory.FastRam);

        RegisterFirmwareVersion();

        _card = new Tvc256kCard(_registers, config.RomFileName, fileSystem);

        _usbMode = new Tvc256kUsbModeState(initialUsbMode);
        _usbMode.Changed += (_, _) => ConfigurationChanged?.Invoke(this, EventArgs.Empty);

        _logger = Tvc256kLogger.Create(fileSystem);
        _registers.SetDiagnosticLogger(_logger);

        _video = new Tvc256kVideo(_memory, _logger);
        _video.RegisterInto(_registers);

        _graphics = new Tvc256kGraphics(_memory, _video);
        _graphics.RegisterInto(_registers);

        _fileSystem = new Tvc256kFileSystem(_registers, _card.IoRam, _memory, fileSystem, config, _usbMode, _graphics, _logger);

        _mouse = new Tvc256kMouse(_usbMode);
        _mouse.SetInitialSpeed(initialMouseSpeed);
        _mouse.RegisterInto(_registers);
        // The $D5 speed persists in the card flash, so re-persist whenever the guest changes it.
        _mouse.SpeedChanged += (_, _) => ConfigurationChanged?.Invoke(this, EventArgs.Empty);

        _sound = new Tvc256kSound();
        _sound.RegisterInto(_registers);
        _sound.SetFilterEnabled(config.SidFilter);

        // A TVC reset restores the whole card to its power-on state.
        _card.OnReset = ResetCard;
    }

    /// <summary>
    /// Restores the card to its power-on state on a TVC reset: every subsystem's registers/buffers are
    /// cleared and the default graphics (font, winter bitmap, sprites, blank white text screen) are
    /// reloaded into fast RAM. Flash-persisted state (mouse speed) and drive contents are kept.
    /// </summary>
    private void ResetCard()
    {
        _memory.Reset();
        Tvc256kDefaultGraphics.LoadInto(_memory.FastRam);
        _video.Reset();
        _graphics.Reset();
        _sound.Reset();
        _fileSystem.Reset();
        _mouse.Reset();
    }

    public string Id => ExpansionId;
    public string DisplayName => "TVC256k++ Card";
    public bool IsDisplayMouseInputSubscribed => _usbMode.Mode == Tvc256kUsbMode.Mouse;

    public event EventHandler? ConfigurationChanged;

    public void OnDisplayMouseInput(PortableTvcDisplayMouseInput input) => _mouse.OnDisplayMouseInput(input);

    public IReadOnlyList<PortableTvcExpansionMenuItem> GetMenuItems()
    {
        return
        [
            new PortableTvcExpansionMenuItem
            {
                Text = "USB Mode",
                Items =
                [
                    new PortableTvcExpansionMenuItem
                    {
                        Text = "Drive",
                        IsChecked = _usbMode.Mode == Tvc256kUsbMode.Drive,
                        Invoke = () => _usbMode.Mode = Tvc256kUsbMode.Drive
                    },
                    new PortableTvcExpansionMenuItem
                    {
                        Text = "Mouse",
                        IsChecked = _usbMode.Mode == Tvc256kUsbMode.Mouse,
                        Invoke = () => _usbMode.Mode = Tvc256kUsbMode.Mouse
                    }
                ]
            }
        ];
    }

    public IReadOnlyDictionary<string, string> GetPersistentSettings()
    {
        return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [UsbModeSettingName] = _usbMode.Mode.ToString(),
            [MouseSpeedSettingName] = _mouse.Speed.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
    }

    /// <summary>
    /// Everything on the card: the RAM, the chips, the PSRAM drive and a mounted disk image. The files in the USB and flash
    /// folders are not part of it, only which of them are open. The mouse and the choice of the USB device belong to the host.
    /// </summary>
    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        archive.ExpectRom(_card.Rom, DisplayName);
        _registers.SyncState(archive);
        _card.SyncState(archive);
        _sound.SyncState(archive);
        _graphics.SyncState(archive);
        _mouse.SyncState(archive);
        _memory.SyncState(archive);
        _video.SyncState(archive);
        _fileSystem.SyncState(archive);
    }

    private void SetHostInput(PortableTvcHostInput? hostInput)
    {
        _logger.HostInput = hostInput;
        _mouse.HostInput = hostInput;
        _fileSystem.HostInput = hostInput;
    }

    public void Install(PortableTvcCore core)
    {
        SetHostInput(core.HostInput);
        _memory.Attach(core.Memory);
        _sound.Attach(core);
        core.CardSlots.InsertCard(_slotIndex, _card);
        core.Video.SetOverlaySource(_video);
        _video.AttachInterrupt(core.Interrupt.SetExpansionInterrupt);
        _video.AttachRasterLine(() => core.Video.OverlayRasterLine);

        // The wide border mirrors the TVC border colour by default; snoop port $00 like any other write
        // (the port handlers are multicast, so this observes without disturbing the TVC's own handler).
        _video.SetTvcBorderColorPort(core.Ports.GetLastWrittenValue(0x00));
        core.Ports.AddPortWriter(0x00, OnTvcBorderPortWrite);

        Tvc256kStatusStore.SetProvider(CreateStatusSnapshot);
    }

    public void Remove(PortableTvcCore core)
    {
        Tvc256kStatusStore.ClearProvider(CreateStatusSnapshot);
        _video.DetachInterrupt();
        core.Ports.RemovePortWriter(0x00, OnTvcBorderPortWrite);
        core.Video.SetOverlaySource(null);
        core.CardSlots.RemoveCard(_slotIndex);
        _memory.Detach();
        _sound.Detach();
        _fileSystem.CloseAll();
        SetHostInput(null);
    }

    private void OnTvcBorderPortWrite(ushort address, byte data) => _video.SetTvcBorderColorPort(data);

    private Tvc256kStatusSnapshot CreateStatusSnapshot()
    {
        return new Tvc256kStatusSnapshot(
            _fileSystem.DescribeActiveDrive(),
            _memory.DescribeU2(),
            _memory.DescribeU3(),
            _card.RomBank,
            _sound.Chip.CreateDebugSnapshot(),
            [], // waveform samples are filled in by the status store
            _video.CreateSpriteSnapshots());
    }

    private void RegisterFirmwareVersion()
    {
        _registers.MapReadOnly(Tvc256kRegisters.REG_FW_VERSION_MAJOR, static _ => 1);
        _registers.MapReadOnly(Tvc256kRegisters.REG_FW_VERSION_MINOR, static _ => 0);
    }
}
