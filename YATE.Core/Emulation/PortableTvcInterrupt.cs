using System.Runtime.CompilerServices;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

public sealed class PortableTvcInterrupt : IPortableTvcState
{
    private bool _cursorSoundInterruptActive;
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

    public bool GenerateCursorSoundInterrupt()
    {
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
    }

    public void SyncState(StateArchive archive)
    {
        archive.Sync(ref _cursorSoundInterruptActive);
        archive.Sync(ref _slotInterrupts);
        TotalRequests = archive.Sync(TotalRequests);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsInterruptActive()
    {
        return _cursorSoundInterruptActive || _slotInterrupts != 0;
    }
}
