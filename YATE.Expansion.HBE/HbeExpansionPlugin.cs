using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.HBE;

public sealed class HbeExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => HbeExpansion.ExpansionId;
    public string DisplayName => "EPROM Programmer Card";
    public string Version => typeof(HbeExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(HbeExpansion.SlotIndexSettingName, out string? value))
        {
            int.TryParse(value, out slotIndex);
        }

        return new HbeExpansion(slotIndex);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Information", typeof(HbeInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(HbeAboutPage))
        ];
    }
}
