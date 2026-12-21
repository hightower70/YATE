namespace YATE.Core.Emulation.Expansions;

public interface IPortableTvcCard
{
    byte MemoryRead(ushort pageAddress);
    void MemoryWrite(ushort pageAddress, byte data);
    void PortRead(ushort address, ref byte data);
    void PortWrite(ushort address, byte data);
    void PeriodicCallback(ulong cpuTStates);
    void Reset();
    byte GetId();
}
