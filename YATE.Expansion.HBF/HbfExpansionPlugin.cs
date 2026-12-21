using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.HBF;

public sealed class HbfExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => HbfExpansion.ExpansionId;
    public string DisplayName => "Floppy Interface Card";
    public string Version => typeof(HbfExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(HbfExpansion.SlotIndexSettingName, out string? slotValue))
        {
            int.TryParse(slotValue, out slotIndex);
        }

        return new HbfExpansion(
            slotIndex,
            HbfSetupViewModel.FromSettings(new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase)).ToCardSettings(),
            hostServices);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(HbfSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(HbfInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(HbfAboutPage))
        ];
    }
}
