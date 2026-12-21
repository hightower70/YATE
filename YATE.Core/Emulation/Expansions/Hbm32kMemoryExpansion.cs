using YATE.Core.Emulation.States;

namespace YATE.Core.Emulation.Expansions;

public sealed class Hbm32kMemoryExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "HBM";
    private const int PageSize = 16 * 1024;
    private const int RamSize = 32 * 1024;

    private readonly byte[] _memory = new byte[RamSize];

    public string Id => ExpansionId;
    public string DisplayName => "32k RAM Expansion";

    public void Install(PortableTvcCore core)
    {
        core.Memory.SetU2UserMemoryHandler(ReadU2, WriteU2);
        core.Memory.SetU3UserMemoryHandler(ReadU3, WriteU3);
    }

    public void Remove(PortableTvcCore core)
    {
        core.Memory.SetU2UserMemoryHandler(null, null);
        core.Memory.SetU3UserMemoryHandler(null, null);
    }

    public void SyncState(StateArchive archive) => archive.Sync(_memory);

    private byte ReadU2(ushort pageAddress)
    {
        return _memory[pageAddress];
    }

    private void WriteU2(ushort pageAddress, byte data)
    {
        _memory[pageAddress] = data;
    }

    private byte ReadU3(ushort pageAddress)
    {
        return _memory[PageSize + pageAddress];
    }

    private void WriteU3(ushort pageAddress, byte data)
    {
        _memory[PageSize + pageAddress] = data;
    }
}
