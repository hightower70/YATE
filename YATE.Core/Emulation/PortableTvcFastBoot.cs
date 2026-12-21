#nullable enable

using YATE.Core.Emulation.States;
using YATE.Core.Platform;

namespace YATE.Core.Emulation;

public enum PortableTvcFastBootState
{
    Booting,

    /// <summary>BASIC waits for a line.</summary>
    Ready,

    /// <summary>A cartridge or a program of a card took over; it needs the user, so it continues at normal speed.</summary>
    HandedOver,

    TimedOut
}

/// <summary>
/// Takes a cold machine through the start-up logo, which waits for a key, to the BASIC prompt. It runs without
/// drawing and as fast as the host allows. It follows the calls to the operating system (RST 30h with a function
/// byte), so it needs no addresses of a particular ROM version. The idea comes from FreeTVC's autostart (GPL-3).
/// </summary>
public sealed class PortableTvcFastBoot
{
    private const int FrameLimit = 600; // the logo asks for its key at frame 311 to 317
    private const int KeyFrames = 4;
    private const int MaxKeyPresses = 3;
    private const int CartridgeFrames = 500; // enough for the whole logo after a cartridge has set itself up

    /// <summary>DEL: the editor gets this key too, and with nothing to delete it leaves the cursor where it is.</summary>
    private const HostKey LogoKey = HostKey.Back;

    private const ushort OsVector = 0x0030;
    private const ushort OsEntry = 0x0b23;
    private const byte KeyboardClass = 0x90;    // 91h-9Fh: keyboard functions
    private const byte EditorReadChar = 0xa1;   // the editor reads a line: BASIC is at its prompt
    private const byte EditorReadBlock = 0xa2;

    private readonly PortableTvcCore _core;
    private int _keyFramesLeft;
    private int _keyPresses;

    // The machine at the moment when a cartridge got control. Some only set themselves up and let the start go on.
    private byte[]? _beforeCartridge;
    private int _cartridgeFramesLeft;

    public PortableTvcFastBoot(PortableTvcCore core)
    {
        _core = core;
        _core.Video.RenderingEnabled = false;
    }

    public PortableTvcFastBootState State { get; private set; } = PortableTvcFastBootState.Booting;
    public int Frames { get; private set; }

    /// <summary>Runs up to the end of the frame, or less if the boot ends. Returns false when it has ended.</summary>
    public bool RunFrame()
    {
        bool frameCompleted = false;
        while (State == PortableTvcFastBootState.Booting && !frameCompleted)
        {
            if (_core.IsInstructionBoundary)
            {
                Observe();
            }

            if (State == PortableTvcFastBootState.Booting)
            {
                _core.StepWithoutSnapshots(out frameCompleted);
            }
        }

        if (frameCompleted)
        {
            Frames++;
            if (_keyFramesLeft > 0 && --_keyFramesLeft == 0)
            {
                _core.Keyboard.KeyUp(LogoKey, HostKeyModifiers.None);
            }

            if (_beforeCartridge is not null && --_cartridgeFramesLeft == 0)
            {
                HandOver();
            }
            else if (_beforeCartridge is null && Frames >= FrameLimit)
            {
                End(PortableTvcFastBootState.TimedOut);
            }
        }

        return State == PortableTvcFastBootState.Booting;
    }

    /// <summary>Gives the machine back in its present state, to continue at normal speed.</summary>
    public void Cancel()
    {
        if (State == PortableTvcFastBootState.Booting)
        {
            End(PortableTvcFastBootState.HandedOver);
        }
    }

    /// <summary>A cartridge or a card needs the user, who gets the machine as it was when a cartridge took over.</summary>
    private void HandOver()
    {
        End(PortableTvcFastBootState.HandedOver);
        if (_beforeCartridge is not null)
        {
            _core.SyncState(StateArchive.ForLoading(_beforeCartridge));
        }
    }

    private bool TryKeepState()
    {
        try
        {
            StateArchive archive = StateArchive.ForSaving();
            _core.SyncState(archive);
            _beforeCartridge = archive.ToArray();
            _cartridgeFramesLeft = CartridgeFrames;

            return true;
        }
        catch (NotSupportedException)
        {
            return false; // a card without states
        }
    }

    private void Observe()
    {
        ushort pc = _core.Cpu.Registers.PC;
        if (_beforeCartridge is null && _core.Memory.IsCartridgeLoaded && _core.Memory.IsCartridgeMapped(pc) && !TryKeepState())
        {
            HandOver();
            return;
        }

        // The vector is JP 0B23h, or JP to a cartridge that serves some functions itself and passes on the others.
        if (pc != OsEntry || _core.Memory.Peek(OsVector) != 0xc3)
        {
            return;
        }

        ushort functionAddress = _core.Memory.PeekWord(_core.Cpu.Registers.SP);
        byte function = _core.Memory.Peek(functionAddress);
        bool calledFromRom = _core.Memory.IsInternalRomMapped(functionAddress);
        if (function is EditorReadChar or EditorReadBlock)
        {
            if (!_core.Memory.IsCartridgeMapped(0xc000))
            {
                End(PortableTvcFastBootState.Ready);
            }
            else
            {
                HandOver();
            }
        }
        else if ((function & 0xf0) == KeyboardClass && (function & 0x0f) != 0)
        {
            if (!calledFromRom)
            {
                HandOver(); // e.g. a card's own menu: the choice is the user's
            }
            else if (_keyFramesLeft == 0 && _keyPresses < MaxKeyPresses)
            {
                _keyPresses++;
                _keyFramesLeft = KeyFrames;
                _core.Keyboard.KeyDown(LogoKey, HostKeyModifiers.None);
            }
        }
    }

    private void End(PortableTvcFastBootState state)
    {
        State = state;
        if (_keyFramesLeft > 0)
        {
            _keyFramesLeft = 0;
            _core.Keyboard.KeyUp(LogoKey, HostKeyModifiers.None);
        }

        _core.Video.RenderingEnabled = true;
    }
}
