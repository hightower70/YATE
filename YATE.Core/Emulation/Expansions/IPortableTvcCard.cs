namespace YATE.Core.Emulation.Expansions;

public interface IPortableTvcCard
{
    byte MemoryRead(ushort pageAddress);

    /// <summary>
    /// Reads without side effects, for debuggers and tools. Override it if <see cref="MemoryRead"/> changes any state.
    /// </summary>
    byte MemoryPeek(ushort pageAddress) => MemoryRead(pageAddress);

    void MemoryWrite(ushort pageAddress, byte data);
    void PortRead(ushort address, ref byte data);
    void PortWrite(ushort address, byte data);
    void PeriodicCallback(ulong cpuTStates);
    void Reset();

    /// <summary>The machine is switched off and on. Override it if the card keeps something when it is only reset.</summary>
    void ColdReset() => Reset();

    byte GetId();

    /// <summary>A drive of the card is at work and the program waits for it, so the machine may run faster than usual.</summary>
    bool IsLoading => false;
}
