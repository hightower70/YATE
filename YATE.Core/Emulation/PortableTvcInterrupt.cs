using System.Runtime.CompilerServices;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

/// <summary>What requests interrupts. The cursor and the sound share a line; each card slot has its own.</summary>
[Flags]
public enum TvcInterruptSources
{
    None = 0,
    Cursor = 1,
    Sound = 2,

    /// <summary>The card in the first slot; the next bits are the other slots.</summary>
    Slot0 = 4
}

public sealed class PortableTvcInterrupt : IPortableTvcState
{
    private const TvcInterruptSources CursorAndSound = TvcInterruptSources.Cursor | TvcInterruptSources.Sound;

    private bool _cursorSoundInterruptActive;
    private TvcInterruptSources _cursorSoundSources; // which of the two requested the active one
    private byte _slotInterrupts; // a bit for each slot

    public PortableTvcInterrupt(PortableTvcPorts ports)
    {
        ports.AddPortWriter(0x07, PortWrite07H);
        ports.AddPortReader(0x59, PortRead59H);
        ports.AddPortReset(0x07, Reset);
        ports.AddPortReset(0x59, Reset);
    }

    public void Reset()
    {
        _cursorSoundInterruptActive = false;
        _cursorSoundSources = TvcInterruptSources.None;
        AcceptedSources = TvcInterruptSources.None;
        _slotInterrupts = 0;
        TotalRequests = 0;
    }

    /// <summary>
    /// Sets the interrupt line of a card slot (e.g. the TVC256k++ sprite collision IRQ). The card owns
    /// its own latch/acknowledge semantics and simply mirrors the desired line state here; it is ORed
    /// with the other slots and the cursor/sound source.
    /// </summary>
    public void SetSlotInterrupt(int slot, bool active)
    {
        byte mask = (byte)(1 << slot);
        if (active && (_slotInterrupts & mask) == 0)
        {
            TotalRequests++;
        }

        _slotInterrupts = (byte)(active ? _slotInterrupts | mask : _slotInterrupts & ~mask);
    }

    public ulong TotalRequests { get; private set; }

    /// <summary>What requested the interrupt the CPU accepted last. The program cannot see it.</summary>
    public TvcInterruptSources AcceptedSources { get; private set; }

    /// <summary>To be called when the CPU accepts an interrupt.</summary>
    internal void Accept() => AcceptedSources = _cursorSoundSources | (TvcInterruptSources)(_slotInterrupts * (int)TvcInterruptSources.Slot0);

    /// <param name="source">The cursor or the sound.</param>
    public bool GenerateCursorSoundInterrupt(TvcInterruptSources source)
    {
        _cursorSoundSources |= source & CursorAndSound;
        if (_cursorSoundInterruptActive)
        {
            return false;
        }

        _cursorSoundInterruptActive = true;
        TotalRequests++;
        return true;
    }

    private void PortRead59H(ushort address, ref byte data)
    {
        data = (byte)(data & ~_slotInterrupts);
        if (_cursorSoundInterruptActive)
        {
            data = (byte)(data & ~0x10);
        }
    }

    private void PortWrite07H(ushort address, byte data)
    {
        _cursorSoundInterruptActive = false;
        _cursorSoundSources = TvcInterruptSources.None;
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _cursorSoundInterruptActive);
        archive.Sync(ref _slotInterrupts);
        TotalRequests = archive.Sync(TotalRequests);
        if (archive.Format >= 6)
        {
            byte sources = (byte)_cursorSoundSources;
            archive.Sync(ref sources);
            _cursorSoundSources = (TvcInterruptSources)sources & CursorAndSound;
        }
        else
        {
            // Which of the two is not known.
            _cursorSoundSources = _cursorSoundInterruptActive ? CursorAndSound : TvcInterruptSources.None;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsInterruptActive()
    {
        return _cursorSoundInterruptActive || _slotInterrupts != 0;
    }
}
