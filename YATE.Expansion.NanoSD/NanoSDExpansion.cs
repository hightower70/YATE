using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;
using YATE.Core.Emulation.States;

namespace YATE.Expansion.NanoSD;

public sealed class NanoSDExpansion : IPortableTvcExpansion, IPortableTvcState
{
    public const string ExpansionId = "NanoSD";
    public const string SlotIndexSettingName = "SlotIndex";

    private readonly int _slotIndex;
    private readonly NanoSDCard _card;

    internal NanoSDExpansion(int slotIndex, NanoSDCardConfig config, IExpansionFileSystem fileSystem)
    {
        _slotIndex = slotIndex;
        _card = new NanoSDCard(config, fileSystem);
    }

    public string Id => ExpansionId;
    public string DisplayName => "Nano SD Card";

    public void Install(PortableTvcCore core)
    {
        _card.FileSystem.HostInput = core.HostInput;
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        _card.FileSystem.HostInput = null;
        _card.Dispose();
    }

    /// <summary>The files on the emulated SD card are not part of the state, only which of them are open and where.</summary>
    public void SyncState(StateArchive archive)
    {
        archive.ExpectSlot(_slotIndex, DisplayName);
        _card.SyncState(archive);
    }
}
