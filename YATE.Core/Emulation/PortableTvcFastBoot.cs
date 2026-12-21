#nullable enable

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

    /// <summary>DEL: the editor gets this key too, and with nothing to delete it leaves the cursor where it is.</summary>
    private const HostKey LogoKey = HostKey.Back;

    private const ushort OsEntry = 0x0030;
    private const byte KeyboardClass = 0x90;    // 91h-9Fh: keyboard functions
    private const byte EditorReadChar = 0xa1;   // the editor reads a line: BASIC is at its prompt
    private const byte EditorReadBlock = 0xa2;

    private readonly PortableTvcCore _core;
    private int _keyFramesLeft;
    private int _keyPresses;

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

            if (Frames >= FrameLimit)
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

    private void Observe()
    {
        ushort pc = _core.Cpu.Registers.PC;
        if (_core.Memory.IsCartridgeLoaded && _core.Memory.IsCartridgeMapped(pc))
        {
            End(PortableTvcFastBootState.HandedOver);
            return;
        }

        // Only the operating system's own entry, JP 0B23h, is followed by a function byte.
        if (pc != OsEntry || _core.Memory.Peek(OsEntry) != 0xc3 || _core.Memory.PeekWord(OsEntry + 1) != 0x0b23)
        {
            return;
        }

        ushort functionAddress = _core.Memory.PeekWord(_core.Cpu.Registers.SP);
        byte function = _core.Memory.Peek(functionAddress);
        bool calledFromRom = _core.Memory.IsInternalRomMapped(functionAddress);
        if (function is EditorReadChar or EditorReadBlock)
        {
            End(PortableTvcFastBootState.Ready);
        }
        else if ((function & 0xf0) == KeyboardClass && (function & 0x0f) != 0)
        {
            if (!calledFromRom)
            {
                End(PortableTvcFastBootState.HandedOver); // e.g. a card's own menu: the choice is the user's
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
