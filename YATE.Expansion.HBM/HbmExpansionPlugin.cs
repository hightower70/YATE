using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.HBM;

public sealed class HbmExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => Hbm32kMemoryExpansion.ExpansionId;
    public string DisplayName => "32k RAM Expansion";
    public string Version => typeof(HbmExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Card;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        return new Hbm32kMemoryExpansion();
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Information", typeof(HbmInformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(HbmAboutPage))
        ];
    }
}
