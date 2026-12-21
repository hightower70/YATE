using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SID;

public sealed class SidCardExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => SidCardExpansion.ExpansionId;
    public string DisplayName => "SID Sound Card";
    public string Version => typeof(SidCardExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Hardware;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        return new SidCardExpansion();
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages() =>
    [
        new AvaloniaSetupPageInfo("Information", typeof(SidCardInformationPage)),
        new AvaloniaSetupPageInfo("About", typeof(SidCardAboutPage))
    ];
}
