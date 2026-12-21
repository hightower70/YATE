namespace YATE.Core.Emulation.Expansions;

public interface IPortableTvcPeriodicExpansion
{
    void PeriodicCallback(ulong cpuTStates);
}
