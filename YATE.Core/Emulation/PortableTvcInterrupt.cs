using System.Runtime.CompilerServices;
using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation;

public sealed class PortableTvcInterrupt : IPortableTvcState
{
    private bool _cursorSoundInterruptActive;
    private bool _expansionInterruptActive;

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
        _expansionInterruptActive = false;
        TotalRequests = 0;
    }

    /// <summary>
    /// Sets or clears the shared maskable-interrupt line contribution from an expansion (e.g. the
    /// TVC256k++ sprite collision IRQ). The expansion owns its own latch/acknowledge semantics and
    /// simply mirrors the desired line state here; it is ORed with the cursor/sound source.
    /// </summary>
    public void SetExpansionInterrupt(bool active)
    {
        if (active && !_expansionInterruptActive)
        {
            TotalRequests++;
        }

        _expansionInterruptActive = active;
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
        archive.Sync(ref _expansionInterruptActive);
        TotalRequests = archive.Sync(TotalRequests);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsInterruptActive()
    {
        return _cursorSoundInterruptActive || _expansionInterruptActive;
    }
}
