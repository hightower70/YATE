using YATE.AvaloniaExpansion;
using YATE.Core.Emulation.Expansions;

namespace YATE.Expansion.SAA1099;

public sealed class Saa1099ExpansionPlugin : IAvaloniaTvcExpansionPlugin
{
    public string Id => Saa1099Expansion.ExpansionId;
    public string DisplayName => "SAA1099 Sound Generator";
    public string Version => typeof(Saa1099ExpansionPlugin).Assembly.GetName().Version?.ToString() ?? "1.0.0.0";
    public AvaloniaTvcExpansionKind Kind => AvaloniaTvcExpansionKind.Hardware;

    public IPortableTvcExpansion CreateRuntimeExpansion(
        IReadOnlyDictionary<string, string> settings,
        IExpansionHostServices hostServices)
    {
        return new Saa1099Expansion();
    }

    public IEnumerable<AvaloniaSetupPageInfo> GetSetupPages()
    {
        return
        [
            new AvaloniaSetupPageInfo("Information", typeof(Saa1099InformationPage)),
            new AvaloniaSetupPageInfo("About", typeof(Saa1099AboutPage))
        ];
    }
}
