using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.NanoSD;

public sealed class NanoSDExpansion : IPortableTvcExpansion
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
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        _card.Dispose();
    }
}
