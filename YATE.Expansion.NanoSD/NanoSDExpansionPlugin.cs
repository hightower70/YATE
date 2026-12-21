using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.NanoSD;

public sealed class NanoSDExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => NanoSDExpansion.ExpansionId;
    public string DisplayName => "Nano SD Card";
    public string Version => typeof(NanoSDExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        int slotIndex = -1;
        if (settings.TryGetValue(NanoSDExpansion.SlotIndexSettingName, out string? slotValue))
        {
            int.TryParse(slotValue, out slotIndex);
        }

        NanoSDCardConfig config = NanoSDSetupViewModel
            .FromSettings(new Dictionary<string, string>(settings, StringComparer.OrdinalIgnoreCase))
            .ToCardConfig();

        return new NanoSDExpansion(slotIndex, config, hostServices.FileSystem);
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Config", typeof(NanoSDSetupPage)),
            new AvaloniaSetupPageInfo("Information", typeof(NanoSDInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(NanoSDAboutPage))
        ];
    }
}
