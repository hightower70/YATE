using YATE.AvaloniaExpansion;
using YATE.Core.Emulation;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.HBF;

public sealed class HbfExpansion : IPortableTvcExpansion
{
    public const string ExpansionId = "HBF";
    public const string SlotIndexSettingName = "SlotIndex";

    private readonly int _slotIndex;
    private readonly HbfCard _card;

    public HbfExpansion(int slotIndex, HbfCardSettings settings, IExpansionHostServices hostServices)
    {
        _slotIndex = slotIndex;
        _card = new HbfCard(settings, hostServices);
    }

    public string Id => ExpansionId;
    public string DisplayName => "Floppy Interface Card";

    public void Install(PortableTvcCore core)
    {
        _card.AttachCore(core);
        core.CardSlots.InsertCard(_slotIndex, _card);
    }

    public void Remove(PortableTvcCore core)
    {
        core.CardSlots.RemoveCard(_slotIndex);
        _card.Dispose();
    }
}
